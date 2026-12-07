using Coanda.Cli;
using Coanda.Core;
using Coanda.Core.Flows;
using Coanda.Core.Types;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Executors;
using Microsoft.Extensions.Logging;

namespace Coanda.Tests.Daemon.FlowRuns;

/// <summary>
/// A step whose context the cap cut runs on the cut context, and the daemon logs one warning naming
/// the step so a person can find it without opening its prompt file; a step whose context fits logs none.
/// </summary>
public sealed class ContextCapFlowRunTests
{
    private const string Project = "alpha";
    private static readonly CancellationToken None = CancellationToken.None;

    private static readonly ParcelType Note = SoftwareTypes.UnownedTask with { Name = "note", FlowBindings = [] };

    private static FlowTransition Done(string target) =>
        new() { Field = "verdict", Value = FlowValue.Of("done"), VisitCap = 1, Target = target };

    private static readonly Flow WriteThenRead = new()
    {
        Name = "write-then-read",
        Accepts = [Note.Name],
        Outcome = "done",
        Budget = 10m,
        SpawnCap = 2,
        Steps =
        [
            new FlowStep { Name = "write", Agent = "build", AnswerSchema = "build", Transitions = [Done("read")] },
            new FlowStep { Name = "read", Agent = "build", AnswerSchema = "build", Sources = [new FlowSource { Step = "write" }], Transitions = [Done(Flow.End)] },
        ],
    };

    private static ScriptEntry Answer(string summary, int ordinal) =>
        new($$"""{"verdict":"done","summary":"{{summary}}"}""", $"/transcripts/{ordinal}.jsonl", Scripts.Usage(ordinal));

    private static string Warning(Guid flowRunId) =>
        $"The context of step 'read' on flow run {Ids.Short(flowRunId)} in project {Project} passed its cap of";

    private static async Task<(FlowRunView FlowRun, string Context, RecordingLogger Logs)> RunAsync(string written)
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["build"] = [Answer(written, 1), Answer("read", 2)],
        });
        var logs = new RecordingLogger();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor, LoggerProvider = logs }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await Publishing.TypeAsync(daemon, Project, Note);
        await Publishing.FlowAsync(daemon, Project, WriteThenRead);
        using var client = new DaemonClient(temp.Home);

        ParcelView parcel = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, Note.Name, "Write then read", null), None);
        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, (await FlowRunDriver.StartAsync(client, Project, parcel.Id, WriteThenRead.Name)).Id, "ended");
        await daemon.StopAsync(None);

        return (ended, executor.Spawns[1].Context, logs);
    }

    [Fact]
    public async Task A_step_whose_context_the_cap_cut_runs_on_the_cut_context_and_the_daemon_logs_a_warning_naming_it()
    {
        (FlowRunView flowRun, string context, RecordingLogger logs) = await RunAsync(new string('w', ContextAssembler.Cap));

        Assert.True(context.Length <= ContextAssembler.Cap, $"The context is {context.Length} characters long.");
        string closing = context.Split('\n')[^1];
        Assert.StartsWith(ContextAssembler.CutLabel + ": ", closing, StringComparison.Ordinal);
        (LogLevel level, string message) = Assert.Single(logs.Entries, entry => entry.Message.StartsWith(Warning(flowRun.Id), StringComparison.Ordinal));
        Assert.Equal(LogLevel.Warning, level);
        Assert.Contains("leaving out 1 of its lines and ", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_step_whose_context_fits_logs_no_warning()
    {
        (FlowRunView flowRun, string context, RecordingLogger logs) = await RunAsync("short");

        Assert.DoesNotContain(context.Split('\n'), line => line.StartsWith(ContextAssembler.CutLabel, StringComparison.Ordinal));
        Assert.Contains("short", context, StringComparison.Ordinal);
        Assert.DoesNotContain(logs.Entries, entry => entry.Message.StartsWith(Warning(flowRun.Id), StringComparison.Ordinal));
    }
}
