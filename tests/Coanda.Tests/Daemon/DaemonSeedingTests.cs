using Coanda.Cli;
using Coanda.Core;
using Coanda.Core.Agents;
using Coanda.Core.Definitions;
using Coanda.Core.Flows;
using Coanda.Core.Registry;
using Coanda.Core.Types;
using Coanda.Daemon;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Definitions;
using Coanda.Daemon.Store;
using Coanda.Modules.Software;
using Coanda.Tests.Core;
using Fisher;
using JasperFx.Events.Documents;

namespace Coanda.Tests.Daemon;

public sealed class DaemonSeedingTests
{
    /// <summary>The shipped build flow's hash, its security reviewer included.</summary>
    private const string BuildHash = "c6dd9bb5e57de3cd";

    /// <summary>The shipped merge flow's hash, its hold included.</summary>
    private const string MergeHash = "daf95e36659622d6";

    /// <summary>The shipped discovery flow's hash, which a start publishes as the newest discovery version.</summary>
    private const string DiscoveryHash = "4be87533509f5488";

    /// <summary>The shipped refine flow's hash, since it came to challenge a ready task and pause for a person.</summary>
    private const string RefineHash = Coanda.Tests.Core.SoftwareFlowsTests.RefineHash;

    /// <summary>The shipped review-on-assignment flow's hash, since it came to run the pull request diff step before the confined reviewer.</summary>
    private const string ReviewOnAssignmentHash = "632359b350bf4f4e";

    private static async Task<List<TypeView>> TypesAsync(DaemonClient client, string project) =>
        await client.GetAsync<List<TypeView>>($"/types?project={Uri.EscapeDataString(project)}", CancellationToken.None);

    /// <summary>
    /// Starts a daemon hosting the software module as it ships over <paramref name="home"/> as it is, since what a start seeds into a home with no
    /// record is these tests' subject, registers <paramref name="projects"/> with the software module switched on,
    /// so its definitions resolve there, acts, and stops it.
    /// </summary>
    private static async Task RunAndStopAsync(NodeHome home, Func<DaemonClient, Task> act, string[]? projects = null)
    {
        await using RunningDaemon daemon = await Daemons.StartOnNewHomeAsync(home, new DaemonOptions(), new SoftwareHosting { ModulePath = SoftwareModules.Shipped }, CancellationToken.None);
        foreach (string project in projects ?? [])
        {
            await RegisteredProjects.AddAsync(daemon, project, CancellationToken.None);
        }

        using var client = new DaemonClient(home);
        await act(client);
        await client.StopAsync(CancellationToken.None);
        await daemon.WaitForShutdownAsync(CancellationToken.None);
    }

    private static async Task<int> StreamCountAsync(NodeHome home)
    {
        await using IDocumentStore store = StoreConfiguration.Open(home.DatabasePath);
        await using IQuerySession session = store.QuerySession(Tenants.Node);
        int events = 0;
        foreach (Definition definition in await session.Query<Definition>().ToListAsync(CancellationToken.None))
        {
            events += (await session.Events.FetchStreamAsync(definition.Id, token: CancellationToken.None)).Count;
        }

        return events;
    }

    [Fact]
    public async Task Starting_the_daemon_seeds_the_shipped_types_and_a_second_start_appends_nothing()
    {
        using var temp = new TemporaryHome();

        await RunAndStopAsync(temp.Home, async client =>
        {
            List<TypeView> types = await TypesAsync(client, "alpha");
            Assert.Equal(SoftwareTypes.All.Select(t => (t.Name, t.Hash)), types.Select(t => (t.Name, t.Hash)));
        },
        ["alpha"]);
        int afterFirst = await StreamCountAsync(temp.Home);
        // Each definition the software, record, and evals modules bring is drafted and published once.
        Assert.Equal((SoftwareDefinitions.All.Count + RecordDefinitions.All.Count + EvalsDefinitions.All.Count) * 2, afterFirst);

        await RunAndStopAsync(temp.Home, _ => Task.CompletedTask);
        Assert.Equal(afterFirst, await StreamCountAsync(temp.Home));
    }

