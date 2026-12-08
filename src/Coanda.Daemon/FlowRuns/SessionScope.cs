using Coanda.Core;
using Coanda.Core.Definitions;
using Coanda.Core.FlowRuns;
using Coanda.Core.Registry;

namespace Coanda.Daemon.FlowRuns;

/// <summary>
/// What narrows a session principal, one resolved from an agent step's session token, beyond the
/// registry's role check: it reads, moves parcels, sets fields, and drafts project definitions only in
/// the project its session is bound to, it moves and sets fields only on the parcel its own flow run runs
/// on, and it records on its own flow run alone (<see cref="FlowRunService"/> holds it to that); it moves,
/// sets fields, and records only while its launch runs. The test is the principal's session binding, never
/// its role: the daemon's own loop principals are Agent-role principals with no session, and act in
/// every project. Every principal without a session passes each check untouched.
/// </summary>
public static class SessionScope
{
    /// <summary>
    /// Refuses a session principal in the project <paramref name="tenant"/>, a name
    /// <c>Tenants.RequireProject</c> has already returned, unless its session is bound to it. The refusal
    /// begins with the session's flow-run rule (<see cref="BoundRule"/>), so a write that reads the flow
    /// run before it records is refused the same way whichever check reaches it first.
    /// </summary>
    public static void RequireBoundProject(Principal principal, string tenant)
    {
        if (principal.Session is { } bound && !IsBoundProject(bound, tenant))
        {
            throw new DomainException(
                $"{BoundRule(bound)}; project '{tenant}' is not project '{bound.Project}', and a session reads, moves parcels, sets fields, and drafts project definitions only in the project its session is bound to.");
        }
    }

    /// <summary>
    /// Refuses a session principal a draft of <paramref name="name"/> in any scope but project scope:
    /// owner scope reaches every project its owner holds, and a session drafts project definitions only,
    /// in the project its session is bound to.
    /// </summary>
    public static void RequireProjectScope(Principal principal, DefinitionScope scope, string name)
    {
        if (principal.Session is { } bound && scope != DefinitionScope.Project)
        {
            throw new DomainException(
                $"{BoundRule(bound)}; '{name.Trim()}' is drafted in {scope} scope, and a session drafts definitions only in project scope, in project '{bound.Project}'.");
        }
    }

    /// <summary>
    /// Refuses a session principal a move or a field set on the parcel <paramref name="parcelId"/> unless
    /// <paramref name="boundFlowRun"/>, the flow run its session is bound to as read from the parcel's project
    /// (null when the project holds none with that id), runs on that parcel and still expects the session's
    /// launch (<see cref="RequireBoundLaunch"/>). A chain runs on one parcel, so a later flow run of the chain
    /// is bound to the same parcel.
    /// </summary>
    public static void RequireOwnParcel(Principal principal, Guid parcelId, FlowRun? boundFlowRun)
    {
        if (principal.Session is not { } bound)
        {
            return;
        }

        if (boundFlowRun is null)
        {
            throw new DomainException(
                $"{BoundRule(bound)}; project '{bound.Project}' holds no flow run {Ids.Short(bound.FlowRunId)}, so the session moves and sets fields on no parcel.");
        }

        if (boundFlowRun.ParcelId != parcelId)
        {
            throw new DomainException(
                $"{BoundRule(bound)}; parcel {Ids.Short(parcelId)} is not parcel {Ids.Short(boundFlowRun.ParcelId)}, and a session moves and sets fields only on the parcel its flow run runs on.");
        }

        RequireBoundLaunch(principal, boundFlowRun);
    }

    /// <summary>
    /// A session principal writes only while <paramref name="flowRun"/>, the flow run its session is bound to
    /// as the write read it, still expects the launch it is bound to; so a call whose token resolved before its
    /// launch ended records nothing once it has. Every other principal passes.
    /// </summary>
    public static void RequireBoundLaunch(Principal principal, FlowRun flowRun)
    {
        if (principal.Session is { } bound && !flowRun.ExpectsLaunch(bound.LaunchId))
        {
            throw new DomainException($"{BoundRule(bound)}; that launch has ended, so it records nothing more.");
        }
    }

    /// <summary>
    /// Whether <paramref name="principal"/> may act in the project named <paramref name="project"/>: any
    /// principal without a session may, and a session principal may in the project its session is bound to.
    /// </summary>
    public static bool MayActIn(Principal principal, string project) =>
        principal.Session is not { } bound || IsBoundProject(bound, project);

    /// <summary>The rule every refusal of a session principal begins with: the flow run, project, and launch it is bound to.</summary>
    public static string BoundRule(SessionBinding bound) =>
        $"A session's principal records only on flow run {Ids.Short(bound.FlowRunId)} in project '{bound.Project}', the flow run it is bound to, while its launch {Ids.Short(bound.LaunchId)} runs";

    private static bool IsBoundProject(SessionBinding bound, string project) =>
        string.Equals(bound.Project, project, StringComparison.Ordinal);
}
