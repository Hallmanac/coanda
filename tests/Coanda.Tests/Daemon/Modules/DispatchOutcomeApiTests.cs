using System.Text.Json;
using Coanda.Cli;
using Coanda.Core;
using Coanda.Core.FlowRuns;
using Coanda.Core.FlowRuns.Events;
using Coanda.Core.Flows;
using Coanda.Core.Parcels;
using Coanda.Core.Registry;
using Coanda.Daemon;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Executors;
using Coanda.Daemon.FlowRuns;
using Coanda.Daemon.Modules;
using Coanda.Daemon.Parcels;
using Coanda.Daemon.Projects;
using Coanda.Daemon.SystemSteps;
using Coanda.Modules.Software;
using Coanda.Sdk.Client;
using Coanda.Sdk.Contract;
using Coanda.Sdk.Hosting;
using Coanda.Tests.Daemon.FlowRuns;
using Coanda.Tests.Daemon.SystemSteps;
using Fisher;
using JasperFx.Events;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Daemon.Modules;

/// <summary>
/// A module that answered running to a dispatch of its own step records the dispatch's outcome later, a
/// result or a pause, through the loopback API's outcome route with the SDK client's call, and the flow run
/// moves on as it would had the module answered that outcome at the dispatch. A result the step's result
/// schema refuses pauses the flow run instead, as it does at the dispatch, and every outcome the service
/// refuses is refused through the route with its reason, recording nothing.
/// </summary>
public sealed class DispatchOutcomeApiTests
{
    private const string On = ModuleNode.On;
    private const string Project = "quay";
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly TimeSpan Patience = TestPatience.Bound;

    [Fact]
    public async Task A_hosted_module_records_a_done_outcome_for_a_dispatch_it_answered_running_and_the_flow_run_moves_past_the_step()
    {
        await using ScaleNode node = await ScaleNode.StartAsync();
        (Guid flowRunId, Guid dispatchId) = await node.DispatchedAsync();
        Assert.Equal(dispatchId, Assert.Single(node.Module.Dispatches).DispatchId);
        using var http = new HttpClient();
        CoreApiClient client = await node.ClientAsync(http);

        CoreFlowRun recorded = await client.RecordDoneAsync(Project, flowRunId, dispatchId, ScaleModule.Weighed(1200), None);

        CoreFlowRunStep weigh = Assert.Single(recorded.Steps);
        Assert.Equal(("weigh", ScaleModule.Step), (weigh.Step, weigh.Performer));
        Assert.Equal(1200, weigh.Result?.GetProperty("tonnage").GetInt32());
        FlowRun ended = await node.UntilAsync(flowRunId, FlowRunStatus.Ended);
        Assert.Equal(ScaleModule.Outcome, ended.Outcome);
        Assert.Equal("done", ended.Steps[0].Result?.GetProperty(SystemStepAnswer.Verdict).GetString());
        SystemStepCompleted completed = Assert.Single((await EventsAsync(node.Services, Project, flowRunId)).OfType<SystemStepCompleted>());
        Assert.Equal(dispatchId, completed.DispatchId);
    }

    [Fact]
    public async Task A_hosted_module_records_a_pause_and_the_flow_run_is_paused_with_its_reason_and_lever()
    {
        await using ScaleNode node = await ScaleNode.StartAsync();
        (Guid flowRunId, Guid dispatchId) = await node.DispatchedAsync();
        using var http = new HttpClient();
        CoreApiClient client = await node.ClientAsync(http);

        CoreFlowRun recorded = await client.RecordPausedAsync(Project, flowRunId, dispatchId, "The scale is out of true.", "Recalibrate the scale, then resume.", None);

        Assert.Equal("paused", recorded.Status);
        FlowRun paused = await node.ShowAsync(flowRunId);
        Assert.Equal(FlowRunStatus.Paused, paused.Status);
        Assert.Equal(("The scale is out of true.", "Recalibrate the scale, then resume."), (paused.PauseReason, paused.Lever));
        FlowRunPaused pause = Assert.Single((await EventsAsync(node.Services, Project, flowRunId)).OfType<FlowRunPaused>());
        Assert.Equal((dispatchId, Principal.ForModule(ScaleModule.Name).Id), (pause.DispatchId, pause.PausedBy));
    }

