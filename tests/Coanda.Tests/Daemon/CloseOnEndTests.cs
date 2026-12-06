using System.Text.Json;
using Coanda.Core;
using Coanda.Core.Flows;
using Coanda.Core.Definitions;
using Coanda.Core.FlowRuns;
using Coanda.Core.Parcels;
using Coanda.Core.Parcels.Events;
using Coanda.Core.Registry;
using Coanda.Daemon.Definitions;
using Coanda.Daemon.FlowRuns;
using Coanda.Daemon.Parcels;
using Fisher;
using JasperFx.Events;

namespace Coanda.Tests.Daemon;

/// <summary>
/// A flow that declares a closing resolution, or a transition to end that names one, closes its parcel
/// at a flow run's end, in the same save as the end and the release, or records none of the three.
/// </summary>
public sealed class CloseOnEndTests : IAsyncLifetime
{
    private const string Project = "alpha";
    private static readonly CancellationToken None = CancellationToken.None;

    private readonly TemporaryHome temp = new();
    private IDocumentStore store = null!;
    private ParcelService parcels = null!;
    private FlowRunService flowRuns = null!;
    private DefinitionService definitions = null!;

    public async Task InitializeAsync()
    {
        store = await SeededStore.OpenAsync(temp.Home.DatabasePath, SoftwareDefinitions.All);
        await RegisteredProjects.AddAsync(store, Project, None);
        parcels = new ParcelService(store, TimeProvider.System);
        flowRuns = new FlowRunService(store, TimeProvider.System);
        definitions = new DefinitionService(store, TimeProvider.System, systemSteps: ShippedSystemSteps.Names);
    }

    public async Task DisposeAsync()
    {
        await store.DisposeAsync();
        temp.Dispose();
    }

    [Fact]
    public async Task The_end_of_a_flow_run_whose_flow_closes_its_parcel_records_the_end_the_release_and_the_close_together()
    {
        (Parcel parcel, FlowRun flowRun) = await StartedAsync(Closing("completed"));

        await flowRuns.EndAsync(FlowRunAdvancer.PrincipalFor(flowRun.Id), Project, flowRun.Id, "closed-it", null, None);

        Parcel closed = await ShowAsync(parcel.Id);
        Assert.Equal("completed", closed.Resolution);
        Assert.Equal(SoftwareTypes.Closed, closed.Stage);
        Assert.Null(closed.LiveFlowRunId);
        IReadOnlyList<IEvent> events = await EventsAsync(parcel.Id);
        ParcelClosed recorded = Assert.IsType<ParcelClosed>(events[^1].Data);
        Assert.Equal(flowRun.Id, Assert.IsType<ParcelFlowRunReleased>(events[^2].Data).FlowRunId);
        // the flow run's own principal closes the parcel
        Assert.Equal($"flow-run:{flowRun.Id}", recorded.ClosedBy);
        Assert.Equal($"Flow run {Ids.Short(flowRun.Id)} of flow 'closer' reached its end, and the flow closes its parcel as 'completed'.", recorded.Reason);
        Assert.Equal(FlowRunStatus.Ended, (await flowRuns.ShowAsync(Principal.LocalOwner, Project, flowRun.Id, None))?.Status);
    }

    [Fact]
    public async Task A_close_the_parcels_type_refuses_records_neither_the_end_nor_the_release_nor_the_close()
    {
        (Parcel parcel, FlowRun flowRun) = await StartedAsync(Closing("split"));
        int before = (await EventsAsync(parcel.Id)).Count;

        DomainException exception = await Assert.ThrowsAsync<DomainException>(() => flowRuns.EndAsync(FlowRunAdvancer.PrincipalFor(flowRun.Id), Project, flowRun.Id, "closed-it", null, None));
        Assert.Equal($"Flow run {Ids.Short(flowRun.Id)} of flow 'closer' reached its end, but its parcel could not be closed as 'split', so neither the end nor the close was recorded: Parcel type 'task' closes with one of completed, abandoned, superseded, duplicate, not 'split'.", exception.Message);

        Assert.Equal(before, (await EventsAsync(parcel.Id)).Count);
        Parcel open = await ShowAsync(parcel.Id);
        Assert.Null(open.Resolution);
        Assert.Equal(flowRun.Id, open.LiveFlowRunId);
        Assert.Equal(FlowRunStatus.Running, (await flowRuns.ShowAsync(Principal.LocalOwner, Project, flowRun.Id, None))?.Status);
    }

    [Fact]
    public async Task The_end_of_a_flow_run_whose_flow_declares_no_resolution_leaves_its_parcel_open()
    {
        (Parcel parcel, FlowRun flowRun) = await StartedAsync(Closing("completed") with { Name = "leaver", Closes = null });

        await flowRuns.EndAsync(FlowRunAdvancer.PrincipalFor(flowRun.Id), Project, flowRun.Id, "closed-it", null, None);

        Parcel open = await ShowAsync(parcel.Id);
        Assert.Null(open.Resolution);
        Assert.Null(open.LiveFlowRunId);
    }