    [Fact]
    public async Task The_type_list_endpoint_takes_a_project_and_shows_that_projects_own_types()
    {
        using var temp = new TemporaryHome();
        await RunAndStopAsync(temp.Home, _ => Task.CompletedTask, ["beta"]);

        ParcelType qa = SoftwareTypes.UnownedTask with { EntryStages = ["refine", "build"] };
        await using (IDocumentStore store = StoreConfiguration.Open(temp.Home.DatabasePath))
        {
            var definitions = new DefinitionService(store, TimeProvider.System, systemSteps: PreviousFlows.SystemSteps);
            await RegisteredProjects.AddAsync(store, "alpha", CancellationToken.None);
            Definition draft = await definitions.DraftParcelTypeAsync(Principal.LocalOwner, DefinitionScope.Project, "alpha", qa, null, CancellationToken.None);
            await definitions.PublishAsync(Principal.LocalOwner, "alpha", draft.Id, CancellationToken.None);
        }

        await RunAndStopAsync(temp.Home, async client =>
        {
            Assert.Equal(qa.Hash, (await TypesAsync(client, "alpha")).Single(t => t.Name == "task").Hash);
            Assert.Equal(SoftwareTypes.Task.Hash, (await TypesAsync(client, "beta")).Single(t => t.Name == "task").Hash);

            ParcelView added = await client.PostAsync<ParcelView>(
                "/parcels", new ParcelAddRequest("alpha", "task", "Starts building", "build"), CancellationToken.None);
            Assert.Equal(qa.Hash, added.TypeHash);

            DomainException exception = await Assert.ThrowsAsync<DomainException>(() => client.GetAsync<List<TypeView>>("/types?project=_node", CancellationToken.None));
            Assert.Contains("reserved for node-level records", exception.Message, StringComparison.Ordinal);
        });
    }

    private static async Task<List<FlowView>> FlowsAsync(DaemonClient client, string project) =>
        await client.GetAsync<List<FlowView>>($"/flows?project={Uri.EscapeDataString(project)}", CancellationToken.None);

    [Fact]
    public async Task Starting_the_daemon_seeds_the_four_shipped_flows_as_published_shipped_scope_definitions_and_a_second_start_appends_nothing()
    {
        using var temp = new TemporaryHome();

        await RunAndStopAsync(temp.Home, _ => Task.CompletedTask);
        int afterFirst = await StreamCountAsync(temp.Home);
        // Each definition the software, record, and evals modules bring is drafted and published once.
        Assert.Equal((SoftwareDefinitions.All.Count + RecordDefinitions.All.Count + EvalsDefinitions.All.Count) * 2, afterFirst);

        await using (IDocumentStore store = StoreConfiguration.Open(temp.Home.DatabasePath))
        {
            await using IQuerySession session = store.QuerySession(Tenants.Node);
            IReadOnlyList<Definition> all = await session.Query<Definition>().ToListAsync(CancellationToken.None);
            List<Definition> flows = [.. all.Where(d => d.Kind == DefinitionKind.Flow && d.Module == SoftwareSteps.Module)];
            Assert.Equivalent(SoftwareFlows.All.Select(f => (f.Name, f.Hash)), flows.Select(d => (d.Name, d.ContentHash)), strict: true);
            Assert.All(flows, d => Assert.True(d.Scope == DefinitionScope.Module && d.Status == DefinitionStatus.Published && d.VersionNumber == 1));
            Assert.All(flows, d => Assert.True(Flow.FromJson(d.Content).Hash == d.ContentHash));
        }

        await RunAndStopAsync(temp.Home, _ => Task.CompletedTask);
        Assert.Equal(afterFirst, await StreamCountAsync(temp.Home));
    }

    [Fact]
    public async Task The_flow_list_endpoint_returns_exactly_the_seven_shipped_flows_on_a_fresh_node_home()
    {
        using var temp = new TemporaryHome();

        await RunAndStopAsync(temp.Home, async client =>
        {
            List<FlowView> flows = await FlowsAsync(client, "alpha");

            Assert.Equal(SoftwareFlows.All.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Select(f => (f.Name, 1, f.Hash)), flows.Select(f => (f.Name, f.Version, f.Hash)));
            Assert.Equivalent(new[] { "build", "merge", "rebase", "discovery", "review-on-assignment", "refine", "courier" }, flows.Select(f => f.Name), strict: true);

            DomainException exception = await Assert.ThrowsAsync<DomainException>(() => client.GetAsync<List<FlowView>>("/flows?project=_node", CancellationToken.None));
            Assert.Contains("reserved for node-level records", exception.Message, StringComparison.Ordinal);
        },
        ["alpha"]);
    }

    [Fact]
    public async Task A_project_flow_overrides_the_shipped_one_in_that_project_only()
    {
        using var temp = new TemporaryHome();
        await RunAndStopAsync(temp.Home, _ => Task.CompletedTask, ["alpha", "beta"]);

        Flow quick = SoftwareFlows.ReviewOnAssignment with { Budget = 1m };
        await using (IDocumentStore store = StoreConfiguration.Open(temp.Home.DatabasePath))
        {
            var definitions = new DefinitionService(store, TimeProvider.System, systemSteps: PreviousFlows.SystemSteps);
            Definition draft = await definitions.DraftAsync(
                Principal.LocalOwner, DefinitionKind.Flow, DefinitionScope.Project, "alpha",
                quick.Name, Flow.CanonicalJson(quick), quick.Hash, null, CancellationToken.None);
            await definitions.PublishAsync(Principal.LocalOwner, "alpha", draft.Id, CancellationToken.None);
        }

        await RunAndStopAsync(temp.Home, async client =>
        {
            Assert.Equal(quick.Hash, (await FlowsAsync(client, "alpha")).Single(f => f.Name == "review-on-assignment").Hash);
            Assert.Equal(SoftwareFlows.ReviewOnAssignment.Hash, (await FlowsAsync(client, "beta")).Single(f => f.Name == "review-on-assignment").Hash);
        });
    }

