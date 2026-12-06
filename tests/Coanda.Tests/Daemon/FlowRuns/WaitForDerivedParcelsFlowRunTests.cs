using System.Text.Json;
using Coanda.Cli;
using Coanda.Core;
using Coanda.Core.FlowRuns.Events;
using Coanda.Core.Flows;
using Coanda.Core.Registry;
using Coanda.Core.Types;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Executors;
using Coanda.Daemon.FlowRuns;
using Coanda.Daemon.Parcels;
using Coanda.Daemon.SystemSteps;
using Fisher;
using JasperFx.Events;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Daemon.FlowRuns;

/// <summary>
/// The core's wait-for-derived-parcels step in a flow run on the scripted executor: an agent step answers the parcels to
/// derive, the derive step creates them, and the wait step pauses until the last of them closes, when the trigger loop
/// resumes it, or until a person resumes it. Its result routes through ordinary transitions on <c>settled</c> and on
/// <c>resolution</c>.
/// </summary>
public sealed class WaitForDerivedParcelsFlowRunTests
{
    private const string Project = "alpha";
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>The type the flow runs on, which may derive <see cref="Piece"/>.</summary>
    private static readonly ParcelType Source = SoftwareTypes.UnownedTask with { Name = "source", FlowBindings = [], Derives = ["piece"] };

    /// <summary>The type derived, bound to no flow, so nothing starts on a derived parcel.</summary>
    private static readonly ParcelType Piece = SoftwareTypes.UnownedTask with { Name = "piece", FlowBindings = [] };

    private static string Plan(params string[] titles) =>
        $$"""{"verdict":"done","summary":"plan","parcels":[{{string.Join(",", titles.Select(t => $$"""{"type":"piece","title":"{{t}}"}"""))}}]}""";

    private static FlowTransition On(string field, string value, string target) =>
        new() { Field = field, Value = FlowValue.Of(value), VisitCap = 1, Target = target };

    private static FlowStep Person(string name) => new()
    {
        Name = name,
        SystemStep = CoreSystemSteps.WaitForHuman,
        Arguments = new Dictionary<string, JsonElement> { ["lever"] = FlowValue.Of($"Resume to leave '{name}'.") },
        Transitions = [On("verdict", "done", Flow.End)],
    };

    private static FlowStep Derive(string name, string from, string next) => new()
    {
        Name = name,
        SystemStep = CoreSystemSteps.DeriveParcels,
        Arguments = new Dictionary<string, JsonElement> { [DeriveParcelsSystemStep.FromArgument] = FlowValue.Of(from) },
        Transitions = [On("verdict", "done", next)],
    };

    /// <summary>A flow that plans, derives, waits, and routes on how the children settled, a completed fan-in first.</summary>
    private static readonly Flow Fan = new()
    {
        Name = "fan",
        Accepts = [Source.Name],
        Outcome = "gathered",
        Budget = 10m,
        SpawnCap = 1,
        Steps =
        [
            new FlowStep { Name = "plan", Agent = "build", AnswerSchema = "build", Transitions = [On("verdict", "done", "derive")] },
            Derive("derive", "plan", "wait"),
            new FlowStep
            {
                Name = "wait",
                SystemStep = CoreSystemSteps.WaitForDerivedParcels,
                Transitions =
                [
                    On(WaitForDerivedParcelsSystemStep.ResolutionMember, "completed", "all-completed"),
                    On(WaitForDerivedParcelsSystemStep.SettledMember, WaitForDerivedParcelsSystemStep.Alike, "alike"),
                    On(WaitForDerivedParcelsSystemStep.SettledMember, WaitForDerivedParcelsSystemStep.Mixed, "mixed"),
                    On(WaitForDerivedParcelsSystemStep.SettledMember, WaitForDerivedParcelsSystemStep.Open, "open"),
                    On(WaitForDerivedParcelsSystemStep.SettledMember, WaitForDerivedParcelsSystemStep.NoChildren, "none"),
                ],
            },
            Person("all-completed"),
            Person("alike"),
            Person("mixed"),
            Person("open"),
            Person("none"),
        ],
    };