    [Fact]
    public async Task A_done_outcome_the_steps_result_schema_refuses_is_not_recorded_and_pauses_the_flow_run_to_perform_the_step_again()
    {
        await using ScaleNode node = await ScaleNode.StartAsync();
        (Guid flowRunId, Guid dispatchId) = await node.DispatchedAsync();
        using var http = new HttpClient();
        CoreApiClient client = await node.ClientAsync(http);
        var unweighed = new StepResult("done") { Fields = new Dictionary<string, JsonElement> { ["tonnage"] = JsonSerializer.SerializeToElement("heavy") } };

        CoreFlowRun recorded = await client.RecordDoneAsync(Project, flowRunId, dispatchId, unweighed, None);

        Assert.Equal("paused", recorded.Status);
        Assert.Null(Assert.Single(recorded.Steps).Result);
        FlowRun paused = await node.ShowAsync(flowRunId);
        Assert.StartsWith(
            $"Step 'weigh' dispatched the system step '{ScaleModule.Step}', but module '{ScaleModule.Name}' answered a result its step's result schema refuses: IntegerExpected at ",
            paused.PauseReason, StringComparison.Ordinal);
        Assert.Equal(FlowRunLevers.PerformAgain("weigh"), paused.Lever);
        IReadOnlyList<object> events = await EventsAsync(node.Services, Project, flowRunId);
        Assert.Empty(events.OfType<SystemStepCompleted>());
        Assert.Equal(dispatchId, Assert.Single(events.OfType<FlowRunPaused>()).DispatchId);
    }

    [Fact]
    public async Task A_done_outcome_for_a_step_registered_beside_the_cores_is_recorded_as_given_and_the_flow_run_ends()
    {
        await using ModuleNode node = await ModuleNode.StartAsync();
        (_, Guid flowRunId, Guid dispatchId) = await node.DispatchedAsync(On);
        using var http = new HttpClient();
        CoreApiClient client = await ClientAsync(node, ModuleNode.Module, http);
        var given = new StepResult("done") { Fields = new Dictionary<string, JsonElement> { ["anything"] = JsonSerializer.SerializeToElement(new[] { 1, 2 }) } };

        CoreFlowRun recorded = await client.RecordDoneAsync(On, flowRunId, dispatchId, given, None);

        Assert.Equal("[1,2]", Assert.Single(recorded.Steps).Result?.GetProperty("anything").GetRawText());
        await FlowRunDriver.UntilAsync(async () => (await ShowAsync(node.Services, On, flowRunId)).Status == FlowRunStatus.Ended, "the flow run ends");
    }

    [Fact]
    public async Task A_done_outcome_for_a_module_step_no_hosted_module_describes_is_refused_and_records_nothing()
    {
        await using ModuleNode node = await ModuleNode.StartAsync();
        (_, Guid flowRunId, Guid dispatchId) = await node.DispatchedAsync(On);
        FlowRunService flowRuns = node.Services.GetRequiredService<FlowRunService>();

        // The node's own steps hold the test step beside the core's; without it, as on a node that hosts no
        // module describing it, the step is a module's that nothing here can check a result against.
        var unhosting = new FlowSystemSteps([]);
        DomainException refused = await Assert.ThrowsAsync<DomainException>(() => flowRuns.RecordOutcomeAsync(
            Principal.ForModule(ModuleNode.Module), On, flowRunId, dispatchId, step => unhosting.RecordedDone(step, new StepResult("done")), None));

        Assert.Equal(
            $"Step 'work' names the system step '{RunningSystemStep.StepName}', which no module this node hosts describes, so a result for it cannot be checked and is not recorded.",
            refused.Message);
        await AssertNothingRecordedAsync(node.Services, On, flowRunId);
    }

