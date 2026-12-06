using System.Text.Json;
using System.Text.Json.Nodes;
using Coanda.Core;
using Coanda.Core.FlowRuns;
using Coanda.Core.FlowRuns.Events;
using Coanda.Core.Flows;
using Coanda.Core.Parcels;
using Coanda.Core.Registry;
using Coanda.Daemon.FlowRuns;
using Coanda.Daemon.Parcels;
using Coanda.Daemon.SystemSteps;
using Fisher;
using JasperFx.Events;
using static Coanda.Tests.Daemon.Triggers.TriggerFiring;

namespace Coanda.Tests.Daemon.Triggers;

/// <summary>
/// A flow run seeded to wait at a wait-for-derived-parcels step: its derive step's result, recorded as the runner records
/// one, lists children created with a derived-from relation to the flow run's parcel and the flow run, and its wait step
/// is dispatched and records the paused answer the step gives, as the runner does.
/// </summary>
public static class DerivedWaiting
{
    /// <summary>A flow that derives, waits on what it derived, and then waits for a person at its approve step.</summary>
    public static readonly Flow Fan = new()
    {
        Name = "fan",
        Accepts = ["task"],
        Outcome = "gathered",
        Budget = 1m,
        SpawnCap = 1,
        Steps =
        [
            new FlowStep
            {
                Name = "derive",
                SystemStep = CoreSystemSteps.DeriveParcels,
                Arguments = new Dictionary<string, JsonElement> { [DeriveParcelsSystemStep.FromArgument] = FlowValue.Of("derive") },
                Transitions = [new FlowTransition { Field = "verdict", Value = FlowValue.Of("done"), VisitCap = 1, Target = "wait" }],
            },
            new FlowStep
            {
                Name = "wait",
                SystemStep = CoreSystemSteps.WaitForDerivedParcels,
                Transitions = [new FlowTransition { Field = "verdict", Value = FlowValue.Of("done"), VisitCap = 1, Target = "approve" }],
            },
            new FlowStep
            {
                Name = "approve",
                SystemStep = CoreSystemSteps.WaitForHuman,
                Arguments = new Dictionary<string, JsonElement> { ["lever"] = FlowValue.Of("Resume to approve.") },
                Transitions = [new FlowTransition { Field = "verdict", Value = FlowValue.Of("done"), VisitCap = 1, Target = Flow.End }],
            },
        ],
    };

    /// <summary>A flow run seeded at its wait step's own pause: the flow run, its children in the order derived, and the pause's dispatch.</summary>
    public sealed record Waiting(Guid FlowRun, IReadOnlyList<Guid> Children, Guid Dispatch);

    /// <summary>
    /// Starts <see cref="Fan"/> on <paramref name="parcelId"/>, derives <paramref name="children"/> open tasks, dispatches
    /// the wait step, runs <paramref name="beforePause"/>, and records the step's own wait pause.
    /// </summary>
    public static async Task<Waiting> WaitingAsync(Seeded seeded, Guid parcelId, int children, Func<IReadOnlyList<Guid>, Task>? beforePause = null)
    {
        Guid flowRunId = (await seeded.FlowRuns.StartAsync(Principal.LocalOwner, Project, parcelId, Fan.Name, None)).Id;
        IReadOnlyList<Guid> derived = await DeriveAsync(seeded, flowRunId, parcelId, children);
        Guid dispatch = await DispatchWaitAsync(seeded, flowRunId);
        if (beforePause is not null)
        {
            await beforePause(derived);
        }

        await PauseWaitAsync(seeded, flowRunId, dispatch);
        return new Waiting(flowRunId, derived, dispatch);
    }

    /// <summary>Creates <paramref name="count"/> tasks derived from the parcel and the flow run, and records the derive step's result listing them.</summary>
    public static async Task<IReadOnlyList<Guid>> DeriveAsync(Seeded seeded, Guid flowRunId, Guid parcelId, int count)
    {
        Principal runner = FlowRunAdvancer.PrincipalFor(flowRunId);
        FlowRun dispatched = await seeded.FlowRuns.DispatchedAsync(runner, Project, flowRunId, "derive", None);
        Guid dispatchId = dispatched.Current?.DispatchId ?? throw new InvalidOperationException("The dispatch recorded no id.");
        List<Guid> ids = [];
        for (int i = 1; i <= count; i++)
        {
            Parcel child = await seeded.Parcels.AddAsync(
                Principal.LocalOwner, Project, "task", $"Child {i}", null, null, new DerivedFrom(parcelId, flowRunId), None);
            ids.Add(child.Id);
        }

        JsonArray listed = [.. ids.Select(id => (JsonNode?)id.ToString())];
        await seeded.FlowRuns.RecordOutcomeAsync(
            runner, Project, flowRunId, dispatchId,
            SystemStepAnswer.DoneWith(CoreSystemSteps.DeriveParcels, (DeriveParcelsSystemStep.FromArgument, "derive"), (DeriveParcelsSystemStep.ParcelIdsMember, listed)),
            None);
        return ids;
    }

    /// <summary>Enters the wait step and records its dispatch; gives the dispatch id.</summary>
    public static async Task<Guid> DispatchWaitAsync(Seeded seeded, Guid flowRunId)
    {
        Principal runner = FlowRunAdvancer.PrincipalFor(flowRunId);
        await seeded.FlowRuns.StartStepAsync(runner, Project, flowRunId, "wait", None);
        FlowRun dispatched = await seeded.FlowRuns.DispatchedAsync(runner, Project, flowRunId, "wait", None);
        return dispatched.Current?.DispatchId ?? throw new InvalidOperationException("The dispatch recorded no id.");
    }

    /// <summary>Records the wait step's own pause as the outcome of <paramref name="dispatchId"/>.</summary>
    public static Task PauseWaitAsync(Seeded seeded, Guid flowRunId, Guid dispatchId) =>
        seeded.FlowRuns.RecordOutcomeAsync(
            FlowRunAdvancer.PrincipalFor(flowRunId), Project, flowRunId, dispatchId,
            new SystemStepAnswer.Paused("Step 'wait' waits for the parcels this flow run derived to close.", WaitForDerivedParcelsSystemStep.Lever("wait")),
            None);

    /// <summary>Closes the parcel completed, and when <paramref name="imported"/>, gives its close the record the import keeps for a peer's line.</summary>
    public static async Task CloseAsync(IDocumentStore store, Guid parcelId, bool imported, string resolution = "completed")
    {
        long before = await VersionAsync(store, parcelId);
        await new ParcelService(store, TimeProvider.System).CloseAsync(Principal.LocalOwner, Project, parcelId, resolution, "Done.", None);
        if (imported)
        {
            await ImportAsync(store, parcelId, before);
        }
    }

    /// <summary>The resumes recorded on the flow run.</summary>
    public static async Task<List<FlowRunResumed>> ResumesAsync(IDocumentStore store, Guid flowRunId)
    {
        await using IQuerySession session = store.QuerySession(Project);
        IReadOnlyList<IEvent> stream = await session.Events.FetchStreamAsync(flowRunId, token: None);
        return [.. stream.Select(e => e.Data).OfType<FlowRunResumed>()];
    }
}