    [Fact]
    public void The_flow_list_query_is_open_to_every_role()
    {
        foreach (Role role in Enum.GetValues<Role>())
        {
            Assert.Equal(EntryKind.Query, CommandRegistry.Require("flow.list", new Principal("someone", role)).Kind);
        }
    }

    [Fact]
    public async Task Seeding_a_store_that_holds_the_earlier_shipped_flows_publishes_the_merge_flow_beside_them()
    {
        using var temp = new TemporaryHome();
        ModuleDefinition[] earlier = [.. SoftwareFlows.All.Where(c => c.Name != "merge").Select(ModuleDefinition.FromFlow)];
        await using IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath, [.. SoftwareDefinitions.ParcelTypes, .. earlier]);
        var definitions = new DefinitionService(store, TimeProvider.System, systemSteps: PreviousFlows.SystemSteps);

        await definitions.ImportAsync(SoftwareDefinitions.Artifact(SoftwareDefinitions.All), CancellationToken.None);

        await using IQuerySession session = store.QuerySession(Tenants.Node);
        IReadOnlyList<Definition> all = await session.Query<Definition>().ToListAsync(CancellationToken.None);
        List<Definition> flows = [.. all.Where(d => d.Kind == DefinitionKind.Flow && d.Module == SoftwareSteps.Module)];
        // the merge flow is published as its first version and the others are left as they were
        Assert.Equivalent(SoftwareFlows.All.Select(c => (c.Name, 1, c.Hash)), flows.Select(d => (d.Name, d.VersionNumber, d.ContentHash)), strict: true);
        Assert.All(flows, d => Assert.True(d.Status == DefinitionStatus.Published && d.Scope == DefinitionScope.Module));
    }

    [Fact]
    public async Task The_build_flows_new_hash_seeds_as_the_next_version_of_the_one_without_field_declarations()
    {
        using var temp = new TemporaryHome();
        Flow previous = PreviousFlows.BuildWithGatedMerge;
        Flow before = previous with { Steps = [.. previous.Steps.Select(s => s with { Fields = [] })] };
        await using IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath, [ModuleDefinition.FromFlow(before)]);
        var definitions = new DefinitionService(store, TimeProvider.System, systemSteps: PreviousFlows.SystemSteps);

        IReadOnlyList<Definition> seeded = await definitions.ImportAsync(SoftwareDefinitions.Artifact(SoftwareDefinitions.All), CancellationToken.None);

        Definition build = seeded.Single(d => d.Kind == DefinitionKind.Flow && d.Name == "build");
        Assert.Equal(2, build.VersionNumber);
        Assert.Equal(SoftwareFlows.Build.Hash, build.ContentHash);
    }

    [Fact]
    public async Task The_build_flows_new_hash_seeds_as_the_next_version_of_the_one_without_source_declarations()
    {
        using var temp = new TemporaryHome();
        Flow previous = PreviousFlows.BuildWithGatedMerge;
        Flow before = previous with { Steps = [.. previous.Steps.Select(s => s with { Sources = [] })] };
        Assert.NotEqual(previous.Hash, before.Hash);
        await using IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath, [ModuleDefinition.FromFlow(before)]);
        var definitions = new DefinitionService(store, TimeProvider.System, systemSteps: PreviousFlows.SystemSteps);

        IReadOnlyList<Definition> seeded = await definitions.ImportAsync(SoftwareDefinitions.Artifact(SoftwareDefinitions.All), CancellationToken.None);

        Definition build = seeded.Single(d => d.Kind == DefinitionKind.Flow && d.Name == "build");
        Assert.Equal(2, build.VersionNumber);
        Assert.Equal(SoftwareFlows.Build.Hash, build.ContentHash);
    }

    [Fact]
    public async Task Seeding_a_store_that_holds_the_build_flow_of_the_gated_merge_publishes_the_one_ending_at_the_open_pull_request_as_the_next_version()
    {
        using var temp = new TemporaryHome();
        Flow previous = PreviousFlows.BuildWithGatedMerge;
        Flow beforeSources = previous with { Steps = [.. previous.Steps.Select(s => s with { Sources = [] })] };
        await using IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath, [ModuleDefinition.FromFlow(beforeSources)]);
        var definitions = new DefinitionService(store, TimeProvider.System, systemSteps: PreviousFlows.SystemSteps);
        await definitions.ImportAsync(SoftwareDefinitions.Artifact([ModuleDefinition.FromFlow(previous)]), CancellationToken.None);

        IReadOnlyList<Definition> seeded = await definitions.ImportAsync(SoftwareDefinitions.Artifact(SoftwareDefinitions.All), CancellationToken.None);

        Definition build = seeded.Single(d => d.Kind == DefinitionKind.Flow && d.Name == "build");
        Assert.Equal(3, build.VersionNumber);
        Assert.Equal(DefinitionStatus.Published, build.Status);
        Assert.Equal(SoftwareFlows.Build.Hash, build.ContentHash);
        Assert.NotEqual(previous.Hash, build.ContentHash);
        Assert.DoesNotContain(Flow.FromJson(build.Content).Steps, s => s.Name == "gated-merge");
    }

    [Fact]
    public async Task Seeding_a_store_that_holds_the_merge_flow_before_its_rebase_lap_publishes_the_new_one_as_its_next_version()
    {
        using var temp = new TemporaryHome();
        Flow previous = PreviousFlows.MergeWithoutRebase;
        await using IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath, [ModuleDefinition.FromFlow(previous)]);
        var definitions = new DefinitionService(store, TimeProvider.System, systemSteps: PreviousFlows.SystemSteps);

        IReadOnlyList<Definition> seeded = await definitions.ImportAsync(SoftwareDefinitions.Artifact(SoftwareDefinitions.All), CancellationToken.None);

        Definition merge = seeded.Single(d => d.Kind == DefinitionKind.Flow && d.Name == "merge");
        Assert.Equal(2, merge.VersionNumber);
        Assert.Equal(DefinitionStatus.Published, merge.Status);
        Assert.Equal(SoftwareFlows.Merge.Hash, merge.ContentHash);
        Assert.NotEqual(previous.Hash, merge.ContentHash);
        Assert.Equal(["hold", "gated-merge", "wait-for-checks", "worktree", "rebase"], Flow.FromJson(merge.Content).Steps.Select(s => s.Name));
    }

    [Fact]
    public async Task A_start_against_a_store_holding_the_merge_flow_before_its_hold_publishes_the_new_one_as_its_next_version_and_the_other_flows_keep_their_hashes()
    {
        using var temp = new TemporaryHome();
        Flow[] others = [SoftwareFlows.Build, SoftwareFlows.Rebase, SoftwareFlows.Discovery, SoftwareFlows.ReviewOnAssignment];
        // the flows as a node seeded before the merge's hold holds them
        IDocumentStore seeded = await SeededStore.OpenAsync(
            temp.Home.DatabasePath,
            [.. SoftwareDefinitions.ParcelTypes, ModuleDefinition.FromFlow(PreviousFlows.MergeBeforeHold), .. others.Select(ModuleDefinition.FromFlow)]);
        await seeded.DisposeAsync();

        await RunAndStopAsync(temp.Home, _ => Task.CompletedTask);

        await using IDocumentStore store = StoreConfiguration.Open(temp.Home.DatabasePath);
        await using IQuerySession session = store.QuerySession(Tenants.Node);
        List<Definition> flows = [.. (await session.Query<Definition>().ToListAsync(CancellationToken.None)).Where(d => d.Kind == DefinitionKind.Flow && d.Module == SoftwareSteps.Module)];
        Assert.Equal(
            [
                (1, "3ea9bf7b75a6e9f4", DefinitionStatus.Published),
                (2, MergeHash, DefinitionStatus.Published),
            ],
            flows.Where(d => d.Name == "merge").OrderBy(d => d.VersionNumber).Select(d => (d.VersionNumber, d.ContentHash, d.Status)));
        Assert.Equal(
            [CoreSystemSteps.WaitForHuman, SoftwareSteps.GatedMerge, CoreSystemSteps.Timer, SoftwareSteps.Worktree, SoftwareSteps.Rebase],
            Flow.FromJson(flows.Single(d => d.Name == "merge" && d.VersionNumber == 2).Content).Steps.Select(s => s.SystemStep));
        Assert.Equivalent(
            new[]
            {
                ("build", 1, BuildHash),
                ("rebase", 1, "fcea4a4c035a0144"),
                ("discovery", 1, DiscoveryHash),
                ("review-on-assignment", 1, ReviewOnAssignmentHash),
                ("refine", 1, RefineHash),
                ("courier", 1, "f2c6797c8d7b1dcb"),
            },
            flows.Where(d => d.Name != "merge").Select(d => (d.Name, d.VersionNumber, d.ContentHash)),
            strict: true);
    }

    [Fact]
    public async Task A_start_against_a_store_holding_the_refine_flow_before_its_challenge_publishes_the_new_one_as_its_next_version_and_the_other_flows_keep_their_hashes()
    {
        using var temp = new TemporaryHome();
        Flow[] others = [SoftwareFlows.Build, SoftwareFlows.Merge, SoftwareFlows.Rebase, SoftwareFlows.Discovery, SoftwareFlows.ReviewOnAssignment, SoftwareFlows.Courier];
        // the flows as a node seeded before the refine flow challenged a ready task and paused for a person holds them
        IDocumentStore seeded = await SeededStore.OpenAsync(
            temp.Home.DatabasePath,
            [.. SoftwareDefinitions.ParcelTypes, ModuleDefinition.FromFlow(PreviousFlows.RefineBeforeChallenge), .. others.Select(ModuleDefinition.FromFlow)]);
        await seeded.DisposeAsync();

        await RunAndStopAsync(temp.Home, _ => Task.CompletedTask);

        await using IDocumentStore store = StoreConfiguration.Open(temp.Home.DatabasePath);
        await using IQuerySession session = store.QuerySession(Tenants.Node);
        List<Definition> flows = [.. (await session.Query<Definition>().ToListAsync(CancellationToken.None)).Where(d => d.Kind == DefinitionKind.Flow && d.Module == SoftwareSteps.Module)];
        Assert.Equal(
            [
                (1, "234c40c4476b19d7", DefinitionStatus.Published),
                (2, RefineHash, DefinitionStatus.Published),
            ],
            flows.Where(d => d.Name == "refine").OrderBy(d => d.VersionNumber).Select(d => (d.VersionNumber, d.ContentHash, d.Status)));
        Assert.Equal(
            [SoftwareSteps.Checkout, "refine", "challenger", CoreSystemSteps.WaitForHuman],
            Flow.FromJson(flows.Single(d => d.Name == "refine" && d.VersionNumber == 2).Content).Steps.Select(s => s.SystemStep ?? s.Agent));
        Assert.Equivalent(
            new[]
            {
                ("build", 1, BuildHash),
                ("merge", 1, MergeHash),
                ("rebase", 1, "fcea4a4c035a0144"),
                ("discovery", 1, DiscoveryHash),
                ("review-on-assignment", 1, ReviewOnAssignmentHash),
                ("courier", 1, "f2c6797c8d7b1dcb"),
            },
            flows.Where(d => d.Name != "refine").Select(d => (d.Name, d.VersionNumber, d.ContentHash)),
            strict: true);
    }

    [Fact]
    public async Task A_start_against_a_store_holding_the_review_on_assignment_flow_before_its_diff_step_publishes_the_new_one_as_its_next_version_and_the_other_flows_keep_their_hashes()
    {
        using var temp = new TemporaryHome();
        Flow[] others = [SoftwareFlows.Build, SoftwareFlows.Merge, SoftwareFlows.Rebase, SoftwareFlows.Discovery];
        // the flows as a node seeded before review-on-assignment ran the pull request diff step holds them
        IDocumentStore seeded = await SeededStore.OpenAsync(
            temp.Home.DatabasePath,
            [.. SoftwareDefinitions.ParcelTypes, ModuleDefinition.FromFlow(PreviousFlows.ReviewOnAssignmentBeforeDiff), .. others.Select(ModuleDefinition.FromFlow)]);
        await seeded.DisposeAsync();

        await RunAndStopAsync(temp.Home, _ => Task.CompletedTask);

        await using IDocumentStore store = StoreConfiguration.Open(temp.Home.DatabasePath);
        await using IQuerySession session = store.QuerySession(Tenants.Node);
        List<Definition> flows = [.. (await session.Query<Definition>().ToListAsync(CancellationToken.None)).Where(d => d.Kind == DefinitionKind.Flow && d.Module == SoftwareSteps.Module)];
        Assert.Equal(
            [
                (1, "fabaabb2eb82ff10", DefinitionStatus.Published),
                (2, ReviewOnAssignmentHash, DefinitionStatus.Published),
            ],
            flows.Where(d => d.Name == "review-on-assignment").OrderBy(d => d.VersionNumber).Select(d => (d.VersionNumber, d.ContentHash, d.Status)));
        Flow published = Flow.FromJson(flows.Single(d => d.Name == "review-on-assignment" && d.VersionNumber == 2).Content);
        Assert.Equal(["review"], published.Accepts);
        Assert.Equal([SoftwareSteps.PullRequestDiff, "reviewer-assigned"], published.Steps.Select(s => s.SystemStep ?? s.Agent));
        Assert.Equivalent(
            new[]
            {
                ("build", 1, BuildHash),
                ("merge", 1, MergeHash),
                ("rebase", 1, "fcea4a4c035a0144"),
                ("discovery", 1, DiscoveryHash),
                ("refine", 1, RefineHash),
                ("courier", 1, "f2c6797c8d7b1dcb"),
            },
            flows.Where(d => d.Name != "review-on-assignment").Select(d => (d.Name, d.VersionNumber, d.ContentHash)),
            strict: true);
    }

    [Fact]
    public async Task A_start_against_a_store_holding_the_discovery_flow_before_its_checkout_as_version_two_publishes_the_new_one_as_version_three_and_the_other_flows_keep_their_hashes()
    {
        using var temp = new TemporaryHome();
        Flow[] others = [SoftwareFlows.Build, SoftwareFlows.Merge, SoftwareFlows.Rebase, SoftwareFlows.ReviewOnAssignment];
        await using (IDocumentStore seeded = await SeededStore.OpenAsync(
            temp.Home.DatabasePath,
            [.. SoftwareDefinitions.ParcelTypes, ModuleDefinition.FromFlow(PreviousFlows.DiscoveryBeforeDerive), .. others.Select(ModuleDefinition.FromFlow)]))
        {
            // the discovery flow as the Mac node holds it: today's before the checkout, as version 2
            var definitions = new DefinitionService(seeded, TimeProvider.System, systemSteps: PreviousFlows.SystemSteps);
            await definitions.ImportAsync(SoftwareDefinitions.Artifact([ModuleDefinition.FromFlow(PreviousFlows.DiscoveryBeforeCheckout)]), CancellationToken.None);
        }

        await RunAndStopAsync(temp.Home, _ => Task.CompletedTask);

        await using IDocumentStore store = StoreConfiguration.Open(temp.Home.DatabasePath);
        await using IQuerySession session = store.QuerySession(Tenants.Node);
        List<Definition> flows = [.. (await session.Query<Definition>().ToListAsync(CancellationToken.None)).Where(d => d.Kind == DefinitionKind.Flow && d.Module == SoftwareSteps.Module)];
        Assert.Equal(
            [
                (1, PreviousFlows.DiscoveryBeforeDerive.Hash, DefinitionStatus.Published),
                (2, "95e0c2cb2e8aeb43", DefinitionStatus.Published),
                (3, DiscoveryHash, DefinitionStatus.Published),
            ],
            flows.Where(d => d.Name == "discovery").OrderBy(d => d.VersionNumber).Select(d => (d.VersionNumber, d.ContentHash, d.Status)));
        Assert.Equal(
            [SoftwareSteps.Checkout, "discovery", CoreSystemSteps.WaitForHuman, CoreSystemSteps.DeriveParcels],
            Flow.FromJson(flows.Single(d => d.Name == "discovery" && d.VersionNumber == 3).Content).Steps.Select(s => s.SystemStep ?? s.Agent));
        Assert.Equivalent(
            new[]
            {
                ("build", 1, BuildHash),
                ("merge", 1, MergeHash),
                ("rebase", 1, "fcea4a4c035a0144"),
                ("review-on-assignment", 1, ReviewOnAssignmentHash),
                ("refine", 1, RefineHash),
                ("courier", 1, "f2c6797c8d7b1dcb"),
            },
            flows.Where(d => d.Name != "discovery").Select(d => (d.Name, d.VersionNumber, d.ContentHash)),
            strict: true);
    }

    [Fact]
    public async Task A_start_against_a_store_holding_the_discovery_flow_before_its_route_back_as_its_latest_version_publishes_the_new_one_as_its_next_version()
    {
        using var temp = new TemporaryHome();
        Flow[] others = [SoftwareFlows.Build, SoftwareFlows.Merge, SoftwareFlows.Rebase, SoftwareFlows.ReviewOnAssignment];
        await using (IDocumentStore seeded = await SeededStore.OpenAsync(
            temp.Home.DatabasePath,
            [.. SoftwareDefinitions.ParcelTypes, ModuleDefinition.FromFlow(PreviousFlows.DiscoveryBeforeDerive), .. others.Select(ModuleDefinition.FromFlow)]))
        {
            // the discovery flow as a node that ran the build before the route back holds it: before the checkout as
            // version 2, and with the checkout but no route back as version 3
            var definitions = new DefinitionService(seeded, TimeProvider.System, systemSteps: PreviousFlows.SystemSteps);
            await definitions.ImportAsync(SoftwareDefinitions.Artifact([ModuleDefinition.FromFlow(PreviousFlows.DiscoveryBeforeCheckout)]), CancellationToken.None);
            await definitions.ImportAsync(SoftwareDefinitions.Artifact([ModuleDefinition.FromFlow(PreviousFlows.DiscoveryBeforeRouteBack)]), CancellationToken.None);
        }

        await RunAndStopAsync(temp.Home, _ => Task.CompletedTask);

        await using IDocumentStore store = StoreConfiguration.Open(temp.Home.DatabasePath);
        await using IQuerySession session = store.QuerySession(Tenants.Node);
        List<Definition> flows = [.. (await session.Query<Definition>().ToListAsync(CancellationToken.None)).Where(d => d.Kind == DefinitionKind.Flow && d.Module == SoftwareSteps.Module)];
        Assert.Equal(
            [
                (1, PreviousFlows.DiscoveryBeforeDerive.Hash, DefinitionStatus.Published),
                (2, "95e0c2cb2e8aeb43", DefinitionStatus.Published),
                (3, "f0e7d2556f20559e", DefinitionStatus.Published),
                (4, DiscoveryHash, DefinitionStatus.Published),
            ],
            flows.Where(d => d.Name == "discovery").OrderBy(d => d.VersionNumber).Select(d => (d.VersionNumber, d.ContentHash, d.Status)));
        FlowStep derive = Flow.FromJson(flows.Single(d => d.Name == "discovery" && d.VersionNumber == 4).Content).Step("derive-parcels")
            ?? throw new InvalidOperationException("The published discovery flow has no derive-parcels step.");
        Assert.Equal([("done", Flow.End), ("failed", "discover")], derive.Transitions.Select(t => (t.Value.GetString(), t.Target)));
    }

    [Fact]
    public async Task A_start_against_a_store_holding_the_discovery_flow_before_its_endings_closed_the_idea_as_its_latest_version_publishes_the_new_one_as_its_next_version()
    {
        using var temp = new TemporaryHome();
        Flow[] others = [SoftwareFlows.Build, SoftwareFlows.Merge, SoftwareFlows.Rebase, SoftwareFlows.ReviewOnAssignment];
        await using (IDocumentStore seeded = await SeededStore.OpenAsync(
            temp.Home.DatabasePath,
            [.. SoftwareDefinitions.ParcelTypes, ModuleDefinition.FromFlow(PreviousFlows.DiscoveryBeforeDerive), .. others.Select(ModuleDefinition.FromFlow)]))
        {
            // the discovery flow as a node that ran the build before its endings closed the idea holds it: before the
            // checkout as version 2, with the checkout but no route back as version 3, and with the route back as version 4
            var definitions = new DefinitionService(seeded, TimeProvider.System, systemSteps: PreviousFlows.SystemSteps);
            await definitions.ImportAsync(SoftwareDefinitions.Artifact([ModuleDefinition.FromFlow(PreviousFlows.DiscoveryBeforeCheckout)]), CancellationToken.None);
            await definitions.ImportAsync(SoftwareDefinitions.Artifact([ModuleDefinition.FromFlow(PreviousFlows.DiscoveryBeforeRouteBack)]), CancellationToken.None);
            await definitions.ImportAsync(SoftwareDefinitions.Artifact([ModuleDefinition.FromFlow(PreviousFlows.DiscoveryBeforeCloses)]), CancellationToken.None);
        }

        await RunAndStopAsync(temp.Home, _ => Task.CompletedTask);

        await using IDocumentStore store = StoreConfiguration.Open(temp.Home.DatabasePath);
        await using IQuerySession session = store.QuerySession(Tenants.Node);
        List<Definition> flows = [.. (await session.Query<Definition>().ToListAsync(CancellationToken.None)).Where(d => d.Kind == DefinitionKind.Flow && d.Module == SoftwareSteps.Module)];
        Assert.Equal(
            [
                (1, PreviousFlows.DiscoveryBeforeDerive.Hash, DefinitionStatus.Published),
                (2, "95e0c2cb2e8aeb43", DefinitionStatus.Published),
                (3, "f0e7d2556f20559e", DefinitionStatus.Published),
                (4, "bbd29ddf11661414", DefinitionStatus.Published),
                (5, DiscoveryHash, DefinitionStatus.Published),
            ],
            flows.Where(d => d.Name == "discovery").OrderBy(d => d.VersionNumber).Select(d => (d.VersionNumber, d.ContentHash, d.Status)));
        Flow published = Flow.FromJson(flows.Single(d => d.Name == "discovery" && d.VersionNumber == 5).Content);
        Assert.Equal(["concluded", "split"], published.ClosingResolutions.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_start_against_a_store_holding_the_discovery_flow_before_its_discover_step_read_the_record_as_its_latest_version_publishes_the_new_one_as_its_next_version()
    {
        using var temp = new TemporaryHome();
        Flow[] others = [SoftwareFlows.Build, SoftwareFlows.Merge, SoftwareFlows.Rebase, SoftwareFlows.ReviewOnAssignment];
        // the discovery flow as a node that ran the build before its discover step read the record holds it
        IDocumentStore seeded = await SeededStore.OpenAsync(
            temp.Home.DatabasePath,
            [.. SoftwareDefinitions.ParcelTypes, ModuleDefinition.FromFlow(PreviousFlows.DiscoveryBeforeRecord), .. others.Select(ModuleDefinition.FromFlow)]);
        await seeded.DisposeAsync();

        await RunAndStopAsync(temp.Home, _ => Task.CompletedTask);

        await using IDocumentStore store = StoreConfiguration.Open(temp.Home.DatabasePath);
        await using IQuerySession session = store.QuerySession(Tenants.Node);
        List<Definition> flows = [.. (await session.Query<Definition>().ToListAsync(CancellationToken.None)).Where(d => d.Kind == DefinitionKind.Flow && d.Module == SoftwareSteps.Module)];
        Assert.Equal(
            [
                (1, "99394fe8fe3dc80e", DefinitionStatus.Published),
                (2, DiscoveryHash, DefinitionStatus.Published),
            ],
            flows.Where(d => d.Name == "discovery").OrderBy(d => d.VersionNumber).Select(d => (d.VersionNumber, d.ContentHash, d.Status)));
        Flow published = Flow.FromJson(flows.Single(d => d.Name == "discovery" && d.VersionNumber == 2).Content);
        Assert.Equal(["decision", "lesson"], published.Step("discover")?.Sources.Select(source => source.Type).OfType<string>());
    }

    /// <summary>
    /// A store that holds the discovery agent as main shipped it before its confinement, unconfined with the
    /// web tool, publishes the shipped one as its next version on the import a start performs, the other
    /// four agents it held keep their hashes, and the refine agent, the window, the confined reviewer, and the challenger, which
    /// it did not hold, arrive as their first versions. A store that also holds it as first confined, before its persona
    /// described the checkout, as a node that ran that build does, publishes it as the version after that,
    /// and so does a store whose latest discovery version is the agent as it shipped before each task it
    /// proposes carried its fields.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Importing_the_module_into_a_store_holding_the_unconfined_discovery_agent_publishes_the_shipped_one_as_its_next_version_and_the_other_agents_keep_their_hashes(bool firstConfined, bool beforeFields)
    {
        using var temp = new TemporaryHome();
        AgentDefinition[] others = [SoftwareAgents.Build, SoftwareAgents.ReviewerAdversarial, SoftwareAgents.ReviewerConformance, SoftwareAgents.Fix];
        await using IDocumentStore store = await SeededStore.OpenAsync(
            temp.Home.DatabasePath,
            [ModuleDefinition.FromAgent(PreviousAgents.DiscoveryBeforeConfinement), .. others.Select(ModuleDefinition.FromAgent)]);
        var definitions = new DefinitionService(store, TimeProvider.System, systemSteps: PreviousFlows.SystemSteps);
        Assert.Equal("1a81a8ffac8dc7bc", PreviousAgents.DiscoveryBeforeConfinement.Hash);
        List<string> expected = ["1a81a8ffac8dc7bc"];
        if (firstConfined)
        {
            await definitions.ImportAsync(SoftwareDefinitions.Artifact([ModuleDefinition.FromAgent(PreviousAgents.DiscoveryBeforeCheckoutPersona)]), CancellationToken.None);
            expected.Add("a56fe2bf0f1df54c");
        }

        if (beforeFields)
        {
            await definitions.ImportAsync(SoftwareDefinitions.Artifact([ModuleDefinition.FromAgent(PreviousAgents.DiscoveryBeforeFields)]), CancellationToken.None);
            expected.Add("f2ce7bf6e567554b");
        }

        await definitions.ImportAsync(SoftwareDefinitions.Artifact(SoftwareDefinitions.All), CancellationToken.None);

        expected.Add(SoftwareAgents.Discovery.Hash);
        await using IQuerySession session = store.QuerySession(Tenants.Node);
        List<Definition> agents = [.. (await session.Query<Definition>().ToListAsync(CancellationToken.None)).Where(d => d.Kind == DefinitionKind.Agent)];
        List<Definition> discovery = [.. agents.Where(d => d.Name == "discovery").OrderBy(d => d.VersionNumber)];
        Assert.Equal(Enumerable.Range(1, expected.Count), discovery.Select(d => d.VersionNumber));
        Assert.Equal(expected, discovery.Select(d => d.ContentHash));
        Assert.All(discovery, d => Assert.Equal(DefinitionStatus.Published, d.Status));
        AgentDefinition latest = AgentDefinition.FromJson(discovery[^1].Content);
        Assert.True(latest.Confined);
        Assert.Equal(["read", "search"], latest.Tools);
        Assert.Equivalent(
            new[]
            {
                ("build", 1, "c90aa95f4f6553cc"),
                ("reviewer-adversarial", 1, "282d8d44b1c51255"),
                ("reviewer-conformance", 1, "71a385135f95cdac"),
                ("fix", 1, "0baad9fa364f3d0a"),
                // the refine agent, the window, the two confined reviewers, and the challenger, which the store did not hold, as their first versions
                ("refine", 1, Coanda.Tests.Daemon.Modules.ModuleImportTests.RefineHash),
                ("window", 1, "62ca336e1191acaa"),
                ("reviewer-assigned", 1, "fd3f81be2003cf3e"),
                ("reviewer-security", 1, SoftwareAgents.ReviewerSecurity.Hash),
                ("challenger", 1, Coanda.Tests.Daemon.Modules.ModuleImportTests.ChallengerHash),
            },
            agents.Where(d => d.Name != "discovery").Select(d => (d.Name, d.VersionNumber, d.ContentHash)),
            strict: true);
    }
}