    [Fact]
    public async Task The_route_refuses_each_outcome_the_service_refuses_with_its_reason_and_the_client_throws_it()
    {
        await using ModuleNode node = await ModuleNode.StartAsync();
        await node.SwitchOnAsync(On, ModuleNode.Module, ModuleNode.Other);
        FlowRunService flowRuns = node.Services.GetRequiredService<FlowRunService>();
        using var http = new HttpClient();
        CoreApiClient client = await ClientAsync(node, ModuleNode.Module, http);
        CoreApiClient other = await ClientAsync(node, ModuleNode.Other, http);
        StepResult done = new("done");

        // A dispatch id that is not the current visit's.
        (_, Guid flowRunId, Guid dispatchId) = await node.DispatchedAsync(On, "Not this dispatch");
        Guid stranger = Ids.New();
        await AssertRefusedAsync(
            () => client.RecordDoneAsync(On, flowRunId, stranger, done, None),
            $"Step 'work' of flow run {Ids.Short(flowRunId)} holds dispatch {Ids.Short(dispatchId)}, not {Ids.Short(stranger)}; an outcome under dispatch {Ids.Short(stranger)} is not recorded.");

        // A module for a dispatch of another module's step.
        await AssertRefusedAsync(
            () => other.RecordDoneAsync(On, flowRunId, dispatchId, done, None),
            $"Dispatch {Ids.Short(dispatchId)} of flow run {Ids.Short(flowRunId)} is a dispatch of the system step '{RunningSystemStep.StepName}', which is not module 'other''s; a module writes only on a dispatch of one of its own steps.");
        await AssertRefusedAsync(
            () => other.RecordPausedAsync(On, flowRunId, dispatchId, "Not mine.", "Leave it.", None),
            $"Dispatch {Ids.Short(dispatchId)} of flow run {Ids.Short(flowRunId)} is a dispatch of the system step '{RunningSystemStep.StepName}', which is not module 'other''s; a module writes only on a dispatch of one of its own steps.");
        await AssertNothingRecordedAsync(node.Services, On, flowRunId);

        // A dispatch that already holds an outcome, recorded by a service that does not route it.
        (_, Guid answeredFlowRun, Guid answeredDispatch) = await node.DispatchedAsync(On, "Answered");
        var unrouted = new FlowRunService(node.Services.GetRequiredService<IDocumentStore>(), TimeProvider.System);
        await unrouted.RecordOutcomeAsync(Principal.LocalOwner, On, answeredFlowRun, answeredDispatch, RunningSystemStep.Done(), None);
        await AssertRefusedAsync(
            () => client.RecordPausedAsync(On, answeredFlowRun, answeredDispatch, "Again.", "Resume.", None),
            $"Step 'work' of flow run {Ids.Short(answeredFlowRun)} already holds the outcome of dispatch {Ids.Short(answeredDispatch)}; an outcome under dispatch {Ids.Short(answeredDispatch)} is not recorded.");
        Assert.Single((await EventsAsync(node.Services, On, answeredFlowRun)).OfType<SystemStepCompleted>());
        Assert.Empty((await EventsAsync(node.Services, On, answeredFlowRun)).OfType<FlowRunPaused>());

        // A flow run that is paused, stopped, or ended.
        (_, Guid pausedFlowRun, Guid pausedDispatch) = await node.DispatchedAsync(On, "Paused");
        await flowRuns.PauseAsync(Principal.LocalOwner, On, pausedFlowRun, "Wait.", "Resume when ready.", None);
        await AssertRefusedAsync(
            () => client.RecordDoneAsync(On, pausedFlowRun, pausedDispatch, done, None),
            $"Flow run {Ids.Short(pausedFlowRun)} is paused; only a running flow run can record a dispatch's outcome.");
        await AssertRefusedAsync(
            () => client.RecordPausedAsync(On, pausedFlowRun, pausedDispatch, "Again.", "Resume.", None),
            $"Flow run {Ids.Short(pausedFlowRun)} is paused; only a running flow run can record a dispatch's outcome.");
        Assert.Single((await EventsAsync(node.Services, On, pausedFlowRun)).OfType<FlowRunPaused>());
        Assert.Empty((await EventsAsync(node.Services, On, pausedFlowRun)).OfType<SystemStepCompleted>());

        (_, Guid stoppedFlowRun, Guid stoppedDispatch) = await node.DispatchedAsync(On, "Stopped");
        await flowRuns.StopAsync(Principal.LocalOwner, On, stoppedFlowRun, "Not needed.", None);
        await AssertRefusedAsync(
            () => client.RecordDoneAsync(On, stoppedFlowRun, stoppedDispatch, done, None),
            $"Flow run {Ids.Short(stoppedFlowRun)} has been stopped; only a running flow run can record a dispatch's outcome.");
        await AssertNothingRecordedAsync(node.Services, On, stoppedFlowRun);

        (_, Guid endedFlowRun, Guid endedDispatch) = await node.DispatchedAsync(On, "Ended");
        await flowRuns.EndAsync(Principal.LocalOwner, On, endedFlowRun, "dispatched", null, None);
        await AssertRefusedAsync(
            () => client.RecordDoneAsync(On, endedFlowRun, endedDispatch, done, None),
            $"Flow run {Ids.Short(endedFlowRun)} has ended; only a running flow run can record a dispatch's outcome.");
        await AssertNothingRecordedAsync(node.Services, On, endedFlowRun);
    }

