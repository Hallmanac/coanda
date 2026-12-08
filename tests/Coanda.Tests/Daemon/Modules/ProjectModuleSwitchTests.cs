using Coanda.Cli;
using Coanda.Cli.Commands;
using Coanda.Core;
using Coanda.Core.Definitions;
using Coanda.Core.Flows;
using Coanda.Core.Projects.Events;
using Coanda.Core.Registry;
using Coanda.Core.Triggers;
using Coanda.Daemon;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Definitions;
using Coanda.Daemon.Executors;
using Coanda.Daemon.Modules;
using Coanda.Daemon.Projects;
using Coanda.Daemon.Triggers;
using Coanda.Sdk.Hosting;
using Coanda.Tests.Daemon.FlowRuns;
using Fisher;
using JasperFx.Events;
using Microsoft.Extensions.DependencyInjection;
using static Coanda.Tests.Daemon.Triggers.TriggerFiring;
using RegisteredProject = Coanda.Core.Projects.Project;

namespace Coanda.Tests.Daemon.Modules;

/// <summary>
/// <c>coa project module on</c> and <c>off</c>: the owner switches one module on or off for a project through a
/// daemon call, leaving the project's other modules as they were; a module this node does not host is refused,
/// a repeated switch records nothing, and neither a session nor a module may switch at all. A module switched
/// on this way has its shipped triggers fire in the project, and switched off, no longer.
/// </summary>
public sealed class ProjectModuleSwitchTests
{
    private const string Tracker = "tracker";
    private const string Notes = "notes";
    private const string Software = "software";
    private const string Elsewhere = "beta";

