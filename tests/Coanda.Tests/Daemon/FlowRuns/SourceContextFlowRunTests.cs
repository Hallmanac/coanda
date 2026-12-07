using System.Globalization;
using System.Text.Json;
using Coanda.Cli;
using Coanda.Core.Registry;
using Coanda.Core.Flows;
using Coanda.Core.Types;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Executors;
using Coanda.Daemon.Parcels;
using Coanda.Daemon.SystemSteps;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Daemon.FlowRuns;

/// <summary>
/// An agent step's spawn, in a flow run on the scripted executor, carries what its sources of a named
/// flow and of the origin read: another flow run's answer on the same parcel, and the parcel a derived
/// parcel came from with the answers of the flow run that derived it; and, after a wait for derived
/// parcels, the parcels its own flow run derived.
/// </summary>
public sealed class SourceContextFlowRunTests
{
    private const string Project = "alpha";
    private static readonly CancellationToken None = CancellationToken.None;

    private static readonly ParcelType Source = SoftwareTypes.UnownedTask with { Name = "source", FlowBindings = [], Derives = ["piece"] };
    private static readonly ParcelType Piece = SoftwareTypes.UnownedTask with { Name = "piece", FlowBindings = [] };

    private static FlowTransition Done(string target, int visitCap = 1) =>
        new() { Field = "verdict", Value = FlowValue.Of("done"), VisitCap = visitCap, Target = target };

    private static Flow OneStep(string name, string accepts, FlowStep step) => new()
    {
        Name = name,
        Accepts = [accepts],
        Outcome = "done",
        Budget = 10m,
        SpawnCap = 1,
        Steps = [step with { Agent = "build", AnswerSchema = "build", Transitions = [Done(Flow.End)] }],
    };

    private static readonly Flow Split = new()
    {
        Name = "split",
        Accepts = [Source.Name],
        Outcome = "split",
        Budget = 10m,
        SpawnCap = 1,
        Steps =
        [
            new FlowStep { Name = "plan", Agent = "build", AnswerSchema = "build", Transitions = [Done("derive")] },
            new FlowStep
            {
                Name = "derive",
                SystemStep = CoreSystemSteps.DeriveParcels,
                Arguments = new Dictionary<string, JsonElement> { [DeriveParcelsSystemStep.FromArgument] = FlowValue.Of("plan") },
                Transitions = [Done(Flow.End)],
            },
        ],
    };

    private static ScriptEntry Answer(string json, int ordinal) => new(json, $"/transcripts/{ordinal}.jsonl", Scripts.Usage(ordinal));

    private static string Recorded(FlowRunStepView visit) =>
        $"recorded {visit.RecordedAt?.ToString("O", CultureInfo.InvariantCulture)}: {Fences.Inline((visit.Answer ?? visit.Result)?.GetRawText() ?? "missing")}";