    [Theory]
    [InlineData("split", "split-it", "split")]
    [InlineData("stop", "stopped", "concluded")]
    public async Task A_flow_run_that_ends_through_a_transition_naming_a_resolution_closes_its_parcel_with_it(
        string verdict, string outcome, string resolution)
    {
        Flow flow = EndingTwoWays();
        (Parcel parcel, FlowRun flowRun) = await StartedAsync(flow, "idea");

        await EndThroughAsync(flow, flowRun, verdict);

        Parcel closed = await ShowAsync(parcel.Id);
        Assert.Equal(resolution, closed.Resolution);
        Assert.Null(closed.LiveFlowRunId);
        IReadOnlyList<IEvent> events = await EventsAsync(parcel.Id);
        ParcelClosed recorded = Assert.IsType<ParcelClosed>(events[^1].Data);
        Assert.Equal(flowRun.Id, Assert.IsType<ParcelFlowRunReleased>(events[^2].Data).FlowRunId);
        Assert.Equal($"flow-run:{flowRun.Id}", recorded.ClosedBy);
        Assert.Equal(
            $"Flow run {Ids.Short(flowRun.Id)} of flow 'splitter' reached its end through a transition that closes its parcel as '{resolution}'.",
            recorded.Reason);
        FlowRun? ended = await flowRuns.ShowAsync(Principal.LocalOwner, Project, flowRun.Id, None);
        Assert.Equal((FlowRunStatus.Ended, outcome), (ended?.Status, ended?.Outcome));
    }

    [Fact]
    public async Task A_transitions_resolution_takes_precedence_over_the_flows()
    {
        Flow flow = EndingTwoWays() with { Closes = "archived" };
        (Parcel parcel, FlowRun flowRun) = await StartedAsync(flow, "idea");

        await EndThroughAsync(flow, flowRun, "split");

        Assert.Equal("split", (await ShowAsync(parcel.Id)).Resolution);
    }

    [Fact]
    public async Task A_transition_naming_no_resolution_closes_its_parcel_as_its_flow_says()
    {
        Flow flow = EndingTwoWays() with { Closes = "archived" };
        (Parcel parcel, FlowRun flowRun) = await StartedAsync(flow, "idea");

        await EndThroughAsync(flow, flowRun, "carry");

        Parcel closed = await ShowAsync(parcel.Id);
        Assert.Equal("archived", closed.Resolution);
        ParcelClosed recorded = Assert.IsType<ParcelClosed>((await EventsAsync(parcel.Id))[^1].Data);
        Assert.Equal($"Flow run {Ids.Short(flowRun.Id)} of flow 'splitter' reached its end, and the flow closes its parcel as 'archived'.", recorded.Reason);
    }

    [Fact]
    public async Task A_transition_naming_no_resolution_of_a_flow_declaring_none_leaves_its_parcel_open()
    {
        Flow flow = EndingTwoWays();
        (Parcel parcel, FlowRun flowRun) = await StartedAsync(flow, "idea");

        await EndThroughAsync(flow, flowRun, "carry");

        Parcel open = await ShowAsync(parcel.Id);
        Assert.Null(open.Resolution);
        Assert.Null(open.LiveFlowRunId);
        Assert.IsType<ParcelFlowRunReleased>((await EventsAsync(parcel.Id))[^1].Data);
    }

    [Fact]
    public async Task A_transitions_resolution_the_parcels_type_refuses_records_neither_the_end_nor_the_release_nor_the_close()
    {
        Flow flow = EndingTwoWays();
        (Parcel parcel, FlowRun flowRun) = await StartedAsync(flow, "task");
        int before = (await EventsAsync(parcel.Id)).Count;

        DomainException exception = await Assert.ThrowsAsync<DomainException>(() => EndThroughAsync(flow, flowRun, "split"));
        Assert.Equal($"Flow run {Ids.Short(flowRun.Id)} of flow 'splitter' reached its end, but its parcel could not be closed as 'split', so neither the end nor the close was recorded: Parcel type 'task' closes with one of completed, abandoned, superseded, duplicate, not 'split'.", exception.Message);

        Assert.Equal(before, (await EventsAsync(parcel.Id)).Count);
        Parcel open = await ShowAsync(parcel.Id);
        Assert.Null(open.Resolution);
        Assert.Equal(flowRun.Id, open.LiveFlowRunId);
        Assert.Equal(FlowRunStatus.Running, (await flowRuns.ShowAsync(Principal.LocalOwner, Project, flowRun.Id, None))?.Status);
    }

    [Fact]
    public async Task An_end_naming_a_resolution_its_flow_neither_declares_nor_names_records_neither_the_end_nor_the_release_nor_the_close()
    {
        Flow flow = EndingTwoWays() with { Closes = "archived" };
        (Parcel parcel, FlowRun flowRun) = await StartedAsync(flow, "idea");
        int before = (await EventsAsync(parcel.Id)).Count;

        DomainException exception = await Assert.ThrowsAsync<DomainException>(
            () => flowRuns.EndAsync(FlowRunAdvancer.PrincipalFor(flowRun.Id), Project, flowRun.Id, "stopped", "abandoned", None));
        Assert.Equal("Flow 'splitter' closes its parcel at its end only with its declared closing resolution or one a transition to end names, not 'abandoned'.", exception.Message);

        Assert.Equal(before, (await EventsAsync(parcel.Id)).Count);
        Parcel open = await ShowAsync(parcel.Id);
        Assert.Null(open.Resolution);
        Assert.Equal(flowRun.Id, open.LiveFlowRunId);
        Assert.Equal(FlowRunStatus.Running, (await flowRuns.ShowAsync(Principal.LocalOwner, Project, flowRun.Id, None))?.Status);
    }

