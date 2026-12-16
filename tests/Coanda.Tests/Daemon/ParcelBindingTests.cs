using Coanda.Cli;
using Coanda.Core;
using Coanda.Core.Definitions;
using Coanda.Core.Registry;
using Coanda.Core.Types;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Definitions;
using Coanda.Tests.Core;
using Fisher;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Daemon;

public sealed class ParcelBindingTests
{
    private const string Project = "alpha";
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task PublishTypeAsync(RunningDaemon daemon, ParcelType type)
    {
        DefinitionService definitions = daemon.Services.GetRequiredService<DefinitionService>();
        Definition draft = await definitions.DraftParcelTypeAsync(Principal.LocalOwner, DefinitionScope.Project, Project, type, null, None);
        await definitions.PublishAsync(Principal.LocalOwner, Project, draft.Id, None);
    }

    [Fact]
    public async Task On_a_fresh_node_home_the_daemon_resolves_the_shipped_task_and_idea_types_at_the_versions_carrying_their_bindings()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await Daemons.StartOnNewHomeAsync(temp.Home, new DaemonOptions(), new SoftwareHosting { ModulePath = SoftwareModules.Shipped }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        var resolver = new DefinitionResolver(daemon.Services.GetRequiredService<IDocumentStore>());

        ParcelType? task = await resolver.ResolveParcelTypeAsync(Project, "task", None);
        ParcelType? idea = await resolver.ResolveParcelTypeAsync(Project, "idea", None);

        Assert.NotNull(task);
        Assert.Equal(SoftwareTypes.Task.Hash, task.Hash);
        Assert.Equal([new FlowBinding("refine", "refine"), new FlowBinding("build", "build")], task.FlowBindings);
        Assert.NotNull(idea);
        Assert.Equal(SoftwareTypes.Idea.Hash, idea.Hash);
        Assert.Equal([new FlowBinding("discovery", "discovery")], idea.FlowBindings);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_gate_given_to_the_host_and_bound_by_a_project_type_refuses_the_move_through_the_move_endpoint_with_its_reason()
    {
        using var temp = new TemporaryHome();
        var gate = new StandInGate();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Gates = [gate] }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        using var client = new DaemonClient(temp.Home);
        ParcelType gated = SoftwareTypes.Task with
        {
            Name = "gated-task",
            FlowBindings = [],
            Fields = [],
            GateBindings = [new GateBinding("refine", "build", gate.Name)],
        };
        await PublishTypeAsync(daemon, gated);

        ParcelView unready = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "gated-task", "unready work", null), None);
        DomainException exception = await Assert.ThrowsAsync<DomainException>(() => client.PostAsync<ParcelView>("/parcels/move", new ParcelMoveRequest(Project, unready.Id, "build"), None));
        Assert.Equal($"The gate 'stand-in' refused the move from 'refine' to 'build': {StandInGate.Reason}", exception.Message);
        Assert.Equal("refine", (await client.GetAsync<ParcelView>($"/parcels/{unready.Id}?project={Project}", None)).Stage);

        ParcelView ready = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "gated-task", "ready work", null), None);
        Assert.Equal("build", (await client.PostAsync<ParcelView>("/parcels/move", new ParcelMoveRequest(Project, ready.Id, "build"), None)).Stage);

        ParcelType unknown = gated with { Name = "unknown-gate", GateBindings = [new GateBinding("refine", "build", "not-given")] };
        DomainException exception2 = await Assert.ThrowsAsync<DomainException>(() => PublishTypeAsync(daemon, unknown));
        Assert.Contains("binds the gate 'not-given', which is not a gate this daemon runs", exception2.Message, StringComparison.Ordinal);

        await daemon.StopAsync(None);
    }
}
