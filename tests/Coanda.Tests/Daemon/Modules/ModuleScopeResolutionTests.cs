using System.Text.Json;
using Coanda.Cli;
using Coanda.Core;
using Coanda.Core.Agents;
using Coanda.Core.Definitions;
using Coanda.Core.FlowRuns;
using Coanda.Core.Flows;
using Coanda.Core.Registry;
using Coanda.Core.Types;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Definitions;
using Coanda.Daemon.Executors;
using Coanda.Daemon.FlowRuns;
using Coanda.Daemon.Projects;
using Coanda.Daemon.Windows;
using Coanda.Modules.Software;
using Coanda.Tests.Core;
using Coanda.Tests.Daemon.FlowRuns;
using Fisher;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Daemon.Modules;

/// <summary>
/// A module-scope definition resolves by name in a project only while its module is switched on there: a
/// module that is off contributes no type, flow, or agent to it, a type source naming its type reads as not
/// present, and a flow run it began keeps reading the versions it began under by their content hash.
/// </summary>
public sealed class ModuleScopeResolutionTests
{
    private const string Project = "alpha";
    private const string Kit = "kit";
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>A project's own type, so its type list is not empty while every module is off.</summary>
    private static readonly ParcelType Note = SoftwareTypes.UnownedTask with { Name = "note", FlowBindings = [] };

    /// <summary>The kit module's type, with a field of its own that parcel show reads from the version a parcel was created under.</summary>
    private static readonly ParcelType Probe = SoftwareTypes.UnownedTask with
    {
        Name = "probe",
        FlowBindings = [],
        Fields = [.. SoftwareTypes.UnownedTask.Fields, new FieldDeclaration { Name = "gauge", Kind = FieldKinds.Text }],
    };

    private static readonly AgentDefinition Asker = SoftwareAgents.Build with { Name = "asker" };

    private static readonly AgentDefinition Reader = SoftwareAgents.Build with { Name = "reader" };

    private static FlowTransition Done(string target) =>
        new() { Field = "verdict", Value = FlowValue.Of("done"), VisitCap = 2, Target = target };

    /// <summary>The kit module's flow: a hold a person resumes, then an agent step of the kit module's agent.</summary>
    private static readonly Flow Asking = new()
    {
        Name = "asking",
        Accepts = [Probe.Name],
        Outcome = "asked",
        Budget = 10m,
        SpawnCap = 2,
        Steps =
        [
            new FlowStep
            {
                Name = "hold",
                SystemStep = CoreSystemSteps.WaitForHuman,
                Arguments = new Dictionary<string, JsonElement> { ["lever"] = FlowValue.Of("Resume to ask.") },
                Transitions = [Done("act")],
            },
            new FlowStep { Name = "act", Agent = Asker.Name, AnswerSchema = Asker.AnswerSchema, Transitions = [Done(Flow.End)] },
        ],
    };

    [Fact]
    public async Task A_module_switched_off_for_a_project_contributes_no_type_flow_or_agent_to_it_and_switched_on_contributes_them_all()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await SetModulesAsync(daemon);
        await Publishing.TypeAsync(daemon, Project, Note);
        using var client = new DaemonClient(temp.Home);