    [Fact]
    public async Task A_module_not_switched_on_for_the_project_is_refused_and_nothing_is_recorded()
    {
        await using ModuleNode node = await ModuleNode.StartAsync();
        await node.SwitchOnAsync(ModuleNode.Off, ModuleNode.Module);
        (_, Guid flowRunId, Guid dispatchId) = await node.DispatchedAsync(ModuleNode.Off);
        await node.SwitchOnAsync(ModuleNode.Off);
        using var http = new HttpClient();
        CoreApiClient client = await ClientAsync(node, ModuleNode.Module, http);

        await AssertRefusedAsync(
            () => client.RecordDoneAsync(ModuleNode.Off, flowRunId, dispatchId, new StepResult("done"), None),
            ModuleNode.NotSwitchedOn(ModuleNode.Module, ModuleNode.Off));

        await AssertNothingRecordedAsync(node.Services, ModuleNode.Off, flowRunId);
    }

    [Fact]
    public async Task A_request_carrying_neither_a_done_nor_a_paused_outcome_or_a_done_with_no_result_or_no_verdict_is_refused_and_records_nothing()
    {
        await using ModuleNode node = await ModuleNode.StartAsync();
        (_, Guid flowRunId, Guid dispatchId) = await node.DispatchedAsync(On);
        string token = await node.TokenAsync(ModuleNode.Module);
        string path = $"/flow-runs/{flowRunId}/outcome";

        string none = await node.RefusedAsync(token, HttpMethod.Post, path, new { project = On, dispatchId });
        string running = await node.RefusedAsync(token, HttpMethod.Post, path, new { project = On, dispatchId, outcome = new { answer = "running" } });

        string resultless = await node.RefusedAsync(token, HttpMethod.Post, path, new { project = On, dispatchId, outcome = new { answer = "done" } });
        string verdictless = await node.RefusedAsync(token, HttpMethod.Post, path, new { project = On, dispatchId, outcome = new { answer = "done", result = new { tonnage = 5 } } });

        Assert.Equal($"Dispatch {Ids.Short(dispatchId)} is recorded with its outcome, a result or a pause; the request carries neither.", none);
        Assert.Equal(none, running);
        Assert.Equal($"Dispatch {Ids.Short(dispatchId)} is recorded done with its result document; the request gives none.", resultless);
        Assert.Equal($"Dispatch {Ids.Short(dispatchId)} is recorded done with its result's verdict; the request's result gives none.", verdictless);
        await AssertNothingRecordedAsync(node.Services, On, flowRunId);
    }

    [Fact]
    public async Task The_daemon_token_records_an_outcome_as_the_nodes_owner()
    {
        await using ModuleNode node = await ModuleNode.StartAsync();
        (_, Guid flowRunId, Guid dispatchId) = await node.DispatchedAsync(On);
        using var owner = new DaemonClient(node.Home);

        FlowRunView paused = await owner.PostAsync<FlowRunView>(
            $"/flow-runs/{flowRunId}/outcome", new FlowRunOutcomeRequest(On, dispatchId, new DispatchAnswer.Paused("Held by hand.", "Resume by hand.")), None);

        Assert.Equal(("paused", "Held by hand.", "Resume by hand."), (paused.Status, paused.PauseReason, paused.Lever));
        FlowRunPaused pause = Assert.Single((await EventsAsync(node.Services, On, flowRunId)).OfType<FlowRunPaused>());
        Assert.Equal((dispatchId, node.Services.GetRequiredService<NodeOwner>().Id), (pause.DispatchId, pause.PausedBy));
    }