    [Theory]
    [InlineData("completed", "completed", "all-completed", "alike", "completed")]
    [InlineData("abandoned", "abandoned", "alike", "alike", "abandoned")]
    [InlineData("completed", "abandoned", "mixed", "mixed", null)]
    public async Task The_last_close_resumes_the_wait_and_the_flow_routes_on_how_the_children_settled(
        string first, string second, string routedTo, string settled, string? resolution)
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp, Plan("First piece", "Second piece"));
        using var client = new DaemonClient(temp.Home);
        Guid flowRunId = await StartedAsync(daemon, client, Fan);

        FlowRunView waiting = await WaitingAsync(client, flowRunId, "wait");
        Assert.Equal(WaitForDerivedParcelsSystemStep.Lever("wait"), waiting.Lever);
        Assert.Contains("2 are still open", waiting.PauseReason, StringComparison.Ordinal);
        IReadOnlyList<Guid> children = ParcelIdsOf(waiting.Steps.Single(s => s.Step == "derive").Result);

        ParcelService parcels = daemon.Services.GetRequiredService<ParcelService>();
        await parcels.CloseAsync(Principal.LocalOwner, Project, children[0], first, "Done.", None);
        await parcels.CloseAsync(Principal.LocalOwner, Project, children[1], second, "Done.", None);

        FlowRunView routed = await WaitingAsync(client, flowRunId, routedTo);
        JsonElement result = ResultOf(routed, "wait");
        Assert.Equal(settled, result.GetProperty(WaitForDerivedParcelsSystemStep.SettledMember).GetString());
        Assert.Equal(resolution is not null, result.TryGetProperty(WaitForDerivedParcelsSystemStep.ResolutionMember, out JsonElement shared));
        if (resolution is not null)
        {
            Assert.Equal(resolution, shared.GetString());
        }

        Assert.Equal(
            [(children[0], "piece", "First piece", first), (children[1], "piece", "Second piece", second)],
            ChildrenOf(result).Select(c => (c.Id, c.Type, c.Title, c.Resolution)));

        Guid paused = (await PausesAsync(daemon, flowRunId))[0].DispatchId ?? throw new InvalidOperationException("The wait pause names no dispatch.");
        FlowRunResumed resumed = Assert.Single(await ResumesAsync(daemon, flowRunId));
        Assert.Equal(DerivedParcelsWait.ResumerFor(paused).Id, resumed.ResumedBy);
        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_persons_resume_while_a_child_is_open_ends_the_wait_as_open_with_that_childs_resolution_null()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp, Plan("First piece", "Second piece"));
        using var client = new DaemonClient(temp.Home);
        Guid flowRunId = await StartedAsync(daemon, client, Fan);

        FlowRunView waiting = await WaitingAsync(client, flowRunId, "wait");
        IReadOnlyList<Guid> children = ParcelIdsOf(waiting.Steps.Single(s => s.Step == "derive").Result);
        await daemon.Services.GetRequiredService<ParcelService>().CloseAsync(Principal.LocalOwner, Project, children[0], "completed", "Done.", None);
        await FlowRunDriver.ResumeAsync(client, Project, flowRunId, "Go on without the second piece.");

        JsonElement result = ResultOf(await WaitingAsync(client, flowRunId, "open"), "wait");
        Assert.Equal(WaitForDerivedParcelsSystemStep.Open, result.GetProperty(WaitForDerivedParcelsSystemStep.SettledMember).GetString());
        Assert.False(result.TryGetProperty(WaitForDerivedParcelsSystemStep.ResolutionMember, out _));
        Assert.Equal(["completed", null], ChildrenOf(result).Select(c => c.Resolution));
        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_flow_run_that_derived_nothing_answers_none_without_pausing_at_the_wait()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp, Plan());
        using var client = new DaemonClient(temp.Home);
        Guid flowRunId = await StartedAsync(daemon, client, Fan);

        JsonElement result = ResultOf(await WaitingAsync(client, flowRunId, "none"), "wait");
        Assert.Equal(WaitForDerivedParcelsSystemStep.NoChildren, result.GetProperty(WaitForDerivedParcelsSystemStep.SettledMember).GetString());
        Assert.Empty(ChildrenOf(result));

        // The only pause is the person's step after the wait.
        Assert.Single(await PausesAsync(daemon, flowRunId));
        Assert.Empty(await ResumesAsync(daemon, flowRunId));
        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_second_wait_after_a_second_derive_covers_both_batches_and_is_resumed_under_its_own_resumer()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["build"] =
            [
                new ScriptEntry(Plan("First piece", "Second piece"), "/transcripts/1.jsonl", Scripts.Usage(1)),
                new ScriptEntry(Plan("Third piece"), "/transcripts/2.jsonl", Scripts.Usage(2)),
            ],
        });
        await using RunningDaemon daemon = await StartAsync(temp, executor);
        using var client = new DaemonClient(temp.Home);
        Flow rounds = Fan with
        {
            Name = "rounds",
            SpawnCap = 2,
            Steps =
            [
                Fan.Steps[0],
                Derive("derive", "plan", "wait"),
                new FlowStep { Name = "wait", SystemStep = CoreSystemSteps.WaitForDerivedParcels, Transitions = [On("verdict", "done", "replan")] },
                new FlowStep { Name = "replan", Agent = "build", AnswerSchema = "build", Transitions = [On("verdict", "done", "derive-again")] },
                Derive("derive-again", "replan", "wait-again"),
                new FlowStep { Name = "wait-again", SystemStep = CoreSystemSteps.WaitForDerivedParcels, Transitions = [On("verdict", "done", "none")] },
                Person("none"),
            ],
        };
        Guid flowRunId = await StartedAsync(daemon, client, rounds);
        ParcelService parcels = daemon.Services.GetRequiredService<ParcelService>();

        FlowRunView first = await WaitingAsync(client, flowRunId, "wait");
        IReadOnlyList<Guid> firstBatch = ParcelIdsOf(first.Steps.Single(s => s.Step == "derive").Result);
        foreach (Guid child in firstBatch)
        {
            await parcels.CloseAsync(Principal.LocalOwner, Project, child, "completed", "Done.", None);
        }

        FlowRunView second = await WaitingAsync(client, flowRunId, "wait-again");
        Guid third = Assert.Single(ParcelIdsOf(second.Steps.Single(s => s.Step == "derive-again").Result));
        Assert.Contains("the 3 parcel(s) this flow run derived to close, and 1 is still open", second.PauseReason, StringComparison.Ordinal);
        await parcels.CloseAsync(Principal.LocalOwner, Project, third, "abandoned", "Not needed.", None);

        JsonElement result = ResultOf(await WaitingAsync(client, flowRunId, "none"), "wait-again");
        Assert.Equal([.. firstBatch, third], ChildrenOf(result).Select(c => c.Id));
        Assert.Equal(WaitForDerivedParcelsSystemStep.Mixed, result.GetProperty(WaitForDerivedParcelsSystemStep.SettledMember).GetString());

        Guid[] pauses = [.. (await PausesAsync(daemon, flowRunId)).Take(2).Select(p => p.DispatchId ?? Guid.Empty)];
        List<FlowRunResumed> resumes = await ResumesAsync(daemon, flowRunId);
        Assert.Equal(pauses.Select(d => DerivedParcelsWait.ResumerFor(d).Id), resumes.Select(r => r.ResumedBy));
        Assert.NotEqual(resumes[0].ResumedBy, resumes[1].ResumedBy);
        await daemon.StopAsync(None);
    }

    private static Task<RunningDaemon> StartAsync(TemporaryHome temp, string answer) =>
        StartAsync(temp, new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["build"] = [new ScriptEntry(answer, "/transcripts/1.jsonl", Scripts.Usage(1))],
        }));

    private static async Task<RunningDaemon> StartAsync(TemporaryHome temp, IAgentExecutor executor)
    {
        RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await Publishing.TypeAsync(daemon, Project, Piece);
        await Publishing.TypeAsync(daemon, Project, Source);
        return daemon;
    }

    private static async Task<Guid> StartedAsync(RunningDaemon daemon, DaemonClient client, Flow flow)
    {
        await Publishing.FlowAsync(daemon, Project, flow);
        ParcelView source = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, Source.Name, "Fan me out", null), None);
        return (await FlowRunDriver.StartAsync(client, Project, source.Id, flow.Name)).Id;
    }

    /// <summary>Waits for the flow run to pause at <paramref name="step"/>.</summary>
    private static async Task<FlowRunView> WaitingAsync(DaemonClient client, Guid flowRunId, string step)
    {
        FlowRunView? shown = null;
        await FlowRunDriver.UntilAsync(
            async () =>
            {
                shown = await FlowRunDriver.ShowAsync(client, Project, flowRunId);
                return shown is { Status: "paused" } && shown.CurrentStep == step;
            },
            $"the flow run pauses at step '{step}'");
        return shown ?? throw new InvalidOperationException("Unreachable: the wait returned without a flow run.");
    }

    private static JsonElement ResultOf(FlowRunView flowRun, string step) =>
        flowRun.Steps.Last(s => s.Step == step).Result ?? throw new InvalidOperationException($"Step '{step}' recorded no result.");

    private static IReadOnlyList<Guid> ParcelIdsOf(JsonElement? result) =>
        [.. (result ?? throw new InvalidOperationException("The derive step recorded no result."))
            .GetProperty(DeriveParcelsSystemStep.ParcelIdsMember).EnumerateArray().Select(id => Guid.Parse(id.GetString() ?? string.Empty))];

    private static IReadOnlyList<(Guid Id, string? Type, string? Title, string? Resolution)> ChildrenOf(JsonElement result) =>
        [.. result.GetProperty(WaitForDerivedParcelsSystemStep.ChildrenMember).EnumerateArray().Select(c => (
            Guid.Parse(c.GetProperty("id").GetString() ?? string.Empty),
            c.GetProperty("type").GetString(),
            c.GetProperty("title").GetString(),
            c.GetProperty("resolution").GetString()))];

    private static async Task<List<FlowRunPaused>> PausesAsync(RunningDaemon daemon, Guid flowRunId) =>
        [.. (await StreamAsync(daemon, flowRunId)).OfType<FlowRunPaused>()];

    private static async Task<List<FlowRunResumed>> ResumesAsync(RunningDaemon daemon, Guid flowRunId) =>
        [.. (await StreamAsync(daemon, flowRunId)).OfType<FlowRunResumed>()];

    private static async Task<IReadOnlyList<object>> StreamAsync(RunningDaemon daemon, Guid flowRunId)
    {
        await using IQuerySession session = daemon.Services.GetRequiredService<IDocumentStore>().QuerySession(Project);
        return [.. (await session.Events.FetchStreamAsync(flowRunId, token: None)).Select(e => e.Data)];
    }
}
