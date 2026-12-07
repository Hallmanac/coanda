using System.Text.Json;
using Coanda.Core.FlowRuns;
using Coanda.Core.FlowRuns.Events;
using Coanda.Core.Flows;
using Coanda.Core.Parcels;
using Coanda.Core.Registry;
using Coanda.Daemon.SystemSteps;
using JasperFx.Events;

namespace Coanda.Daemon.FlowRuns;

/// <summary>
/// What a wait-for-derived-parcels step waits on, and when its own wait pause is the one the trigger loop resumes. The
/// parcels it waits on are the flow run's children: every parcel id listed under <c>parcelIds</c> in a result a
/// derive-parcels step recorded on the flow run, each once, in the order derived. A parcel derived from the flow run's
/// parcel any other way, as a trigger on attention derives one, is not a child, though it records a derived-from relation
/// naming the flow run.
/// </summary>
public static class DerivedParcelsWait
{
    /// <summary>
    /// The resumer a resume of the step's wait pause on dispatch <paramref name="dispatchId"/> acts as: the Agent role,
    /// named for that pause's dispatch, so each wait visit on a flow run has a resumer of its own.
    /// </summary>
    public static Principal ResumerFor(Guid dispatchId) => new($"{CoreSystemSteps.WaitForDerivedParcels}:{dispatchId}", Role.Agent);

    /// <summary>
    /// The flow run's children, from every result a derive-parcels step recorded on it, in the order they were derived and
    /// each once. A result that lists no parcel ids contributes none, and an entry that is no parcel id is passed over.
    /// </summary>
    public static IReadOnlyList<Guid> Children(FlowRun flowRun)
    {
        ArgumentNullException.ThrowIfNull(flowRun);
        return Children(flowRun.Steps);
    }

    /// <summary>
    /// The children a flow run's <paramref name="visits"/> record (<see cref="FlowRun.Steps"/>), by the rule
    /// <see cref="Children(FlowRun)"/> states: every parcel id a derive-parcels result lists, in the order the visits were
    /// entered and then by position in the result, each once at its first listing.
    /// </summary>
    public static IReadOnlyList<Guid> Children(IReadOnlyList<FlowRunStepEntry> visits)
    {
        ArgumentNullException.ThrowIfNull(visits);
        List<Guid> children = [];
        foreach (FlowRunStepEntry entry in visits)
        {
            if (entry is not { Kind: StepKind.SystemStep, Performer: CoreSystemSteps.DeriveParcels, Result: JsonElement result }
                || result.ValueKind != JsonValueKind.Object
                || !result.TryGetProperty(DeriveParcelsSystemStep.ParcelIdsMember, out JsonElement listed)
                || listed.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (JsonElement id in listed.EnumerateArray())
            {
                if (id.ValueKind == JsonValueKind.String && Guid.TryParse(id.GetString(), out Guid child) && !children.Contains(child))
                {
                    children.Add(child);
                }
            }
        }

        return children;
    }

    /// <summary>
    /// Whether <paramref name="paused"/> is a wait-for-derived-parcels step's own wait pause: <paramref name="atPause"/>, the
    /// flow run as its stream stood at the pause, is on a visit to such a step, and the pause is the outcome of that visit's
    /// dispatch. The step answers paused for nothing but its wait, so a dispatch failure, which records no dispatch, and a
    /// person's pause are not it.
    /// </summary>
    public static bool IsWaitPause(Flow flow, FlowRun atPause, FlowRunPaused paused) =>
        atPause.Current is { Kind: StepKind.SystemStep, DispatchId: Guid dispatchId } current
        && paused.DispatchId == dispatchId
        && flow.Step(current.Step) is { SystemStep: CoreSystemSteps.WaitForDerivedParcels };

    /// <summary>
    /// The dispatch whose wait pause holds the flow run now, or null when none does. One does when every one of these holds
    /// of the flow run, as its stream stands: it is paused; its current visit is to a wait-for-derived-parcels step and has
    /// recorded nothing; the latest pause in its stream is that visit's own, the outcome of its latest dispatch, and not a
    /// person's pause or a cap's; and no resume in its stream names that dispatch's resumer (<see cref="ResumerFor"/>)
    /// already. Whether its children are closed is the caller's to weigh.
    /// </summary>
    public static Guid? WaitingDispatch(Flow flow, FlowRun flowRun, IReadOnlyList<IEvent> stream)
    {
        if (flowRun.Status != FlowRunStatus.Paused
            || flowRun.Current is not { Kind: StepKind.SystemStep, IsRecorded: false, DispatchId: Guid dispatchId, DispatchOutcomeAt: not null } current
            || flow.Step(current.Step) is not { SystemStep: CoreSystemSteps.WaitForDerivedParcels })
        {
            return null;
        }

        string resumer = ResumerFor(dispatchId).Id;
        IEvent? pause = stream.LastOrDefault(e => e.Data is FlowRunPaused);
        return pause is { Data: FlowRunPaused { DispatchId: Guid paused } }
            && paused == dispatchId
            && !stream.Any(e => e.Data is FlowRunResumed resumed && string.Equals(resumed.ResumedBy, resumer, StringComparison.Ordinal))
                ? dispatchId
                : null;
    }

    /// <summary>Whether every child is closed in this node's record, given each as the record holds it, null for one it does not hold.</summary>
    public static bool AllClosed(IEnumerable<Parcel?> children) => children.All(child => child is { IsClosed: true });
}
