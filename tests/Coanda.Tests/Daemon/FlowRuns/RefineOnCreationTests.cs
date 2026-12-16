using System.Text.Json;
using Coanda.Cli;
using Coanda.Core;
using Coanda.Core.Parcels;
using Coanda.Core.Registry;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Executors;
using Coanda.Daemon.Parcels;
using Coanda.Daemon.Store;
using Coanda.Daemon.SystemSteps;
using Coanda.Daemon.Transport;
using Coanda.Tests.Daemon.Commands;
using Fisher;
using JasperFx.Events;

namespace Coanda.Tests.Daemon.FlowRuns;

/// <summary>
/// The shipped task type binds the refine flow at <c>refine</c>, the stage a task is created at, so a task created on
/// this node, whether the discovery flow's derive step creates it or a person adds it, starts the refine flow at once
/// with no <c>coa flow start</c>, whatever blocks it. A creation another node recorded on a task this node does not
/// hold starts nothing here, and a creation the trigger loop reads only after the task has moved on starts nothing
/// either. Each test hosts the software module as it ships (<see cref="SoftwareModules.Shipped"/>).
/// </summary>
public sealed class RefineOnCreationTests
{
    private const string Project = "alpha";
    private static readonly CancellationToken None = CancellationToken.None;

    private const string Ready = """{"verdict":"ready","summary":"Every file the task cites exists, and each criterion can be checked as written."}""";
    private const string NotReady = """{"verdict":"not-ready","summary":"The task states no objective and no criteria."}""";
    private const string Clean = """{"verdict":"clean","summary":"No recorded decision conflicts with the task."}""";

    /// <summary>The start of the principal a flow run the task type's refine binding starts is recorded as starting it.</summary>
    private const string RefineBinding = "binding:task/refine/refine:entry:";

    private static readonly SoftwareHosting Shipped = new() { ModulePath = SoftwareModules.Shipped };

    private static ScriptEntry Answering(string answer, int transcript) => new(answer, $"/transcripts/{transcript}.jsonl", Scripts.Usage(1));

    private static Task<RunningDaemon> StartAsync(TemporaryHome temp, DaemonOptions? options = null) =>
        Daemons.StartAsync(temp.Home, options ?? new DaemonOptions(), Shipped, None);

    /// <summary>Waits for the refine flow run the task's creation started to pause at the person's step.</summary>
    private static async Task<FlowRunView> AtDecideAsync(DaemonClient client, Guid taskId)
    {
        FlowRunView bound = await FlowRunDriver.BoundAsync(client, Project, taskId);
        Assert.Equal(("refine", SoftwareFlows.Refine.Hash), (bound.FlowName, bound.FlowHash));
        Assert.StartsWith(RefineBinding, bound.StartedBy, StringComparison.Ordinal);
        FlowRunView paused = await FlowRunDriver.UntilAsync(client, Project, bound.Id, "paused");
        Assert.Equal("decide", paused.CurrentStep);
        return paused;
    }

    private static string? VerdictOf(FlowRunView flowRun, string step) =>
        flowRun.Steps.Last(s => s.Step == step).Answer.GetValueOrDefault().GetProperty("verdict").GetString();

    private static Task<ParcelView> ShowAsync(DaemonClient client, Guid taskId) =>
        client.GetAsync<ParcelView>($"/parcels/{taskId}?project={Project}", None);