    [Fact]
    public async Task A_spawn_carries_another_flow_runs_answer_on_its_parcel_and_its_parcels_origin()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["build"] =
            [
                Answer("""{"verdict":"done","summary":"one piece","parcels":[{"type":"piece","title":"The piece"}]}""", 1),
                Answer("""{"verdict":"done","summary":"asked and answered"}""", 2),
                Answer("""{"verdict":"done","summary":"read"}""", 3),
            ],
        });
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await Publishing.TypeAsync(daemon, Project, Piece);
        await Publishing.TypeAsync(daemon, Project, Source);
        Flow ask = OneStep("ask", Piece.Name, new FlowStep { Name = "ask" });
        Flow read = OneStep("read", Piece.Name, new FlowStep
        {
            Name = "read",
            Sources = [new FlowSource { Flow = "ASK", Step = "ask" }, new FlowSource { Origin = true }, new FlowSource { Type = "absent" }],
        });
        await Publishing.FlowAsync(daemon, Project, Split);
        await Publishing.FlowAsync(daemon, Project, ask);
        await Publishing.FlowAsync(daemon, Project, read);
        using var client = new DaemonClient(temp.Home);

        ParcelView source = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, Source.Name, "Split me", null), None);
        FlowRunView split = await FlowRunDriver.UntilAsync(client, Project, (await FlowRunDriver.StartAsync(client, Project, source.Id, Split.Name)).Id, "ended");
        JsonElement derived = split.Steps[^1].Result ?? throw new InvalidOperationException("The derive step recorded no result.");
        Guid piece = Guid.Parse(derived.GetProperty(DeriveParcelsSystemStep.ParcelIdsMember)[0].GetString() ?? string.Empty);
        FlowRunView asked = await FlowRunDriver.UntilAsync(client, Project, (await FlowRunDriver.StartAsync(client, Project, piece, ask.Name)).Id, "ended");
        await FlowRunDriver.UntilAsync(client, Project, (await FlowRunDriver.StartAsync(client, Project, piece, read.Name)).Id, "ended");

        string[] context = executor.Spawns[2].Context.Split('\n');
        Assert.Equal(
            [
                $"Source flow `ASK` step `ask`: flow run {asked.Id}, visit 1, {Recorded(asked.Steps[0])}",
                $"Source origin parcel: parcel {source.Id}, type `source`, stage {Fences.Inline(source.Stage)}, title `Split me`",
                $"Source origin flow run: flow run {split.Id} of flow `split`",
                $"- step `plan`: visit 1, {Recorded(split.Steps[0])}",
                $"- step `derive`: visit 1, {Recorded(split.Steps[1])}",
                "Source open parcels of type `absent`: type `absent` is not present in this project",
            ],
            context[^6..]);
        Assert.Contains("asked and answered", context[^6], StringComparison.Ordinal);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_spawn_after_the_wait_for_derived_parcels_lists_the_children_the_wait_reported_in_the_same_order()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["build"] =
            [
                Answer("""{"verdict":"done","summary":"three pieces","parcels":[{"type":"piece","title":"First"},{"type":"piece","title":"Second"},{"type":"piece","title":"Third"}]}""", 1),
                Answer("""{"verdict":"done","summary":"gathered"}""", 2),
            ],
        });
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await Publishing.TypeAsync(daemon, Project, Piece);
        await Publishing.TypeAsync(daemon, Project, Source);
        Flow gather = Split with
        {
            Name = "gather",
            SpawnCap = 2,
            Steps =
            [
                Split.Steps[0],
                Split.Steps[1] with { Transitions = [Done("wait")] },
                new FlowStep { Name = "wait", SystemStep = CoreSystemSteps.WaitForDerivedParcels, Transitions = [Done("gather")] },
                new FlowStep { Name = "gather", Agent = "build", AnswerSchema = "build", Sources = [new FlowSource { Derived = true }], Transitions = [Done(Flow.End)] },
            ],
        };
        await Publishing.FlowAsync(daemon, Project, gather);
        using var client = new DaemonClient(temp.Home);

        ParcelView source = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, Source.Name, "Gather me", null), None);
        Guid flowRunId = (await FlowRunDriver.StartAsync(client, Project, source.Id, gather.Name)).Id;
        await FlowRunDriver.UntilAsync(
            async () => (await FlowRunDriver.ShowAsync(client, Project, flowRunId)) is { Status: "paused", CurrentStep: "wait" },
            "the flow run pauses at the wait");
        FlowRunView waiting = await FlowRunDriver.ShowAsync(client, Project, flowRunId);
        Guid[] derived =
            [.. (waiting.Steps.Single(s => s.Step == "derive").Result ?? throw new InvalidOperationException("The derive step recorded no result."))
                .GetProperty(DeriveParcelsSystemStep.ParcelIdsMember).EnumerateArray().Select(id => Guid.Parse(id.GetString() ?? string.Empty))];
        ParcelService parcels = daemon.Services.GetRequiredService<ParcelService>();
        foreach (Guid child in derived.Reverse())
        {
            await parcels.CloseAsync(Principal.LocalOwner, Project, child, "completed", "Done.", None);
        }

        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");
        JsonElement waited = ended.Steps.Single(s => s.Step == "wait").Result ?? throw new InvalidOperationException("The wait recorded no result.");
        Guid[] reported =
            [.. waited.GetProperty(WaitForDerivedParcelsSystemStep.ChildrenMember).EnumerateArray().Select(c => Guid.Parse(c.GetProperty("id").GetString() ?? string.Empty))];

        string[] context = executor.Spawns[1].Context.Split('\n');
        int first = Array.IndexOf(context, "Source derived parcels: listing 3 parcels this flow run derived, in derive order");
        Assert.True(first >= 0, "The context carries no derived source.");
        string[] listed = [.. context[(first + 1)..]];
        Assert.Equal(3, reported.Length);
        Assert.Equal(derived, reported);
        Assert.Equal(
            reported.Zip(["First", "Second", "Third"]).Select(child => $"Source derived parcel: parcel {child.First}, type `piece`, stage `closed`, title `{child.Second}`, resolution `completed`"),
            listed);
    }
}