    [Fact]
    public async Task The_owner_switches_one_module_on_and_off_leaving_the_others_and_a_repeated_switch_records_nothing()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp.Home);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        using var owner = new DaemonClient(temp.Home);
        Assert.Equal([Software], await ModulesAsync(daemon));
        int before = await SwitchesAsync(daemon);

        ProjectModuleSwitched on = await SwitchAsync(owner, "on", Tracker);
        Assert.Equal((Project, Tracker, true, true), (on.Project, on.Module, on.On, on.Changed));
        Assert.Equal([Software, Tracker], on.Modules);
        Assert.Equal(
            ["Switched module tracker on for project alpha.", "Modules on for project alpha: software, tracker."],
            ProjectModuleSwitch.Describe(on));
        Assert.Equal(before + 1, await SwitchesAsync(daemon));

        ProjectModuleSwitched again = await SwitchAsync(owner, "on", Tracker);
        Assert.False(again.Changed);
        Assert.Equal([Software, Tracker], again.Modules);
        Assert.Equal(
            ["Module tracker was already on for project alpha; nothing changed.", "Modules on for project alpha: software, tracker."],
            ProjectModuleSwitch.Describe(again));
        Assert.Equal(before + 1, await SwitchesAsync(daemon));

        Assert.Equal([Notes, Software, Tracker], (await SwitchAsync(owner, "on", Notes)).Modules);

        ProjectModuleSwitched off = await SwitchAsync(owner, "off", Tracker);
        Assert.True(off.Changed);
        Assert.Equal([Notes, Software], off.Modules);
        Assert.Equal(
            ["Switched module tracker off for project alpha.", "Modules on for project alpha: notes, software."],
            ProjectModuleSwitch.Describe(off));
        Assert.Equal([Notes, Software], await ModulesAsync(daemon));
        Assert.Equal(before + 3, await SwitchesAsync(daemon));

        ProjectModuleSwitched offAgain = await SwitchAsync(owner, "off", Tracker);
        Assert.False(offAgain.Changed);
        Assert.Equal(
            ["Module tracker was already off for project alpha; nothing changed.", "Modules on for project alpha: notes, software."],
            ProjectModuleSwitch.Describe(offAgain));
        Assert.Equal(before + 3, await SwitchesAsync(daemon));

        await SwitchAsync(owner, "off", Notes);
        ProjectModuleSwitched none = await SwitchAsync(owner, "off", Software);
        Assert.Equal(
            ["Switched module software off for project alpha.", "Project alpha has no modules on."],
            ProjectModuleSwitch.Describe(none));
        Assert.Empty(await ModulesAsync(daemon));
        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task Switching_on_a_module_this_node_does_not_host_is_refused_naming_it_and_the_hosted_modules_and_records_nothing()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp.Home);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        using var owner = new DaemonClient(temp.Home);
        int before = await SwitchesAsync(daemon);

        DomainException unhosted = await Assert.ThrowsAsync<DomainException>(() => SwitchAsync(owner, "on", "ghost"));
        Assert.Equal(
            "Module 'ghost' cannot be switched on for project 'alpha': this node does not host it, and this node hosts 'evals', 'notes', 'record', 'software', 'tracker'.",
            unhosted.Message);
        DomainException unnamed = await Assert.ThrowsAsync<DomainException>(() => SwitchAsync(owner, "on", "../ghost"));
        Assert.Equal($"A module's name is {ModuleNames.Rule}; '../ghost' is not.", unnamed.Message);
        DomainException unregistered = await Assert.ThrowsAsync<DomainException>(() => SwitchAsync(owner, "on", Tracker, Elsewhere));
        Assert.Equal(ProjectService.Unregistered(Elsewhere), unregistered.Message);

        Assert.Equal(before, await SwitchesAsync(daemon));
        Assert.Equal([Software], await ModulesAsync(daemon));
        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_session_token_and_a_module_token_are_refused_both_switches_with_nothing_recorded_and_the_owner_is_not()
    {
        using var temp = new TemporaryHome();
        var executor = new GatedExecutor(new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>> { ["build"] = [] }));
        await using RunningDaemon daemon = await StartAsync(temp.Home, executor);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await daemon.Services.GetRequiredService<ProjectService>().SwitchOnAsync(Principal.LocalOwner, Project, Notes, [Notes], None);
        await Publishing.FlowAsync(daemon, Project, SingleAgentStep);
        using var owner = new DaemonClient(temp.Home, sessionToken: null);
        ParcelView parcel = await owner.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "task", "Holds a session", null), None);
        await FlowRunDriver.StartAsync(owner, Project, parcel.Id, SingleAgentStep.Name);
        await executor.Collecting.WaitAsync(TestPatience.Bound);
        SessionAccess access = Assert.Single(executor.Inner.Spawns).Access ?? throw new InvalidOperationException("The launch carried no session access.");
        using var session = new DaemonClient(temp.Home, access.Token);
        using var module = new DaemonClient(temp.Home, await daemon.Services.GetRequiredService<ModuleTokens>().MintAsync(Tracker, None));
        int before = await SwitchesAsync(daemon);

        foreach ((DaemonClient caller, string role) in new[] { (session, "Agent"), (module, "Module") })
        {
            DomainException on = await Assert.ThrowsAsync<DomainException>(() => SwitchAsync(caller, "on", Tracker));
            Assert.Equal($"'project-module.on' is not open to the {role} role.", on.Message);
            DomainException off = await Assert.ThrowsAsync<DomainException>(() => SwitchAsync(caller, "off", Notes));
            Assert.Equal($"'project-module.off' is not open to the {role} role.", off.Message);
        }

        Assert.Equal(before, await SwitchesAsync(daemon));
        Assert.Equal([Notes, Software], await ModulesAsync(daemon));

        Assert.True((await SwitchAsync(owner, "on", Tracker)).Changed);
        Assert.True((await SwitchAsync(owner, "off", Notes)).Changed);
        Assert.Equal([Software, Tracker], await ModulesAsync(daemon));
        Assert.Equal(before + 2, await SwitchesAsync(daemon));
        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_trigger_a_second_module_ships_fires_on_an_owner_recorded_cause_once_it_is_switched_on_and_no_longer_once_it_is_switched_off()
    {
        using var temp = new TemporaryHome();
        TriggerDefinition shipped = Creating("of-tracker", "opened", Fields());
        using StandInModuleDirectory directory = StandInModuleDirectory.Write(Tracker, "1.0.0", ModuleDefinition.FromTrigger(shipped));
        await using RunningDaemon daemon = await Daemons.StartAsync(
            temp.Home,
            new DaemonOptions { Modules = new Dictionary<string, IModule> { [Tracker] = new FeedModule([]) }, ModulePaths = [directory.Path] },
            None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await Publishing.FlowAsync(daemon, Project, Hold);
        await PublishTriggerAsync(daemon, Marker);
        using var owner = new DaemonClient(temp.Home);
        TriggerService triggers = daemon.Services.GetRequiredService<TriggerService>();
        Assert.Equal([Software], await ModulesAsync(daemon));

        // While the module is off, the cause fires nothing; the marker shows the loop has read past it.
        await RecordAsync(triggers, "opened", "Before on");
        await RecordAsync(triggers, MarkerKind, "Marker before on");
        await ParcelTitledAsync(owner, "Marker before on");
        Assert.Empty(await CreatedAsync(owner));

        Assert.True((await SwitchAsync(owner, "on", Tracker)).Changed);
        ExternalEvent afterOn = await RecordAsync(triggers, "opened", "After on");
        ParcelView fired = await ParcelTitledAsync(owner, "After on");
        Assert.Equal($"trigger:module:{Tracker}/of-tracker:event:{afterOn.Id}", fired.CreatedBy);

        Assert.True((await SwitchAsync(owner, "off", Tracker)).Changed);
        ExternalEvent afterOff = await RecordAsync(triggers, "opened", "After off");
        Assert.Equal("opened", afterOff.Kind);
        await RecordAsync(triggers, MarkerKind, "Marker after off");
        await ParcelTitledAsync(owner, "Marker after off");

        Assert.Equal(["After on"], (await CreatedAsync(owner)).Select(p => p.Title));
        Assert.Equal([Software], await ModulesAsync(daemon));
        await daemon.StopAsync(None);
    }

    private static readonly Flow SingleAgentStep = new()
    {
        Name = "one-agent-step",
        Accepts = ["task"],
        Outcome = "built",
        Budget = 10m,
        SpawnCap = 3,
        Steps =
        [
            new FlowStep
            {
                Name = "build",
                Agent = "build",
                AnswerSchema = "build",
                Transitions = [new FlowTransition { Field = "verdict", Value = FlowValue.Of("done"), VisitCap = 1, Target = Flow.End }],
            },
        ],
    };

    /// <summary>A daemon hosting the stand-in modules <see cref="Tracker"/> and <see cref="Notes"/> beside the software module.</summary>
    private static Task<RunningDaemon> StartAsync(NodeHome home, IAgentExecutor? executor = null) =>
        Daemons.StartAsync(
            home,
            new DaemonOptions
            {
                Modules = new Dictionary<string, IModule> { [Tracker] = new FeedModule([]), [Notes] = new FeedModule([]) },
                Executor = executor,
            },
            None);

    private static Task<ProjectModuleSwitched> SwitchAsync(DaemonClient client, string verb, string module, string project = Project) =>
        client.PostAsync<ProjectModuleSwitched>($"{ProjectModuleEndpoints.Path}/{verb}", new ProjectModuleSwitchRequest(project, module), None);

    private static async Task<IReadOnlyList<string>> ModulesAsync(RunningDaemon daemon)
    {
        RegisteredProject? project = await daemon.Services.GetRequiredService<ProjectService>().ShowAsync(Principal.LocalOwner, Project, None);
        return project?.Modules ?? throw new InvalidOperationException($"No project '{Project}'.");
    }

    /// <summary>How many switches of modules the project's record holds.</summary>
    private static async Task<int> SwitchesAsync(RunningDaemon daemon)
    {
        RegisteredProject? project = await daemon.Services.GetRequiredService<ProjectService>().ShowAsync(Principal.LocalOwner, Project, None);
        await using IQuerySession session = daemon.Services.GetRequiredService<IDocumentStore>().QuerySession(Project);
        IReadOnlyList<IEvent> events = await session.Events.FetchStreamAsync(project?.Id ?? Guid.Empty, token: None);
        return events.Count(e => e.Data is ProjectModulesSet);
    }

    private static Task<ExternalEvent> RecordAsync(TriggerService triggers, string kind, string title) =>
        triggers.RecordEventAsync(Principal.LocalOwner, Project, kind, $"{kind}/{title}", null, Fields(("title", title)), None);

    private static async Task PublishTriggerAsync(RunningDaemon daemon, TriggerDefinition trigger)
    {
        DefinitionService definitions = daemon.Services.GetRequiredService<DefinitionService>();
        Definition draft = await definitions.DraftAsync(
            Principal.LocalOwner, DefinitionKind.Trigger, DefinitionScope.Project, Project, trigger.Name, TriggerDefinition.CanonicalJson(trigger), trigger.Hash, null, None);
        await definitions.PublishAsync(Principal.LocalOwner, Project, draft.Id, None);
    }
}