        DomainException refused = await Assert.ThrowsAsync<DomainException>(
            () => client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "task", "While it is off", null), None));
        Assert.Equal("'task' is not an installed parcel type; installed: note.", refused.Message);
        Assert.Equal([Note.Name], (await TypesAsync(client)).Select(t => t.Name));
        Assert.Empty(await FlowsAsync(client));
        Assert.Empty(await AgentsAsync(client));

        await SetModulesAsync(daemon, SoftwareSteps.Module);

        ParcelView added = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "task", "Once it is on", null), None);
        // the task type the test daemon hosts, the shipped one without its refine binding
        Assert.Equal(PreviousTypes.TaskBeforeRefineBinding.Hash, added.TypeHash);
        Assert.Equal(
            [.. SoftwareTypes.All.Select(t => t.Name).Append(Note.Name).Order(StringComparer.Ordinal)],
            (await TypesAsync(client)).Select(t => t.Name));
        Assert.Equal([.. SoftwareFlows.All.Select(f => f.Name).Order(StringComparer.Ordinal)], (await FlowsAsync(client)).Select(f => f.Name));
        Assert.Equal([.. SoftwareAgents.All.Select(a => a.Name).Order(StringComparer.Ordinal)], (await AgentsAsync(client)).Select(a => a.Name));

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task The_shipped_window_recipe_resolves_where_the_software_module_is_on_and_a_projects_own_window_governs_in_its_place()
    {
        const string Off = "beta";
        const string Own = "gamma";
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        ProjectService projects = daemon.Services.GetRequiredService<ProjectService>();
        foreach (string project in new[] { Project, Off, Own })
        {
            await RegisteredProjects.AddAsync(daemon, project, None);
            await projects.SetModulesAsync(Principal.LocalOwner, project, project == Off ? [] : [SoftwareSteps.Module], None);
        }

        AgentDefinition own = SoftwareAgents.Window with { Persona = SoftwareAgents.Window.Persona with { Role = "The project's own window." } };
        DefinitionService definitions = daemon.Services.GetRequiredService<DefinitionService>();
        Definition draft = await definitions.DraftAsync(
            Principal.LocalOwner, DefinitionKind.Agent, DefinitionScope.Project, Own, own.Name, AgentDefinition.CanonicalJson(own), own.Hash, null, None);
        await definitions.PublishAsync(Principal.LocalOwner, Own, draft.Id, None);
        var resolver = new DefinitionResolver(daemon.Services.GetRequiredService<IDocumentStore>());

        Definition shipped = await resolver.ResolveAsync(Project, DefinitionKind.Agent, WindowLaunch.AgentName, None)
            ?? throw new InvalidOperationException("The shipped window does not resolve where the software module is on.");
        Assert.Equal(
            (DefinitionScope.Module, SoftwareSteps.Module, DefinitionStatus.Published, SoftwareAgents.Window.Hash),
            (shipped.Scope, shipped.Module, shipped.Status, shipped.ContentHash));
        Assert.Equal(SoftwareAgents.Window.Hash, AgentDefinition.FromJson(SoftwareDefinitions.Read("agents", WindowLaunch.AgentName)).Hash);

        Assert.Null(await resolver.ResolveAsync(Off, DefinitionKind.Agent, WindowLaunch.AgentName, None));

        Definition governing = await resolver.ResolveAsync(Own, DefinitionKind.Agent, WindowLaunch.AgentName, None)
            ?? throw new InvalidOperationException("The project's own window does not resolve.");
        Assert.Equal((DefinitionScope.Project, own.Hash), (governing.Scope, governing.ContentHash));
        Assert.NotEqual(SoftwareAgents.Window.Hash, governing.ContentHash);

        // and the launch reads its recipe as the resolver does
        WindowService windows = daemon.Services.GetRequiredService<WindowService>();
        Assert.Equal(SoftwareAgents.Window.Hash, (await windows.RecipeAsync(Principal.LocalOwner, Project, definitions, None)).Agent.ContentHash);
        Assert.Equal(own.Hash, (await windows.RecipeAsync(Principal.LocalOwner, Own, definitions, None)).Agent.ContentHash);
        DomainException refused = await Assert.ThrowsAsync<DomainException>(() => windows.RecipeAsync(Principal.LocalOwner, Off, definitions, None));
        Assert.Equal(WindowLaunch.NoRecipe(Off), refused.Message);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_type_source_naming_a_type_only_a_switched_off_module_ships_reads_as_not_present_in_the_project()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            [Reader.Name] = [new ScriptEntry("""{"verdict":"done"}""", "/transcripts/1.jsonl", Scripts.Usage(1))],
        });
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await SetModulesAsync(daemon);
        await Publishing.TypeAsync(daemon, Project, Note);
        await PublishAgentAsync(daemon, Reader);
        Flow read = new()
        {
            Name = "read",
            Accepts = [Note.Name],
            Outcome = "read",
            Budget = 10m,
            SpawnCap = 1,
            Steps =
            [
                new FlowStep
                {
                    Name = "read",
                    Agent = Reader.Name,
                    AnswerSchema = Reader.AnswerSchema,
                    Sources = [new FlowSource { Type = "task" }],
                    Transitions = [Done(Flow.End)],
                },
            ],
        };
        await Publishing.FlowAsync(daemon, Project, read);
        using var client = new DaemonClient(temp.Home);

        ParcelView note = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, Note.Name, "Read around me", null), None);
        await FlowRunDriver.UntilAsync(client, Project, (await FlowRunDriver.StartAsync(client, Project, note.Id, read.Name)).Id, "ended");

        ScriptedSpawn spawn = Assert.Single(executor.Spawns);
        Assert.Equal("Source open parcels of type `task`: type `task` is not present in this project", spawn.Context.Split('\n')[^1]);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_flow_run_begun_while_its_module_was_on_reads_what_it_began_under_after_the_module_is_switched_off_and_pauses_at_its_agent_until_it_is_on_again()
    {
        using var temp = new TemporaryHome();
        using StandInModuleDirectory kit = StandInModuleDirectory.Write(
            Kit, "1.0.0", ModuleDefinition.FromParcelType(Probe), ModuleDefinition.FromAgent(Asker), ModuleDefinition.FromFlow(Asking));
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            [Asker.Name] = [new ScriptEntry("""{"verdict":"done"}""", "/transcripts/1.jsonl", Scripts.Usage(1))],
        });
        await using RunningDaemon daemon = await Daemons.StartAsync(
            temp.Home, new DaemonOptions { Executor = executor, ModulePaths = [kit.Path] }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await SetModulesAsync(daemon, SoftwareSteps.Module, Kit);
        using var client = new DaemonClient(temp.Home);
        ParcelView probe = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, Probe.Name, "Asked about", null), None);
        Guid flowRunId = (await FlowRunDriver.StartAsync(client, Project, probe.Id, Asking.Name)).Id;
        await FlowRunDriver.UntilAsync(client, Project, flowRunId, "paused");

        await SetModulesAsync(daemon, SoftwareSteps.Module);

        // Resolution by name no longer returns the kit module's type, but parcel show reads the version the parcel was created under.
        DomainException refused = await Assert.ThrowsAsync<DomainException>(
            () => client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, Probe.Name, "Not while it is off", null), None));
        Assert.StartsWith($"'{Probe.Name}' is not an installed parcel type", refused.Message, StringComparison.Ordinal);
        ParcelView shown = await client.GetAsync<ParcelView>($"/parcels/{probe.Id}?project={Project}", None);
        Assert.Equal((Probe.Name, Probe.Hash), (shown.Type, shown.TypeHash));
        Assert.Contains(shown.Fields, f => f.Name == "gauge");

        // The hold records done, and the flow run advances under the flow it began under to the kit module's agent, which no longer resolves.
        await FlowRunDriver.ResumeAsync(client, Project, flowRunId, "Ask now.");
        FlowRunView paused = await UntilPausedAtAsync(client, flowRunId, "act");
        Assert.Equal(
            $"Step 'act' names the agent '{Asker.Name}', which resolution does not return as a published agent for project '{Project}'; module '{Kit}' ships it, and that module is not switched on for the project.",
            paused.PauseReason);
        Assert.Equal($"Switch module '{Kit}' on for the project (coa project module on {Project} {Kit}), then resume the flow run to perform step 'act' again.", paused.Lever);
        Assert.Empty(executor.Spawns);

        await SetModulesAsync(daemon, SoftwareSteps.Module, Kit);
        await FlowRunDriver.ResumeAsync(client, Project, flowRunId, "On again.");

        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");
        Assert.Equal(Asker.Name, Assert.Single(executor.Spawns).Agent);
        Assert.Equal(["hold", "act"], ended.Steps.Select(s => s.Step));

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task An_agent_step_whose_agent_no_module_ships_and_the_project_never_published_pauses_without_naming_a_module_and_performs_the_step_again_on_resume()
    {
        using var temp = new TemporaryHome();
        using StandInModuleDirectory kit = StandInModuleDirectory.Write(
            Kit, "1.0.0", ModuleDefinition.FromParcelType(Probe), ModuleDefinition.FromAgent(Asker), ModuleDefinition.FromFlow(Asking));
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>());
        await using RunningDaemon daemon = await Daemons.StartAsync(
            temp.Home, new DaemonOptions { Executor = executor, ModulePaths = [kit.Path] }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await SetModulesAsync(daemon, SoftwareSteps.Module);
        await Publishing.TypeAsync(daemon, Project, Note);
        Flow unshipped = new()
        {
            Name = "unshipped",
            Accepts = [Note.Name],
            Outcome = "asked",
            Budget = 10m,
            SpawnCap = 1,
            Steps = [new FlowStep { Name = "act", Agent = "absent", AnswerSchema = Asker.AnswerSchema, Transitions = [Done(Flow.End)] }],
        };
        await Publishing.FlowAsync(daemon, Project, unshipped);
        using var client = new DaemonClient(temp.Home);

        ParcelView note = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, Note.Name, "Ask the absent", null), None);
        Guid flowRunId = (await FlowRunDriver.StartAsync(client, Project, note.Id, unshipped.Name)).Id;
        FlowRunView paused = await UntilPausedAtAsync(client, flowRunId, "act");

        // The kit module is switched off, but it ships no agent of that name, so the reason names no module.
        Assert.Equal(
            $"Step 'act' names the agent 'absent', which resolution does not return as a published agent for project '{Project}'.",
            paused.PauseReason);
        Assert.Equal("Resume the flow run to perform step 'act' again.", paused.Lever);
        Assert.Empty(executor.Spawns);

        await daemon.StopAsync(None);
    }

    private static Task SetModulesAsync(RunningDaemon daemon, params string[] modules) =>
        daemon.Services.GetRequiredService<ProjectService>().SetModulesAsync(Principal.LocalOwner, Project, modules, None);

    private static async Task PublishAgentAsync(RunningDaemon daemon, AgentDefinition agent)
    {
        DefinitionService definitions = daemon.Services.GetRequiredService<DefinitionService>();
        Definition draft = await definitions.DraftAsync(
            Principal.LocalOwner, DefinitionKind.Agent, DefinitionScope.Project, Project, agent.Name,
            AgentDefinition.CanonicalJson(agent), agent.Hash, null, None);
        await definitions.PublishAsync(Principal.LocalOwner, Project, draft.Id, None);
    }

    private static async Task<FlowRunView> UntilPausedAtAsync(DaemonClient client, Guid flowRunId, string step)
    {
        FlowRunView? seen = null;
        await FlowRunDriver.UntilAsync(
            async () =>
            {
                seen = await FlowRunDriver.ShowAsync(client, Project, flowRunId);
                return seen is { Status: "paused" } && seen.Steps[^1].Step == step;
            },
            $"the flow run pauses at step '{step}'");
        return seen ?? throw new InvalidOperationException("The flow run was never read.");
    }

    private static Task<List<TypeView>> TypesAsync(DaemonClient client) =>
        client.GetAsync<List<TypeView>>($"/types?project={Project}", None);

    private static Task<List<FlowView>> FlowsAsync(DaemonClient client) =>
        client.GetAsync<List<FlowView>>($"/flows?project={Project}", None);

    private static Task<List<AgentView>> AgentsAsync(DaemonClient client) =>
        client.GetAsync<List<AgentView>>($"/agents?project={Project}", None);
}
