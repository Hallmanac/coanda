using System.Text.Json;
using Coanda.Cli;
using Coanda.Core;
using Coanda.Core.FlowRuns;
using Coanda.Core.Flows;
using Coanda.Core.Parcels;
using Coanda.Core.Registry;
using Coanda.Daemon;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Attention;
using Coanda.Daemon.FlowRuns;
using Coanda.Daemon.Modules;
using Coanda.Daemon.Parcels;
using Coanda.Daemon.Projects;
using Coanda.Daemon.SystemSteps;
using Coanda.Modules.Software;
using Coanda.Sdk.Contract;
using Coanda.Sdk.Hosting;
using Coanda.Tests.Daemon.Commands;
using Coanda.Tests.Daemon.FlowRuns;
using Coanda.Tests.Daemon.Modules;
using Coanda.Tests.Modules.Software;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Daemon.SystemSteps;

/// <summary>
/// A flow run that reaches a step of a module switched on for its project, hosted here, and describing
/// the step, but unconfigured on this node, pauses on that step naming the settings the module needs and
/// sends the module no dispatch; once the module is configured again, a resume dispatches the step. A
/// step no such module provides keeps the reason it had, even when its module is also unconfigured, and
/// the status check and the stop of a dispatch the module already accepted still reach it.
/// </summary>
public sealed class UnconfiguredModuleStepTests
{
    private const string Project = "alpha";
    private const string Profile = "work";
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly TimeSpan Patience = TestPatience.Bound;

    private static readonly string ProfileLever =
        $"Select one of this node's credential profiles for module 'software''s setting 'credential-profile' in project '{Project}' (coa project module select-profile {Project} software <profile>), then resume the flow run to perform step 'worktree' again.";

