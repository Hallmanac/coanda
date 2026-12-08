using Coanda.Cli;
using Coanda.Cli.Commands;
using Coanda.Core;
using Coanda.Core.Agents;
using Coanda.Core.Agents.Events;
using Coanda.Core.Definitions;
using Coanda.Core.Registry;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Api.Portal;
using Coanda.Daemon.Definitions;
using Coanda.Daemon.Executors.ClaudeCode;
using Coanda.Daemon.FlowRuns;
using Coanda.Daemon.Store;
using Coanda.Daemon.SystemSteps;
using Fisher;
using JasperFx.Events;
using JasperFx.Events.Documents;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Daemon;

/// <summary>
/// The node-local overlay that runs a published agent of a project on another model and effort of its vendor on this
/// node alone: held in the node tenant only, set and cleared by the owner alone, refused for a value the vendor's
/// executor would refuse, for the window agent, and for an agent resolution does not return, and shown by the agent list.
/// </summary>
public sealed class AgentOverlayTests
{
    private const string Project = "alpha";
    private const string Outsider = "outsider";
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly Principal Owner = Principal.LocalOwner;
    private static readonly ModelSpec Overlaid = new("claude-code", "claude-opus-5-5", "low");

    [Fact]
    public async Task A_set_overlay_is_held_in_the_node_tenant_only_changes_no_definition_and_a_clear_ends_it()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp);
        AgentOverlayService overlays = daemon.Services.GetRequiredService<AgentOverlayService>();
        DefinitionService definitions = daemon.Services.GetRequiredService<DefinitionService>();
        IDocumentStore store = daemon.Services.GetRequiredService<IDocumentStore>();
        Definition before = Assert.IsType<Definition>(await definitions.ResolveAgentAsync(Owner, Project, "build", None));

        (AgentOverlay first, ModelSpec published) = await overlays.SetAsync(Owner, $" {Project} ", " build ", Overlaid.Model, Overlaid.Effort, None);
        Assert.Equal(SoftwareAgents.Build.Model, published);
        Assert.Equal((Project, "build", Overlaid), (first.Project, first.Agent, first.Spec));
        Assert.Equal(first.Id, Assert.Single(await overlays.OverlaysAsync(Owner, Project, None)).Id);

        // a later set replaces the model and effort in the same stream
        (AgentOverlay second, _) = await overlays.SetAsync(Owner, Project, "build", "claude-haiku-5-5", "medium", None);
        Assert.Equal(first.Id, second.Id);
        Assert.Equal(new ModelSpec("claude-code", "claude-haiku-5-5", "medium"), (await overlays.OverlayOfAsync(Owner, Project, "build", None))?.Spec);

        AgentOverlay cleared = await overlays.ClearAsync(Owner, Project, "build", None);
        Assert.Equal(second.Spec, cleared.Spec);
        Assert.Null(await overlays.OverlayOfAsync(Owner, Project, "build", None));
        Assert.Empty(await overlays.OverlaysAsync(Owner, Project, None));

        // a set after the clear sets it again in the same stream
        (AgentOverlay again, _) = await overlays.SetAsync(Owner, Project, "build", Overlaid.Model, Overlaid.Effort, None);
        Assert.Equal(first.Id, again.Id);
        Assert.Equal(Overlaid, (await overlays.OverlayOfAsync(Owner, Project, "build", None))?.Spec);

        await using (IQuerySession node = store.QuerySession(Tenants.Node))
        {
            IReadOnlyList<IEvent> events = await node.Events.FetchStreamAsync(first.Id, token: None);
            Assert.Equal(
                [typeof(AgentOverlaySet), typeof(AgentOverlaySet), typeof(AgentOverlayCleared), typeof(AgentOverlaySet)],
                events.Select(e => e.Data.GetType()));
            Assert.Equal(["agent_overlay_set", "agent_overlay_set", "agent_overlay_cleared", "agent_overlay_set"], events.Select(e => e.EventTypeName));
            Assert.Equal("claude-code", events.Select(e => e.Data).OfType<AgentOverlaySet>().Select(e => e.Vendor).Distinct().Single());
        }

        // nothing in the project's own tenant, which is all the ledger export reads, carries the overlay
        await using (IQuerySession own = store.QuerySession(Project))
        {
            Assert.Empty(await own.Query<AgentOverlay>().ToListAsync(None));
            Assert.Empty(await own.Events.FetchStreamAsync(first.Id, token: None));
            Assert.Empty(await own.Events.QueryEventsAsync(e => e.EventTypeName == "agent_overlay_set" || e.EventTypeName == "agent_overlay_cleared", None));
        }

        // the published agent and its content hash are as they were
        Definition after = Assert.IsType<Definition>(await definitions.ResolveAgentAsync(Owner, Project, "build", None));
        Assert.Equal((before.Id, before.ContentHash, before.VersionNumber, before.Content), (after.Id, after.ContentHash, after.VersionNumber, after.Content));
        Assert.Equal(SoftwareAgents.Build.Hash, after.ContentHash);

        await daemon.StopAsync(None);
    }

    public static TheoryData<Principal> NotOwners() =>
    [
        new Principal("flow-run:x", Role.Agent),
        FlowRunAdvancer.PrincipalFor(Ids.New()),
        Principal.ForSession(new SessionBinding(Project, Ids.New(), Ids.New())),
        new Principal("someone", Role.Member),
        DeriveParcelsSystemStep.PrincipalFor(Ids.New()),
        new Principal("trigger:some-key", Role.Member),
        Principal.ForModule("software"),
    ];

    [Theory]
    [MemberData(nameof(NotOwners))]
    public async Task Set_and_clear_are_refused_to_every_role_but_the_owner_and_leave_the_overlay_as_it_was(Principal caller)
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp);
        AgentOverlayService overlays = daemon.Services.GetRequiredService<AgentOverlayService>();
        await overlays.SetAsync(Owner, Project, "build", Overlaid.Model, Overlaid.Effort, None);

        DomainException set = await Assert.ThrowsAsync<DomainException>(() => overlays.SetAsync(caller, Project, "build", "claude-haiku-5-5", "high", None));
        Assert.Equal($"'agent.set-overlay' is not open to the {caller.Role} role.", set.Message);
        DomainException clear = await Assert.ThrowsAsync<DomainException>(() => overlays.ClearAsync(caller, Project, "build", None));
        Assert.Equal($"'agent.clear-overlay' is not open to the {caller.Role} role.", clear.Message);

        Assert.Equal(Overlaid, (await overlays.OverlayOfAsync(Owner, Project, "build", None))?.Spec);
        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task The_advancers_own_principal_reads_the_overlay_it_launches_with()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp);
        AgentOverlayService overlays = daemon.Services.GetRequiredService<AgentOverlayService>();
        await overlays.SetAsync(Owner, Project, "build", Overlaid.Model, Overlaid.Effort, None);

        Assert.Equal(Overlaid, (await overlays.OverlayOfAsync(FlowRunAdvancer.PrincipalFor(Ids.New()), Project, "build", None))?.Spec);
        await daemon.StopAsync(None);
    }

    [Theory]
    [InlineData("", "high", "its model '' is empty")]
    [InlineData("   ", "high", "its model '   ' holds white space")]
    [InlineData("claude opus", "high", "its model 'claude opus' holds white space")]
    [InlineData("claude-opus-5-5", "high\n", "its effort 'high\n' holds white space")]
    [InlineData("-x", "high", "its model '-x' begins with a hyphen")]
    [InlineData("--dangerously-skip-permissions", "high", "its model '--dangerously-skip-permissions' begins with a hyphen")]
    [InlineData("claude-opus-5-5", "--verbose", "its effort '--verbose' begins with a hyphen")]
    [InlineData("opus;rm", "high", "its model 'opus;rm' is not a plain token")]
    [InlineData("claude-opus-5-5", "h=igh", "its effort 'h=igh' is not a plain token")]
    public async Task A_value_the_vendors_executor_refuses_at_spawn_is_refused_and_leaves_the_overlay_as_it_was(string model, string effort, string rule)
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp);
        AgentOverlayService overlays = daemon.Services.GetRequiredService<AgentOverlayService>();
        await overlays.SetAsync(Owner, Project, "build", Overlaid.Model, Overlaid.Effort, None);

        DomainException refused = await Assert.ThrowsAsync<DomainException>(() => overlays.SetAsync(Owner, Project, "build", model, effort, None));
        Assert.StartsWith($"The overlay of agent 'build' in project '{Project}' was not set: {rule}", refused.Message, StringComparison.Ordinal);
        Assert.Equal(Overlaid, (await overlays.OverlayOfAsync(Owner, Project, "build", None))?.Spec);
        await daemon.StopAsync(None);
    }

    [Fact]
    public void Every_value_the_set_accepts_for_the_claude_code_vendor_is_one_its_executor_accepts()
    {
        string[] accepted = ["claude-opus-5-5", "opus[1m]", "high", "x_y.z"];
        foreach (string value in accepted)
        {
            Assert.Null(AgentOverlayDecider.RefusalOf(value) ?? AgentOverlayService.VendorRefusal("claude-code", value));
            Assert.True(ClaudeCodeInvocation.IsPlain(value));
        }

        // every vendor's model and effort are held to the plain token, whether or not an executor here runs the vendor
        Assert.Null(AgentOverlayService.VendorRefusal("codex", "gpt-5"));
        Assert.StartsWith("is not a plain token", AgentOverlayService.VendorRefusal("codex", "gpt-5;x"), StringComparison.Ordinal);
        Assert.StartsWith("is not a plain token", AgentOverlayService.VendorRefusal("codex", "h=igh"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_set_naming_the_agent_in_another_case_records_its_published_name_and_reuses_the_one_stream()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp);
        AgentOverlayService overlays = daemon.Services.GetRequiredService<AgentOverlayService>();
        IDocumentStore store = daemon.Services.GetRequiredService<IDocumentStore>();

        (AgentOverlay first, _) = await overlays.SetAsync(Owner, Project, "BUILD", Overlaid.Model, Overlaid.Effort, None);
        Assert.Equal("build", first.Agent);
        (AgentOverlay second, _) = await overlays.SetAsync(Owner, Project, "build", "claude-haiku-5-5", "medium", None);
        (AgentOverlay third, _) = await overlays.SetAsync(Owner, Project, "Build", Overlaid.Model, Overlaid.Effort, None);
        Assert.Equal([first.Id, first.Id], [second.Id, third.Id]);
        Assert.Equal(("build", Overlaid), (Assert.Single(await overlays.OverlaysAsync(Owner, Project, None)).Agent, third.Spec));
        Assert.Equal(Overlaid, (await overlays.OverlayOfAsync(Owner, Project, "bUiLd", None))?.Spec);

        AgentOverlay cleared = await overlays.ClearAsync(Owner, Project, "BUILD", None);
        Assert.Equal(first.Id, cleared.Id);
        Assert.Empty(await overlays.OverlaysAsync(Owner, Project, None));

        await using (IQuerySession node = store.QuerySession(Tenants.Node))
        {
            Assert.Single(await node.Query<AgentOverlay>().Where(o => o.Project == Project).ToListAsync(None));
            IReadOnlyList<IEvent> events = await node.Events.FetchStreamAsync(first.Id, token: None);
            Assert.Equal(["build", "build", "build"], events.Select(e => e.Data).OfType<AgentOverlaySet>().Select(e => e.Agent));
            Assert.Equal("build", Assert.Single(events.Select(e => e.Data).OfType<AgentOverlayCleared>()).Agent);
        }

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task An_overlay_set_in_another_case_is_listed_beside_its_agent_and_not_as_unapplied()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp);
        using var client = new DaemonClient(temp.Home);

        await client.PostAsync<AgentOverlayChangeView>("/agents/overlay", new AgentOverlaySetRequest(Project, "BUILD", Overlaid.Model, Overlaid.Effort), None);

        List<AgentView> agents = await client.GetAsync<List<AgentView>>($"/agents?project={Project}", None);
        Assert.Equal(Overlaid, Assert.Single(agents, a => a.Name == "build").Overlay);
        Assert.Equal(
            [$"Overlay of agent build on this node: {Overlaid} in place of its published {SoftwareAgents.Build.Model}."],
            AgentRendering.Overlays(Project, agents, await client.GetAsync<List<AgentOverlayView>>($"/agents/overlays?project={Project}", None)));

        // the list's own match is by name in any case, whatever case the overlay was recorded in
        var shouted = new AgentOverlayView("BUILD", Overlaid, "owner", DateTimeOffset.UnixEpoch);
        Assert.DoesNotContain(AgentRendering.Overlays(Project, agents, [shouted]), line => line.Contains("not applied", StringComparison.Ordinal));
        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task The_window_agent_an_agent_resolution_does_not_return_and_an_unregistered_project_are_refused()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp);
        AgentOverlayService overlays = daemon.Services.GetRequiredService<AgentOverlayService>();
        await PublishAsync(daemon, Outsider, SoftwareAgents.Build.Model, "window");

        DomainException window = await Assert.ThrowsAsync<DomainException>(() => overlays.SetAsync(Owner, Project, "window", Overlaid.Model, Overlaid.Effort, None));
        Assert.Equal($"Agent 'window' of project '{Project}' is the window agent, which no overlay covers; it runs with its published model spec.", window.Message);
        DomainException shouted = await Assert.ThrowsAsync<DomainException>(() => overlays.SetAsync(Owner, Project, "Window", Overlaid.Model, Overlaid.Effort, None));
        Assert.Equal(window.Message, shouted.Message);
        DomainException nobody = await Assert.ThrowsAsync<DomainException>(() => overlays.SetAsync(Owner, Project, "nobody", Overlaid.Model, Overlaid.Effort, None));
        Assert.Equal($"Resolution does not return 'nobody' as a published agent of project '{Project}', so no overlay of it was set.", nobody.Message);
        DomainException unregistered = await Assert.ThrowsAsync<DomainException>(() => overlays.SetAsync(Owner, "nowhere", "build", Overlaid.Model, Overlaid.Effort, None));
        Assert.Contains("coa project add", unregistered.Message, StringComparison.Ordinal);
        DomainException blank = await Assert.ThrowsAsync<DomainException>(() => overlays.SetAsync(Owner, Project, " ", Overlaid.Model, Overlaid.Effort, None));
        Assert.Equal($"An overlay in project '{Project}' needs the name of an agent; none was given.", blank.Message);

        Assert.Empty(await overlays.OverlaysAsync(Owner, Project, None));
        Assert.Empty(await overlays.OverlaysAsync(Owner, "nowhere", None));
        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_clear_succeeds_once_resolution_no_longer_returns_the_agent_and_is_refused_with_no_overlay_set()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp);
        AgentOverlayService overlays = daemon.Services.GetRequiredService<AgentOverlayService>();
        DefinitionService definitions = daemon.Services.GetRequiredService<DefinitionService>();
        Definition outsider = await PublishAsync(daemon, Outsider, SoftwareAgents.Build.Model);
        await overlays.SetAsync(Owner, Project, Outsider, Overlaid.Model, Overlaid.Effort, None);
        await definitions.RetireAsync(Owner, Project, outsider.Id, None);
        Assert.Null(await definitions.ResolveAgentAsync(Owner, Project, Outsider, None));

        // held, and listed, though not applied
        Assert.Equal(Outsider, Assert.Single(await overlays.OverlaysAsync(Owner, Project, None)).Agent);

        AgentOverlay cleared = await overlays.ClearAsync(Owner, Project, Outsider, None);
        Assert.Equal(Overlaid, cleared.Spec);
        Assert.Empty(await overlays.OverlaysAsync(Owner, Project, None));

        DomainException again = await Assert.ThrowsAsync<DomainException>(() => overlays.ClearAsync(Owner, Project, Outsider, None));
        Assert.Equal($"This node holds no overlay of agent '{Outsider}' in project '{Project}', so there is none to clear.", again.Message);
        DomainException never = await Assert.ThrowsAsync<DomainException>(() => overlays.ClearAsync(Owner, Project, "build", None));
        Assert.StartsWith("This node holds no overlay of agent 'build'", never.Message, StringComparison.Ordinal);
        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task The_cli_client_sets_lists_and_clears_an_overlay_through_the_running_daemon()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp);
        using var client = new DaemonClient(temp.Home);
        Definition outsider = await PublishAsync(daemon, Outsider, SoftwareAgents.Build.Model);

        AgentOverlayChangeView set = await client.PostAsync<AgentOverlayChangeView>(
            "/agents/overlay", new AgentOverlaySetRequest(Project, "build", Overlaid.Model, Overlaid.Effort), None);
        Assert.Equal(
            [
                "Agent      build",
                $"Published  {SoftwareAgents.Build.Model}",
                $"Overlay    {Overlaid}",
                $"The overlay applies to this node only: the next launch of agent build in project {Project} here runs with it, and every other node launches the agent with its published model spec.",
            ],
            AgentRendering.Set(set));
        await client.PostAsync<AgentOverlayChangeView>("/agents/overlay", new AgentOverlaySetRequest(Project, Outsider, Overlaid.Model, Overlaid.Effort), None);

        DomainException refused = await Assert.ThrowsAsync<DomainException>(() => client.PostAsync<AgentOverlayChangeView>(
            "/agents/overlay", new AgentOverlaySetRequest(Project, "build", "-x", "high"), None));
        Assert.Contains("begins with a hyphen", refused.Message, StringComparison.Ordinal);

        // each overlaid agent's overlay is printed after the table beside its published model spec, and no other agent's
        List<AgentView> agents = await client.GetAsync<List<AgentView>>($"/agents?project={Project}", None);
        Assert.Equal(Overlaid, Assert.Single(agents, a => a.Name == "build").Overlay);
        Assert.All(agents.Where(a => a.Name is not "build" and not Outsider), a => Assert.Null(a.Overlay));
        string buildLine = $"Overlay of agent build on this node: {Overlaid} in place of its published {SoftwareAgents.Build.Model}.";
        Assert.Equal(
            [buildLine, $"Overlay of agent {Outsider} on this node: {Overlaid} in place of its published {SoftwareAgents.Build.Model}."],
            AgentRendering.Overlays(Project, agents, await client.GetAsync<List<AgentOverlayView>>($"/agents/overlays?project={Project}", None)));

        // once resolution no longer returns the outsider, its overlay is listed after the agents as not applied
        await daemon.Services.GetRequiredService<DefinitionService>().RetireAsync(Owner, Project, outsider.Id, None);
        agents = await client.GetAsync<List<AgentView>>($"/agents?project={Project}", None);
        List<AgentOverlayView> held = await client.GetAsync<List<AgentOverlayView>>($"/agents/overlays?project={Project}", None);
        Assert.Equal(["build", Outsider], held.Select(o => o.Agent));
        Assert.Equal(
            [buildLine, $"Overlay of agent {Outsider} on this node, {Overlaid}: not applied, since resolution returns no published agent {Outsider} for project {Project}."],
            AgentRendering.Overlays(Project, agents, held));

        AgentOverlayChangeView cleared = await client.PostAsync<AgentOverlayChangeView>("/agents/overlay/clear", new AgentOverlayClearRequest(Project, "build"), None);
        Assert.Equal(
            $"Cleared this node's overlay of agent build in project {Project}, {Overlaid}; its next launch here runs with its published model spec, {SoftwareAgents.Build.Model}.",
            AgentRendering.Cleared(cleared));
        AgentOverlayChangeView gone = await client.PostAsync<AgentOverlayChangeView>("/agents/overlay/clear", new AgentOverlayClearRequest(Project, Outsider), None);
        Assert.Null(gone.Published);
        Assert.EndsWith($"resolution returns no published agent {Outsider} for the project now.", AgentRendering.Cleared(gone), StringComparison.Ordinal);
        Assert.Null(Assert.Single(await client.GetAsync<List<AgentView>>($"/agents?project={Project}", None), a => a.Name == "build").Overlay);

        await daemon.StopAsync(None);
    }

    [Fact]
    public void An_overlay_set_against_another_vendor_is_marked_in_the_agent_list()
    {
        var agent = new AgentView("build", 2, new ModelSpec("codex", "gpt-5", "high"), "0123456789abcdef", Overlaid);

        Assert.Equal(
            [$"Overlay of agent build on this node, {Overlaid}: set against the vendor claude-code, but its published model spec is codex/gpt-5/high, so a launch of it pauses until the overlay is set again or cleared."],
            AgentRendering.Overlays(Project, [agent], []));
    }

    [Fact]
    public void Neither_overlay_command_nor_the_overlay_list_is_open_to_a_portal_session()
    {
        Assert.Equal(PortalReach.Refused, PortalAllowlist.Reaches["POST /agents/overlay"]);
        Assert.Equal(PortalReach.Refused, PortalAllowlist.Reaches["POST /agents/overlay/clear"]);
        Assert.Equal(PortalReach.Refused, PortalAllowlist.Reaches["GET /agents/overlays"]);
    }

    private static async Task<RunningDaemon> StartAsync(TemporaryHome temp)
    {
        RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        return daemon;
    }

    /// <summary>Publishes a project-scope agent named <paramref name="name"/> like the shipped build agent, with <paramref name="model"/>.</summary>
    internal static async Task<Definition> PublishAsync(RunningDaemon daemon, string name, ModelSpec model, string? alsoAs = null)
    {
        DefinitionService definitions = daemon.Services.GetRequiredService<DefinitionService>();
        Definition published = await PublishOneAsync(definitions, name, model);
        if (alsoAs is not null)
        {
            await PublishOneAsync(definitions, alsoAs, model);
        }

        return published;
    }

    private static async Task<Definition> PublishOneAsync(DefinitionService definitions, string name, ModelSpec model)
    {
        AgentDefinition agent = SoftwareAgents.Build with { Name = name, Model = model };
        Definition draft = await definitions.DraftAsync(
            Owner, DefinitionKind.Agent, DefinitionScope.Project, Project, agent.Name, AgentDefinition.CanonicalJson(agent), agent.Hash, null, None);
        return await definitions.PublishAsync(Owner, Project, draft.Id, None);
    }
}