    [Fact]
    public async Task A_session_token_of_another_flow_run_is_refused_by_the_rule_that_a_session_writes_only_to_its_own_flow_run()
    {
        using var temp = new TemporaryHome();
        var step = new RunningSystemStep();
        var executor = new GatedExecutor(new ScriptedExecutor(
            new Dictionary<string, IReadOnlyList<ScriptEntry>> { ["build"] = [Scripts.Answer("done", 1)] }));
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor, SystemSteps = [step] }, None);
        await RegisteredProjects.AddAsync(daemon, On, None);
        await Publishing.FlowAsync(daemon, On, AgentThenDispatch);
        await Publishing.FlowAsync(daemon, On, RunningSystemStep.FlowNamed());
        using var owner = new DaemonClient(temp.Home, sessionToken: null);
        ParcelView talking = await owner.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(On, "task", "Talks back", null), None);
        FlowRunView agentRun = await FlowRunDriver.StartAsync(owner, On, talking.Id, AgentThenDispatch.Name);
        await executor.Collecting.WaitAsync(Patience);
        string token = Assert.Single(executor.Inner.Spawns).Access?.Token ?? throw new InvalidOperationException("The launch carried no session access.");
        ParcelView dispatched = await owner.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(On, "task", "Dispatched", null), None);
        FlowRunView dispatching = await FlowRunDriver.StartAsync(owner, On, dispatched.Id, RunningSystemStep.FlowNamed().Name);
        await FlowRunDriver.UntilAsync(() => step.Dispatches.Any(d => d.FlowRunId == dispatching.Id), "the step is dispatched");
        Guid dispatchId = step.Dispatches.Single(d => d.FlowRunId == dispatching.Id).DispatchId;
        using var session = new DaemonClient(temp.Home, token);

        DomainException refused = await Assert.ThrowsAsync<DomainException>(() => session.PostAsync<FlowRunView>(
            $"/flow-runs/{dispatching.Id}/outcome", new FlowRunOutcomeRequest(On, dispatchId, new DispatchAnswer.Done(new StepResult("done"))), None));

        Assert.StartsWith($"A session's principal records only on flow run {Ids.Short(agentRun.Id)} in project '{On}'", refused.Message, StringComparison.Ordinal);
        await AssertNothingRecordedAsync(daemon.Services, On, dispatching.Id);
    }

    [Fact]
    public async Task A_session_token_of_a_flow_run_that_moved_on_to_a_dispatch_does_not_resolve_and_is_answered_401()
    {
        using var temp = new TemporaryHome();
        var step = new RunningSystemStep();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>> { ["build"] = [Scripts.Answer("done", 1)] });
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor, SystemSteps = [step] }, None);
        await RegisteredProjects.AddAsync(daemon, On, None);
        await Publishing.FlowAsync(daemon, On, AgentThenDispatch);
        using var owner = new DaemonClient(temp.Home, sessionToken: null);
        ParcelView parcel = await owner.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(On, "task", "Moves on", null), None);
        FlowRunView flowRun = await FlowRunDriver.StartAsync(owner, On, parcel.Id, AgentThenDispatch.Name);
        await FlowRunDriver.UntilAsync(() => step.Dispatches.Any(d => d.FlowRunId == flowRun.Id), "the flow run moves on to its dispatch");
        Guid dispatchId = step.Dispatches.Single(d => d.FlowRunId == flowRun.Id).DispatchId;
        string token = Assert.Single(executor.Spawns).Access?.Token ?? throw new InvalidOperationException("The launch carried no session access.");
        using var http = new HttpClient();
        var client = new CoreApiClient(http, new CoreApiOptions(new Uri(daemon.Info.BaseAddress), token));

        CoreApiException refused = await Assert.ThrowsAsync<CoreApiException>(
            () => client.RecordDoneAsync(On, flowRun.Id, dispatchId, new StepResult("done"), None));

        Assert.Equal(401, refused.Status);
        await AssertNothingRecordedAsync(daemon.Services, On, flowRun.Id);
    }

    /// <summary>An agent step whose done answer moves the flow run on to the test step, which answers running.</summary>
    private static readonly Flow AgentThenDispatch = new()
    {
        Name = "agent-then-dispatch",
        Accepts = ["task"],
        Outcome = "dispatched",
        Budget = 10m,
        SpawnCap = 3,
        Steps =
        [
            new FlowStep
            {
                Name = "build",
                Agent = "build",
                AnswerSchema = "build",
                Transitions = [new FlowTransition { Field = "verdict", Value = FlowValue.Of("done"), VisitCap = 1, Target = "work" }],
            },
            RunningSystemStep.FlowNamed().Steps[0],
        ],
    };

    private static async Task AssertRefusedAsync(Func<Task> call, string reason)
    {
        CoreApiException refused = await Assert.ThrowsAsync<CoreApiException>(call);
        Assert.Equal((422, reason), (refused.Status, refused.Message));
    }

    /// <summary>Asserts the flow run's current dispatch holds no outcome: no result and no pause was recorded under any dispatch.</summary>
    private static async Task AssertNothingRecordedAsync(IServiceProvider services, string project, Guid flowRunId)
    {
        IReadOnlyList<object> events = await EventsAsync(services, project, flowRunId);
        Assert.Empty(events.OfType<SystemStepCompleted>());
        Assert.DoesNotContain(events.OfType<FlowRunPaused>(), p => p.DispatchId is not null);
    }

    private static async Task<CoreApiClient> ClientAsync(ModuleNode node, string module, HttpClient http) =>
        new(http, new CoreApiOptions(new Uri(node.Daemon.Info.BaseAddress), await node.TokenAsync(module)));

    private static async Task<FlowRun> ShowAsync(IServiceProvider services, string project, Guid flowRunId) =>
        await services.GetRequiredService<FlowRunService>().ShowAsync(Principal.LocalOwner, project, flowRunId, None)
            ?? throw new InvalidOperationException($"No flow run {flowRunId}.");

    private static async Task<IReadOnlyList<object>> EventsAsync(IServiceProvider services, string project, Guid streamId)
    {
        await using IQuerySession session = services.GetRequiredService<IDocumentStore>().QuerySession(project);
        IReadOnlyList<IEvent> events = await session.Events.FetchStreamAsync(streamId, token: None);
        return [.. events.Select(e => e.Data)];
    }

    /// <summary>A running daemon hosting <see cref="ScaleModule"/>, switched on for <see cref="Project"/> beside the software module, with its weighing flow published.</summary>
    private sealed class ScaleNode : IAsyncDisposable
    {
        private readonly TemporaryHome temp;

        private ScaleNode(TemporaryHome temp, RunningDaemon daemon, ScaleModule module)
        {
            this.temp = temp;
            Daemon = daemon;
            Module = module;
        }

        public RunningDaemon Daemon { get; }

        public ScaleModule Module { get; }

        public IServiceProvider Services => Daemon.Services;

        public static async Task<ScaleNode> StartAsync()
        {
            var temp = new TemporaryHome();
            var module = new ScaleModule();
            RunningDaemon daemon = await Daemons.StartAsync(
                temp.Home, new DaemonOptions { Modules = new Dictionary<string, IModule> { [ScaleModule.Name] = module } }, None);
            var node = new ScaleNode(temp, daemon, module);
            try
            {
                await RegisteredProjects.AddAsync(daemon, Project, None);
                await daemon.Services.GetRequiredService<ProjectService>()
                    .SetModulesAsync(Principal.LocalOwner, Project, [SoftwareSteps.Module, ScaleModule.Name], None);
                await Publishing.FlowAsync(daemon, Project, ScaleModule.Weighing);
            }
            catch
            {
                await node.DisposeAsync();
                throw;
            }

            return node;
        }

        public async Task<CoreApiClient> ClientAsync(HttpClient http) =>
            new(http, new CoreApiOptions(
                new Uri(Daemon.Info.BaseAddress), await Services.GetRequiredService<ModuleTokens>().MintAsync(ScaleModule.Name, None)));

        /// <summary>Starts the weighing flow on a new task and waits for the module to answer its dispatch running.</summary>
        public async Task<(Guid FlowRunId, Guid DispatchId)> DispatchedAsync()
        {
            Parcel parcel = await Services.GetRequiredService<ParcelService>().AddAsync(Principal.LocalOwner, Project, "task", "Weigh it", null, None);
            FlowRun started = await Services.GetRequiredService<FlowRunService>().StartAsync(Principal.LocalOwner, Project, parcel.Id, ScaleModule.Weighing.Name, None);
            await Services.GetRequiredService<IFlowRunAdvancer>().RequestAdvance(Project, started.Id).WaitAsync(Patience);
            await Services.GetRequiredService<FlowRunWorkers>().ReturnedAsync(started.Id, None).WaitAsync(Patience);
            FlowRun running = await ShowAsync(started.Id);
            Assert.Equal(FlowRunStatus.Running, running.Status);
            return (started.Id, running.Current?.DispatchId ?? throw new InvalidOperationException("The flow run holds no dispatch id."));
        }

        public Task<FlowRun> ShowAsync(Guid flowRunId) => DispatchOutcomeApiTests.ShowAsync(Services, Project, flowRunId);

        public async Task<FlowRun> UntilAsync(Guid flowRunId, FlowRunStatus status)
        {
            await FlowRunDriver.UntilAsync(async () => (await ShowAsync(flowRunId)).Status == status, $"flow run {flowRunId} is {status}");
            return await ShowAsync(flowRunId);
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await Daemon.StopAsync(None);
            }
            finally
            {
                await Daemon.DisposeAsync();
                temp.Dispose();
            }
        }
    }

    /// <summary>
    /// A stand-in module hosted in the daemon's process that brings the one step <see cref="Step"/>, whose
    /// declared result schema requires an integer tonnage, answers every dispatch running, and records each
    /// dispatch it receives.
    /// </summary>
    private sealed class ScaleModule : IModule
    {
        public const string Name = "scale";
        public const string Step = "scale/weigh";
        public const string Outcome = "weighed";

        private static readonly JsonElement ArgumentSchema = StepModule.Json("""{ "type": "object" }""");

        private static readonly JsonElement ResultSchema = StepModule.Json("""
            { "type": "object", "required": ["verdict", "tonnage"], "properties": { "verdict": { "type": "string" }, "tonnage": { "type": "integer" } } }
            """);

        private readonly Lock gate = new();
        private readonly List<DispatchRequest> dispatches = [];

        /// <summary>A flow of one step naming <see cref="Step"/>, which ends on a done verdict.</summary>
        public static Flow Weighing { get; } = new()
        {
            Name = "weighing",
            Accepts = ["task"],
            Outcome = Outcome,
            Budget = 1m,
            SpawnCap = 1,
            Steps =
            [
                new FlowStep
                {
                    Name = "weigh",
                    SystemStep = Step,
                    Transitions = [new FlowTransition { Field = SystemStepAnswer.Verdict, Value = FlowValue.Of(SystemStepAnswer.DoneVerdict), VisitCap = 1, Target = Flow.End }],
                },
            ],
        };

        public IReadOnlyList<DispatchRequest> Dispatches
        {
            get
            {
                lock (gate)
                {
                    return [.. dispatches];
                }
            }
        }

        /// <summary>A done result carrying <paramref name="tonnage"/>, which the step's result schema accepts.</summary>
        public static StepResult Weighed(int tonnage) =>
            new("done") { Fields = new Dictionary<string, JsonElement> { ["tonnage"] = JsonSerializer.SerializeToElement(tonnage) } };

        public Task HealthAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<DescribeAnswer> DescribeAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new DescribeAnswer(
                ModuleApi.Version, "1.0.0", [new StepDescription(Step, ArgumentSchema, ResultSchema)], [], [], new SettingsSchema([])));

        public Task<DispatchAnswer> DispatchAsync(DispatchRequest request, CancellationToken cancellationToken)
        {
            lock (gate)
            {
                dispatches.Add(request);
            }

            return Task.FromResult<DispatchAnswer>(new DispatchAnswer.Running());
        }

        public Task<StatusAnswer> StatusAsync(StatusRequest request, CancellationToken cancellationToken) =>
            Task.FromResult<StatusAnswer>(new StatusAnswer.Running(null));

        public Task StopAsync(StopRequest request, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task WatchAsync(WatchRequest request, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task FeedAsync(FeedDelivery delivery, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