    [Fact]
    public async Task A_flow_run_reaching_a_step_of_the_unconfigured_software_module_pauses_naming_the_setting_and_adds_no_worktree_until_a_resume_after_the_profile_is_back()
    {
        using var temp = new TemporaryHome();
        var runner = new ScriptedCommandRunner();
        await using RunningDaemon daemon = await Daemons.StartAsync(
            temp.Home, new DaemonOptions { Executor = Scripts.CleanBuildExecutor(), CommandRunner = runner }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        string profile = await SelectedThenGoneAsync(daemon.Services, temp.Home);
        using var client = new DaemonClient(temp.Home);
        ParcelView parcel = await FlowRunDriver.TaskAtBuildAsync(client, Project, "Held while unconfigured");

        FlowRunView paused = await FlowRunDriver.UntilAsync(client, Project, (await FlowRunDriver.BoundAsync(client, Project, parcel.Id)).Id, "paused");

        string workPath = temp.Home.FlowRunWorkPath(Project, paused.Id);
        string reason =
            $"Step 'worktree' names the system step 'software/worktree' of module 'software', which is switched on for project '{Project}' and unconfigured on this node, so the step was not dispatched; the module needs the setting 'credential-profile'.";
        Assert.Equal("worktree", paused.CurrentStep);
        Assert.Equal((reason, ProfileLever), (paused.PauseReason, paused.Lever));
        Assert.DoesNotContain(runner.GitCalls, c => c.StartsWith($"worktree add --quiet {workPath} ", StringComparison.Ordinal));
        Assert.Empty(runner.Worktrees(temp.Home.ProjectClonePath(Project)));
        Assert.False(Directory.Exists(workPath));
        AttentionEntry entry = Assert.Single(
            await daemon.Services.GetRequiredService<AttentionService>().ListAsync(Principal.LocalOwner, Project, None),
            e => e.FlowRunId == paused.Id);
        Assert.Equal(("worktree", reason, ProfileLever), (entry.Step, entry.Reason, entry.Lever));

        // The selected profile is held again, so the module is configured, and a resume dispatches the step.
        Directory.CreateDirectory(profile);
        await FlowRunDriver.ResumeAsync(client, Project, paused.Id, null);
        await FlowRunDriver.UntilAsync(
            async () => (await FlowRunDriver.ShowAsync(client, Project, paused.Id)).Steps.FirstOrDefault()?.Result is not null,
            "the resumed flow run's worktree step has recorded its result");

        FlowRunView resumed = await FlowRunDriver.ShowAsync(client, Project, paused.Id);
        Assert.Equal("worktree", resumed.Steps[0].Step);
        Assert.Equal("done", resumed.Steps[0].Result.GetValueOrDefault().GetProperty("verdict").GetString());
        Assert.Contains(runner.GitCalls, c => c.StartsWith($"worktree add --quiet {workPath} ", StringComparison.Ordinal));

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_step_the_unconfigured_software_module_does_not_describe_keeps_the_reason_it_describes_no_such_step()
    {
        await using SoftwareNode node = await SoftwareNode.StartAsync();
        await SelectedThenGoneAsync(node.Services, node.Home);
        Assert.Equal(ModuleState.Unconfigured, (await StateAsync(node.Services, SoftwareSteps.Module)).State);

        SystemStepAnswer.Paused paused = Assert.IsType<SystemStepAnswer.Paused>(
            await DispatchAsync(node.Services, node.Home, "software/absent"));

        Assert.Equal(
            $"Step 'act' names the system step 'software/absent', which no module switched on for project '{Project}' provides; it names module 'software', which describes no such step.",
            paused.Reason);
        Assert.Equal(FlowRunLevers.PerformAgain("act"), paused.Lever);
        Assert.DoesNotContain(node.Runner.GitCalls, c => c.StartsWith("worktree add", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_step_of_an_unconfigured_module_this_node_does_not_host_keeps_the_reason_it_is_not_hosted()
    {
        await using ModuleNode node = await ModuleNode.StartAsync(StandInModules.Schemas);
        Assert.Equal(ModuleState.Unconfigured, (await StateAsync(node.Services, ModuleNode.Module, ModuleNode.On)).State);

        SystemStepAnswer.Paused paused = Assert.IsType<SystemStepAnswer.Paused>(
            await DispatchAsync(node.Services, node.Home, $"{ModuleNode.Module}/absent", ModuleNode.On));

        Assert.Equal(
            $"Step 'act' names the system step '{ModuleNode.Module}/absent', which no module switched on for project '{ModuleNode.On}' provides; it names module '{ModuleNode.Module}', which this node does not host.",
            paused.Reason);
        Assert.Equal(FlowRunLevers.PerformAgain("act"), paused.Lever);
    }

    [Fact]
    public async Task A_step_of_a_module_missing_several_settings_pauses_naming_each_with_the_command_that_supplies_it()
    {
        var module = new GaugeModule(new SettingsSchema(
            [new ReplicatedSetting("channel", StepModule.Json("""{ "type": "string" }"""), Required: true)],
            new CredentialProfileSetting(Required: true, DefaultsToNodeIdentity: false)));
        await using GaugeNode node = await GaugeNode.StartAsync(module, publish: false);

        SystemStepAnswer.Paused paused = Assert.IsType<SystemStepAnswer.Paused>(
            await DispatchAsync(node.Services, node.Home, GaugeModule.Step));

        Assert.Equal(
            $"Step 'act' names the system step '{GaugeModule.Step}' of module '{GaugeModule.Name}', which is switched on for project '{Project}' and unconfigured on this node, so the step was not dispatched; the module needs the settings 'channel' and 'credential-profile'.",
            paused.Reason);
        Assert.Equal(
            $"Set module '{GaugeModule.Name}''s setting 'channel' in project '{Project}' (coa project module set {Project} {GaugeModule.Name} channel <value>); select one of this node's credential profiles for module '{GaugeModule.Name}''s setting 'credential-profile' in project '{Project}' (coa project module select-profile {Project} {GaugeModule.Name} <profile>), then resume the flow run to perform step 'act' again.",
            paused.Lever);
        Assert.Empty(module.Dispatches);
    }

    [Fact]
    public async Task The_status_check_and_the_stop_of_a_dispatch_the_module_accepted_still_reach_it_once_it_is_unconfigured_and_a_new_dispatch_does_not()
    {
        var module = new GaugeModule(new SettingsSchema([], new CredentialProfileSetting(Required: true, DefaultsToNodeIdentity: true)));
        await using GaugeNode node = await GaugeNode.StartAsync(module);
        (Guid flowRunId, Guid dispatchId) = await node.DispatchedAsync();
        Assert.Equal(dispatchId, Assert.Single(module.Dispatches).DispatchId);
        string profile = Path.Combine(node.Home.ModuleAreaOf(GaugeModule.Name), Profile);
        Directory.CreateDirectory(profile);
        await node.Services.GetRequiredService<ModuleSettingsService>().SelectProfileAsync(Principal.LocalOwner, Project, GaugeModule.Name, Profile, None);
        Directory.Delete(profile);
        Assert.Equal(ModuleState.Unconfigured, (await StateAsync(node.Services, GaugeModule.Name)).State);
        FlowSystemSteps systemSteps = node.Services.GetRequiredService<FlowSystemSteps>();

        SystemStepStatus status = await systemSteps.StatusAsync(Project, GaugeModule.Reading.Steps[0], GaugeModule.Step, dispatchId, None);
        await systemSteps.StopAsync(GaugeModule.Step, dispatchId, None);
        SystemStepAnswer again = await DispatchAsync(node.Services, node.Home, GaugeModule.Step, flowRunId: flowRunId);

        Assert.IsType<SystemStepStatus.Running>(status);
        Assert.Contains(dispatchId, module.Statuses);
        Assert.Contains(dispatchId, module.Stops);
        Assert.StartsWith(
            $"Step 'act' names the system step '{GaugeModule.Step}' of module '{GaugeModule.Name}', which is switched on for project '{Project}' and unconfigured on this node",
            Assert.IsType<SystemStepAnswer.Paused>(again).Reason,
            StringComparison.Ordinal);
        Assert.Single(module.Dispatches);
    }

    [Fact]
    public async Task A_step_of_a_configured_module_is_dispatched_to_it()
    {
        var module = new GaugeModule(new SettingsSchema([], new CredentialProfileSetting(Required: true, DefaultsToNodeIdentity: true)));
        await using GaugeNode node = await GaugeNode.StartAsync(module, publish: false);
        Assert.Equal(ModuleState.Configured, (await StateAsync(node.Services, GaugeModule.Name)).State);

        SystemStepAnswer answer = await DispatchAsync(node.Services, node.Home, GaugeModule.Step);

        Assert.IsType<SystemStepAnswer.Running>(answer);
        Assert.Single(module.Dispatches);
    }

    /// <summary>Selects the credential profile <see cref="Profile"/> for the software module, then removes it, and gives its path.</summary>
    private static async Task<string> SelectedThenGoneAsync(IServiceProvider services, NodeHome home)
    {
        string profile = Path.Combine(home.ModuleAreaOf(SoftwareSteps.Module), Profile);
        Directory.CreateDirectory(profile);
        await services.GetRequiredService<ModuleSettingsService>().SelectProfileAsync(Principal.LocalOwner, Project, SoftwareSteps.Module, Profile, None);
        Directory.Delete(profile);
        return profile;
    }

    private static Task<ModuleConfiguration> StateAsync(IServiceProvider services, string module, string project = Project) =>
        services.GetRequiredService<ModuleSettingsService>().StateAsync(project, module, None);

    /// <summary>Dispatches, through the daemon's system steps, a step named <c>act</c> naming <paramref name="systemStep"/>.</summary>
    private static ValueTask<SystemStepAnswer> DispatchAsync(
        IServiceProvider services, NodeHome home, string systemStep, string project = Project, Guid? flowRunId = null)
    {
        Guid flowRun = flowRunId ?? Ids.New();
        var step = new FlowStep { Name = "act", SystemStep = systemStep };
        var flow = new Flow { Name = "acting", Accepts = ["task"], Outcome = "acted", Budget = 1m, SpawnCap = 1, Steps = [step] };
        var request = new SystemStepDispatch(
            FlowRunAdvancer.PrincipalFor(flowRun), project, flowRun, Ids.New(), flow, step, Resumed: false, Visit: 1, DispatchId: Ids.New(), WorkPath: home.FlowRunWorkPath(project, flowRun));
        return services.GetRequiredService<FlowSystemSteps>().DispatchAsync(request, None);
    }

    /// <summary>A running daemon hosting a <see cref="GaugeModule"/>, switched on for <see cref="Project"/> beside the software module.</summary>
    private sealed class GaugeNode : IAsyncDisposable
    {
        private readonly TemporaryHome temp;

        private GaugeNode(TemporaryHome temp, RunningDaemon daemon)
        {
            this.temp = temp;
            Daemon = daemon;
        }

        public RunningDaemon Daemon { get; }

        public NodeHome Home => temp.Home;

        public IServiceProvider Services => Daemon.Services;

        /// <summary>Starts the node, publishing the module's reading flow when <paramref name="publish"/> is true.</summary>
        public static async Task<GaugeNode> StartAsync(GaugeModule module, bool publish = true)
        {
            var temp = new TemporaryHome();
            RunningDaemon daemon = await Daemons.StartAsync(
                temp.Home, new DaemonOptions { Modules = new Dictionary<string, IModule> { [GaugeModule.Name] = module } }, None);
            var node = new GaugeNode(temp, daemon);
            try
            {
                await RegisteredProjects.AddAsync(daemon, Project, None);
                await daemon.Services.GetRequiredService<ProjectService>()
                    .SetModulesAsync(Principal.LocalOwner, Project, [SoftwareSteps.Module, GaugeModule.Name], None);
                if (publish)
                {
                    await Publishing.FlowAsync(daemon, Project, GaugeModule.Reading);
                }
            }
            catch
            {
                await node.DisposeAsync();
                throw;
            }

            return node;
        }

        /// <summary>Starts the reading flow on a new task and waits for the module to answer its dispatch running.</summary>
        public async Task<(Guid FlowRunId, Guid DispatchId)> DispatchedAsync()
        {
            Parcel parcel = await Services.GetRequiredService<ParcelService>().AddAsync(Principal.LocalOwner, Project, "task", "Read it", null, None);
            FlowRunService flowRuns = Services.GetRequiredService<FlowRunService>();
            FlowRun started = await flowRuns.StartAsync(Principal.LocalOwner, Project, parcel.Id, GaugeModule.Reading.Name, None);
            await Services.GetRequiredService<IFlowRunAdvancer>().RequestAdvance(Project, started.Id).WaitAsync(Patience);
            await Services.GetRequiredService<FlowRunWorkers>().ReturnedAsync(started.Id, None).WaitAsync(Patience);
            FlowRun running = await flowRuns.ShowAsync(Principal.LocalOwner, Project, started.Id, None)
                ?? throw new InvalidOperationException($"No flow run {started.Id}.");
            Assert.Equal(FlowRunStatus.Running, running.Status);
            return (started.Id, running.Current?.DispatchId ?? throw new InvalidOperationException("The flow run holds no dispatch id."));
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
    /// A stand-in module hosted in the daemon's process that brings the one step <see cref="Step"/>, declares
    /// the settings it is given, answers every dispatch and every status check running, and records each
    /// dispatch, status check, and stop it receives.
    /// </summary>
    private sealed class GaugeModule(SettingsSchema settings) : IModule
    {
        public const string Name = "gauge";
        public const string Step = "gauge/read";

        private static readonly JsonElement ArgumentSchema = StepModule.Json("""{ "type": "object" }""");
        private static readonly JsonElement ResultSchema = StepModule.Json("""{ "type": "object", "required": ["verdict"] }""");

        private readonly Lock gate = new();
        private readonly List<DispatchRequest> dispatches = [];
        private readonly List<Guid> statuses = [];
        private readonly List<Guid> stops = [];

        /// <summary>A flow of one step naming <see cref="Step"/>, which ends on a done verdict.</summary>
        public static Flow Reading { get; } = new()
        {
            Name = "reading",
            Accepts = ["task"],
            Outcome = "read",
            Budget = 1m,
            SpawnCap = 1,
            Steps =
            [
                new FlowStep
                {
                    Name = "read",
                    SystemStep = Step,
                    Transitions = [new FlowTransition { Field = SystemStepAnswer.Verdict, Value = FlowValue.Of(SystemStepAnswer.DoneVerdict), VisitCap = 1, Target = Flow.End }],
                },
            ],
        };

        public IReadOnlyList<DispatchRequest> Dispatches => Locked<DispatchRequest>(() => [.. dispatches]);

        public IReadOnlyList<Guid> Statuses => Locked<Guid>(() => [.. statuses]);

        public IReadOnlyList<Guid> Stops => Locked<Guid>(() => [.. stops]);

        public Task HealthAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<DescribeAnswer> DescribeAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new DescribeAnswer(ModuleApi.Version, "1.0.0", [new StepDescription(Step, ArgumentSchema, ResultSchema)], [], [], settings));

        public Task<DispatchAnswer> DispatchAsync(DispatchRequest request, CancellationToken cancellationToken)
        {
            lock (gate)
            {
                dispatches.Add(request);
            }

            return Task.FromResult<DispatchAnswer>(new DispatchAnswer.Running());
        }

        public Task<StatusAnswer> StatusAsync(StatusRequest request, CancellationToken cancellationToken)
        {
            lock (gate)
            {
                statuses.Add(request.DispatchId);
            }

            return Task.FromResult<StatusAnswer>(new StatusAnswer.Running(null));
        }

        public Task StopAsync(StopRequest request, CancellationToken cancellationToken)
        {
            lock (gate)
            {
                stops.Add(request.DispatchId);
            }

            return Task.CompletedTask;
        }

        public Task WatchAsync(WatchRequest request, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task FeedAsync(FeedDelivery delivery, CancellationToken cancellationToken) => Task.CompletedTask;

        private IReadOnlyList<T> Locked<T>(Func<IReadOnlyList<T>> read)
        {
            lock (gate)
            {
                return read();
            }
        }
    }
}