    [Fact]
    public async Task A_persons_close_of_a_parcel_a_flow_run_holds_is_still_refused_and_the_close_entry_keeps_its_roles()
    {
        (Parcel parcel, FlowRun flowRun) = await StartedAsync(Closing("completed"));

        DomainException exception = await Assert.ThrowsAsync<DomainException>(() => parcels.CloseAsync(Principal.LocalOwner, Project, parcel.Id, "completed", "By hand.", None));
        Assert.Contains($"held by flow run {Ids.Short(flowRun.Id)}", exception.Message, StringComparison.Ordinal);
        Assert.Equivalent(new[] { Role.Owner, Role.Member }, CommandRegistry.Entries.Single(e => e.Name == "parcel.close").AllowedRoles, strict: true);
        DomainException exception2 = await Assert.ThrowsAsync<DomainException>(() => parcels.CloseAsync(FlowRunAdvancer.PrincipalFor(flowRun.Id), Project, parcel.Id, "completed", "As the flow run.", None));
        Assert.Equal("'parcel.close' is not open to the Agent role.", exception2.Message);
    }

    private static Flow Closing(string resolution) => new()
    {
        Name = "closer",
        Accepts = ["task"],
        Outcome = "closed-it",
        Budget = 1m,
        SpawnCap = 1,
        Closes = resolution,
        Steps =
        [
            new FlowStep
            {
                Name = "wait",
                SystemStep = CoreSystemSteps.Timer,
                Transitions = [new FlowTransition { Field = "verdict", Value = FlowValue.Of("done"), VisitCap = 1, Target = Flow.End }],
            },
        ],
    };

    /// <summary>
    /// A flow that ends three ways from its one step: a split closing its parcel as <c>split</c>, a
    /// stop closing it as <c>concluded</c>, and a carry naming no resolution.
    /// </summary>
    private static Flow EndingTwoWays() => new()
    {
        Name = "splitter",
        Accepts = ["idea", "task"],
        Outcome = "carried",
        Budget = 1m,
        SpawnCap = 1,
        Steps =
        [
            new FlowStep
            {
                Name = "wait",
                SystemStep = CoreSystemSteps.Timer,
                Transitions =
                [
                    new FlowTransition { Field = "verdict", Value = FlowValue.Of("split"), VisitCap = 1, Target = Flow.End, Outcome = "split-it", Closes = "split" },
                    new FlowTransition { Field = "verdict", Value = FlowValue.Of("stop"), VisitCap = 1, Target = Flow.End, Outcome = "stopped", Closes = "concluded" },
                    new FlowTransition { Field = "verdict", Value = FlowValue.Of("carry"), VisitCap = 1, Target = Flow.End },
                ],
            },
        ],
    };

    /// <summary>Ends a flow run as the advancer does: through the move the interpreter decides for the verdict.</summary>
    private async Task EndThroughAsync(Flow flow, FlowRun flowRun, string verdict)
    {
        using JsonDocument answer = JsonDocument.Parse($$"""{"verdict":"{{verdict}}"}""");
        FlowRunMove.End end = Assert.IsType<FlowRunMove.End>(Interpreter.Decide(flow, flowRun.Position, answer));
        await flowRuns.EndAsync(FlowRunAdvancer.PrincipalFor(flowRun.Id), Project, flowRun.Id, end.Outcome, end.Closes, None);
    }

    private async Task<(Parcel Parcel, FlowRun FlowRun)> StartedAsync(Flow flow, string type = "task")
    {
        Definition draft = await definitions.DraftAsync(
            Principal.LocalOwner, DefinitionKind.Flow, DefinitionScope.Project, Project, flow.Name,
            Flow.CanonicalJson(flow), flow.Hash, null, None);
        await definitions.PublishAsync(Principal.LocalOwner, Project, draft.Id, None);
        Parcel parcel = await parcels.AddAsync(Principal.LocalOwner, Project, type, "Close me at the end", null, None);
        FlowRun flowRun = await flowRuns.StartAsync(Principal.LocalOwner, Project, parcel.Id, flow.Name, None);
        return (parcel, flowRun);
    }

    private async Task<Parcel> ShowAsync(Guid parcelId) =>
        await parcels.ShowAsync(Principal.LocalOwner, Project, parcelId, None)
            ?? throw new InvalidOperationException($"No parcel {parcelId}.");

    private async Task<IReadOnlyList<IEvent>> EventsAsync(Guid parcelId)
    {
        await using IQuerySession session = store.QuerySession(Project);
        return await session.Events.FetchStreamAsync(parcelId, token: None);
    }
}
