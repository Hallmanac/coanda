using Coanda.Cli;
using Coanda.Core.Agents;
using Coanda.Core.Definitions;
using Coanda.Core.Registry;
using Coanda.Daemon;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Definitions;
using Coanda.Daemon.Store;
using Fisher;
using JasperFx.Events.Documents;

namespace Coanda.Tests.Daemon;

public sealed class AgentListTests
{
    /// <summary>
    /// Starts a daemon over <paramref name="home"/>, acts, and stops it; <paramref name="newHome"/> starts over
    /// the home as it is, for a test whose subject is the first start on a home with no record.
    /// </summary>
    /// <summary>
    /// Runs the daemon on <paramref name="home"/>, registers <paramref name="projects"/> with the software module
    /// switched on, so its agents resolve there, hands <paramref name="act"/> a client, and stops the daemon.
    /// </summary>
    private static async Task RunAndStopAsync(NodeHome home, Func<DaemonClient, Task> act, bool newHome = false, string[]? projects = null)
    {
        await using RunningDaemon daemon = newHome
            ? await Daemons.StartOnNewHomeAsync(home, CancellationToken.None)
            : await Daemons.StartAsync(home, CancellationToken.None);
        foreach (string project in projects ?? [])
        {
            await RegisteredProjects.AddAsync(daemon, project, CancellationToken.None);
        }

        using var client = new DaemonClient(home);
        await act(client);
        await client.StopAsync(CancellationToken.None);
        await daemon.WaitForShutdownAsync(CancellationToken.None);
    }

    private static async Task<List<Definition>> AgentsInStoreAsync(NodeHome home)
    {
        await using IDocumentStore store = StoreConfiguration.Open(home.DatabasePath);
        await using IQuerySession session = store.QuerySession(Tenants.Node);
        IReadOnlyList<Definition> all = await session.Query<Definition>().ToListAsync(CancellationToken.None);
        return [.. all.Where(d => d.Kind == DefinitionKind.Agent)];
    }

    private static async Task<int> AgentEventCountAsync(NodeHome home)
    {
        await using IDocumentStore store = StoreConfiguration.Open(home.DatabasePath);
        await using IQuerySession session = store.QuerySession(Tenants.Node);
        int events = 0;
        foreach (Definition definition in (await session.Query<Definition>().ToListAsync(CancellationToken.None)).Where(d => d.Kind == DefinitionKind.Agent))
        {
            events += (await session.Events.FetchStreamAsync(definition.Id, token: CancellationToken.None)).Count;
        }

        return events;
    }

    [Fact]
    public async Task A_fresh_node_home_holds_the_shipped_agents_of_the_software_record_and_evals_modules_published_and_a_second_start_appends_nothing()
    {
        using var temp = new TemporaryHome();
        AgentDefinition[] shipped = [.. SoftwareAgents.All, RecordDefinitions.DistillAgent];

        await RunAndStopAsync(temp.Home, _ => Task.CompletedTask, newHome: true);

        List<Definition> all = await AgentsInStoreAsync(temp.Home);
        // The evals module's judge is the only agent another module brings, and it is its own module's.
        Definition judge = Assert.Single(all, d => d.Module == EvalsDefinitions.Manifest.Name);
        Assert.Equal(
            (EvalsDefinitions.JudgeAgent.Name, EvalsDefinitions.JudgeAgent.Hash, DefinitionScope.Module, DefinitionStatus.Published, 1),
            (judge.Name, judge.ContentHash, judge.Scope, judge.Status, judge.VersionNumber));
        List<Definition> held = [.. all.Where(d => d.Module != EvalsDefinitions.Manifest.Name)];
        Assert.Equal(shipped.Length + 1, all.Count);
        Assert.Equal(shipped.Length, held.Count);
        Assert.All(held, d => Assert.True(d.Scope == DefinitionScope.Module && d.Status == DefinitionStatus.Published && d.VersionNumber == 1));
        Assert.Equal(shipped.OrderBy(a => a.Name, StringComparer.Ordinal).Select(a => (a.Name, a.Hash)), held.OrderBy(d => d.Name, StringComparer.Ordinal).Select(d => (d.Name, d.ContentHash)));
        Assert.All(held, d => Assert.True(AgentDefinition.FromJson(d.Content).Hash == d.ContentHash));
        int events = await AgentEventCountAsync(temp.Home);
        Assert.Equal(2 * (shipped.Length + 1), events);

        await RunAndStopAsync(temp.Home, _ => Task.CompletedTask);

        Assert.Equal(events, await AgentEventCountAsync(temp.Home));
    }

    [Fact]
    public async Task The_agent_list_endpoint_shows_exactly_the_seven_shipped_agents_on_a_fresh_node_home()
    {
        using var temp = new TemporaryHome();

        await RunAndStopAsync(temp.Home, async client =>
        {
            List<AgentView> agents = await client.GetAsync<List<AgentView>>("/agents?project=alpha", CancellationToken.None);

            Assert.Equivalent(SoftwareAgents.All.Select(a => (a.Name, 1, a.Model, a.Hash)), agents.Select(a => (a.Name, a.Version, a.Model, a.Hash)), strict: true);
            Assert.Equal(SoftwareAgents.All.Count, agents.Count);
        },
        newHome: true,
        projects: ["alpha"]);
    }

    [Fact]
    public async Task A_project_agent_published_in_one_project_shows_there_and_not_in_another()
    {
        using var temp = new TemporaryHome();
        await RunAndStopAsync(temp.Home, _ => Task.CompletedTask, projects: ["alpha", "beta"]);

        AgentDefinition custom = SoftwareAgents.Fix with { Persona = SoftwareAgents.Fix.Persona with { Role = "A house-style fixer." } };
        await using (IDocumentStore store = StoreConfiguration.Open(temp.Home.DatabasePath))
        {
            var definitions = new DefinitionService(store, TimeProvider.System, systemSteps: ShippedSystemSteps.Names);
            Definition draft = await definitions.DraftAsync(
                Principal.LocalOwner, DefinitionKind.Agent, DefinitionScope.Project, "alpha", "fix",
                AgentDefinition.CanonicalJson(custom), custom.Hash, new ForkBase("fix", "software", SoftwareDefinitions.Manifest.Version, SoftwareAgents.Fix.Hash), CancellationToken.None);
            await definitions.PublishAsync(Principal.LocalOwner, "alpha", draft.Id, CancellationToken.None);
        }

        await RunAndStopAsync(temp.Home, async client =>
        {
            List<AgentView> alpha = await client.GetAsync<List<AgentView>>("/agents?project=alpha", CancellationToken.None);
            List<AgentView> beta = await client.GetAsync<List<AgentView>>("/agents?project=beta", CancellationToken.None);

            Assert.Equal(SoftwareAgents.All.Count, alpha.Count);
            Assert.Equal(custom.Hash, alpha.Single(a => a.Name == "fix").Hash);
            Assert.Equal(SoftwareAgents.Fix.Hash, beta.Single(a => a.Name == "fix").Hash);
        });
    }

    [Fact]
    public void Every_role_may_list_agents()
    {
        foreach (Role role in Enum.GetValues<Role>())
        {
            Assert.NotNull(CommandRegistry.Require("agent.list", new Principal("someone", role)));
        }
    }
}