    [Fact]
    public async Task A_task_added_by_hand_starts_the_refine_flow_at_creation_and_reaches_the_persons_step_not_ready_and_moves_to_build_once_rechecked_and_ended()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["refine"] = [Answering(NotReady, 1), Answering(Ready, 2)],
            ["challenger"] = [Answering(Clean, 3)],
        });
        await using RunningDaemon daemon = await StartAsync(temp, new DaemonOptions { Executor = executor, CommandRunner = new ScriptedCommandRunner() });
        await RegisteredProjects.AddAsync(daemon, Project, None);
        using var client = new DaemonClient(temp.Home);

        // added as coa parcel add adds it, with no field set and no flow started by anyone
        ParcelView task = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "task", "Give the parcel type named fields", null), None);
        Assert.Equal("refine", task.Stage);

        FlowRunView paused = await AtDecideAsync(client, task.Id);
        Assert.Equal(["checkout", "refine", "decide"], paused.Steps.Select(s => s.Step));
        Assert.Equal("not-ready", VerdictOf(paused, "refine"));
        Assert.Contains($"{ContextAssembler.FieldLabel} `objective`: {ContextAssembler.NotSet}", executor.Spawns[0].Context.Split('\n'));

        // the move to build is refused while the run is live
        DomainException refused = await Assert.ThrowsAsync<DomainException>(
            () => client.PostAsync<ParcelView>("/parcels/move", new ParcelMoveRequest(Project, task.Id, "build"), None));
        Assert.Contains("only that flow run moves it", refused.Message, StringComparison.Ordinal);

        // the person writes the fields and gives the person's step its re-check answer
        await client.BriefAsync(Project, task.Id, pullRequest: false, None);
        await FlowRunDriver.ResumeAsync(client, Project, paused.Id, null, "recheck");
        FlowRunView? rechecked = null;
        await FlowRunDriver.UntilAsync(
            async () =>
            {
                rechecked = await FlowRunDriver.ShowAsync(client, Project, paused.Id);
                return rechecked is { Status: "paused", CurrentStep: "decide" } && rechecked.Steps.Count == 7;
            },
            "the recheck runs both agent steps and pauses at the person's step again");
        Assert.NotNull(rechecked);
        Assert.Equal(["checkout", "refine", "decide", "checkout", "refine", "challenge", "decide"], rechecked.Steps.Select(s => s.Step));
        Assert.Equal(("ready", "clean"), (VerdictOf(rechecked, "refine"), VerdictOf(rechecked, "challenge")));

        // the ending answer ends the run, and only then does the move to build go through and start the build flow
        await FlowRunDriver.ResumeAsync(client, Project, paused.Id, null, "finish");
        Assert.Equal("refined", (await FlowRunDriver.UntilAsync(client, Project, paused.Id, "ended")).Outcome);
        Assert.Equal("build", (await client.PostAsync<ParcelView>("/parcels/move", new ParcelMoveRequest(Project, task.Id, "build"), None)).Stage);
        await FlowRunDriver.UntilAsync(
            async () => (await FlowRunDriver.OfParcelAsync(client, Project, task.Id)).Any(f => f.FlowName == "build"),
            "the move to build starts the build flow");
        Assert.Equal(["refine", "build"], (await FlowRunDriver.OfParcelAsync(client, Project, task.Id)).OrderBy(f => f.StartedAt).Select(f => f.FlowName));

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_pursue_starts_a_refine_flow_run_on_each_derived_task_at_its_creation_even_on_one_blocked_by_another_still_open()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["discovery"] =
            [
                Answering(
                    """{"verdict":"derive","summary":"Two tasks, the second after the first.","parcels":[{"type":"task","title":"Write the parser","fields":{"objective":{"text":"The parser reads every form."},"criteria":{"items":["A test parses each form."]},"non-goals":{"items":["No pretty printer."]}}},{"type":"task","title":"Wire the parser in","blockedBy":[1],"fields":{"objective":{"text":"The command reads its input through the parser."},"criteria":{"items":["A test runs the command."]},"non-goals":{"items":["No new flags."]}}}]}""",
                    1),
            ],
            ["refine"] = [Answering(NotReady, 2), Answering(NotReady, 3)],
        });
        await using RunningDaemon daemon = await StartAsync(temp, new DaemonOptions { Executor = executor, CommandRunner = new ScriptedCommandRunner() });
        await RegisteredProjects.AddAsync(daemon, Project, None);
        using var client = new DaemonClient(temp.Home);

        ParcelView idea = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "idea", "Split the work", null), None);
        await client.PostAsync<ParcelView>("/parcels/move", new ParcelMoveRequest(Project, idea.Id, "discovery"), None);
        FlowRunView discovery = await FlowRunDriver.BoundAsync(client, Project, idea.Id);
        FlowRunView gate = await FlowRunDriver.UntilAsync(client, Project, discovery.Id, "paused");
        Assert.Equal("gate", gate.CurrentStep);
        await FlowRunDriver.ResumeAsync(client, Project, discovery.Id, null, "pursue");
        FlowRunView derived = await FlowRunDriver.UntilAsync(client, Project, discovery.Id, "ended");
        JsonElement result = derived.Steps[^1].Result ?? throw new InvalidOperationException("The derive-parcels step recorded no result.");
        Guid[] ids = [.. result.GetProperty(DeriveParcelsSystemStep.ParcelIdsMember).EnumerateArray().Select(id => Guid.Parse(id.GetString() ?? string.Empty))];
        Assert.Equal(2, ids.Length);

        // both tasks are at their person's step, the first still open and the second still blocked by it
        foreach (Guid id in ids)
        {
            FlowRunView paused = await AtDecideAsync(client, id);
            Assert.Equal("not-ready", VerdictOf(paused, "refine"));
        }

        ParcelView first = await ShowAsync(client, ids[0]);
        ParcelView second = await ShowAsync(client, ids[1]);
        Assert.Equal(("refine", null, SoftwareTypes.Task.Hash), (first.Stage, first.Resolution, first.TypeHash));
        Assert.Equal(("refine", SoftwareTypes.Task.Hash), (second.Stage, second.TypeHash));
        Assert.Contains(second.Relations, r => r.Kind == RelationKinds.BlockedBy && r.RelatedParcelId == ids[0]);

        // each refine agent read the objective its task was derived with
        Assert.Equal(2, executor.Spawns.Count(s => s.Agent == "refine"));
        foreach (string objective in new[] { "The parser reads every form.", "The command reads its input through the parser." })
        {
            Assert.Single(executor.Spawns, s => s.Agent == "refine" && s.Context.Split('\n').Contains($"{ContextAssembler.FieldLabel} `objective`: {Fences.Inline(objective)}"));
        }

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_task_creation_imported_from_another_node_on_a_task_this_node_does_not_hold_starts_no_refine_flow_run()
    {
        using var temp = new TemporaryHome();
        await using (RunningDaemon first = await StartAsync(temp))
        {
            await first.StopAsync(None);
        }

        Guid peer = Ids.New();
        Guid createdByPeer;
        await using (IDocumentStore store = StoreConfiguration.Open(temp.Home.DatabasePath))
        {
            await RegisteredProjects.AddAsync(store, Project, None);
            var parcels = new ParcelService(store, TimeProvider.System);
            createdByPeer = (await parcels.AddAsync(Principal.LocalOwner, Project, "task", "Created on a peer", null, None)).Id;
            await RecordPeerLinesAsync(store, peer, createdByPeer);
        }

        await using RunningDaemon daemon = await StartAsync(temp);
        using var client = new DaemonClient(temp.Home);

        // The loop handles entries in order, so once a later creation here has its refine flow run, the peer's creation was read.
        ParcelView here = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "task", "Created here", null), None);
        Assert.Equal("refine", (await FlowRunDriver.BoundAsync(client, Project, here.Id)).FlowName);
        Assert.Empty(await FlowRunDriver.OfParcelAsync(client, Project, createdByPeer));

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_task_created_and_moved_to_build_before_the_loop_reads_its_creation_starts_its_build_flow_and_no_refine_flow()
    {
        using var temp = new TemporaryHome();
        await using (RunningDaemon first = await StartAsync(temp))
        {
            await first.StopAsync(None);
        }

        Guid taskId;
        await using (IDocumentStore store = StoreConfiguration.Open(temp.Home.DatabasePath))
        {
            await RegisteredProjects.AddAsync(store, Project, None);
            var parcels = new ParcelService(store, TimeProvider.System);
            Parcel task = await parcels.AddAsync(Principal.LocalOwner, Project, "task", "Moved before the loop read it", null, None);
            await parcels.BriefAsync(Principal.LocalOwner, Project, task.Id, cancellationToken: None);
            await parcels.MoveAsync(Principal.LocalOwner, Project, task.Id, "build", None);
            Assert.Equal(SoftwareTypes.Task.Hash, task.TypeHash);
            taskId = task.Id;
        }

        await using RunningDaemon daemon = await StartAsync(temp);
        using var client = new DaemonClient(temp.Home);

        Assert.Equal("build", (await FlowRunDriver.BoundAsync(client, Project, taskId)).FlowName);

        // The loop handles entries in order, so once a later creation here has its refine flow run, the earlier entries were all read.
        ParcelView later = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "task", "Created later", null), None);
        Assert.Equal("refine", (await FlowRunDriver.BoundAsync(client, Project, later.Id)).FlowName);
        Assert.Equal(["build"], (await FlowRunDriver.OfParcelAsync(client, Project, taskId)).Select(f => f.FlowName));

        await daemon.StopAsync(None);
    }

    /// <summary>Gives every event of <paramref name="stream"/> the record the import keeps for a line of <paramref name="origin"/>, another node.</summary>
    private static async Task RecordPeerLinesAsync(IDocumentStore store, Guid origin, Guid stream)
    {
        await using IDocumentSession session = store.LightweightSession(Project);
        long sequence = 0;
        foreach (IEvent entry in await session.Events.FetchStreamAsync(stream, token: None))
        {
            session.Store(new LedgerLine { Id = entry.Id, Origin = origin, Sequence = ++sequence, Hash = $"sha256:{Convert.ToHexStringLower(Guid.NewGuid().ToByteArray())}{new string('0', 32)}" });
        }

        await session.SaveChangesAsync(None);
    }
}
