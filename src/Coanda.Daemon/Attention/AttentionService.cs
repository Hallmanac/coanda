using Coanda.Core;
using Coanda.Core.FlowRuns;
using Coanda.Core.FlowRuns.Events;
using Coanda.Core.Parcels;
using Coanda.Core.Parcels.Events;
using Coanda.Core.Registry;
using Coanda.Daemon.FlowRuns;
using Coanda.Daemon.Modules;
using Coanda.Daemon.Projects;
using Coanda.Daemon.Store;
using Coanda.Daemon.Transport;
using Coanda.Daemon.Triggers;
using Fisher;
using JasperFx.Events;
using JasperFx.Events.Documents;

namespace Coanda.Daemon.Attention;

/// <summary>
/// The attention query: everything that needs a person on this node, in every project the node holds or in
/// one. That is every paused flow run this node started, and every parcel this node holds whose bound flow
/// a blocker's close will never start (<see cref="HeldParcel"/>). Only a flow run this node started is
/// listed, since a node writes only to the flow runs it started
/// (<see cref="ImportedEvents.StartedElsewhereAsync"/>) and a pause another node recorded offers a lever this
/// node refuses. The time a paused flow run gives is that of its latest <see cref="FlowRunPaused"/>, read
/// from its stream, so it does not move with a later write to the paused flow run and needs no property a
/// document stored before this query existed would lack. A held parcel is listed only while its hold still
/// stands: the parcel is open, has not moved since the entry that was held, and has had no flow run
/// attached since.
/// <para>
/// Apart from those, it lists the follows held in a parcel's follow queue after a failed start
/// (<see cref="HeldFollowsAsync"/>): a follow whose latest start failed for a reason other than a refusal, while it
/// still waits in the queue. A follow that waits only behind a live flow run or behind another follow, and whose start
/// has never failed, is not held, and a refused follower has left the queue. Held follows are never among the entries
/// <see cref="ListAsync"/> gives, so the deliver-to-window step, which reads only those, never sends one.
/// </para>
/// </summary>
/// <remarks>
/// A Module principal is answered only for the projects its module is switched on for, and a session
/// principal only for the project its session is bound to; naming any other project is refused with the
/// rule <see cref="ModuleScope"/> or <see cref="SessionScope"/> quotes. Every other principal, the daemon's
/// own Agent-role principals among them, is answered for every project.
/// </remarks>
public sealed class AttentionService(IDocumentStore store)
{
    /// <summary>
    /// The paused flow runs this node started and the parcels it holds, oldest pause or hold first: in
    /// <paramref name="project"/> when it is given, which must be a project registered on the node, and in
    /// every project the principal may read otherwise.
    /// </summary>
    public async Task<IReadOnlyList<AttentionEntry>> ListAsync(Principal principal, string? project, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> projects = await ProjectsAsync(principal, project, cancellationToken);

        List<AttentionEntry> entries = [];
        foreach (string tenant in projects)
        {
            entries.AddRange(await PausedInAsync(tenant, cancellationToken));
            entries.AddRange(await HeldInAsync(tenant, cancellationToken));
        }

        return [.. entries
            .OrderBy(p => p.PausedAt)
            .ThenBy(p => p.Project, StringComparer.Ordinal)
            .ThenBy(p => p.FlowRunId)
            .ThenBy(p => p.ParcelId)];
    }

    /// <summary>
    /// The follows held in a parcel's follow queue after a failed start, oldest failure first, under the same
    /// project rules as <see cref="ListAsync"/>: in <paramref name="project"/> when it is given, and in every project
    /// the principal may read otherwise. Each gives the message and time of its latest failed start.
    /// </summary>
    public async Task<IReadOnlyList<HeldFollow>> HeldFollowsAsync(Principal principal, string? project, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> projects = await ProjectsAsync(principal, project, cancellationToken);

        List<HeldFollow> held = [];
        foreach (string tenant in projects)
        {
            await using IQuerySession session = store.QuerySession(tenant);
            IReadOnlyList<DeferredFollows> queues = await session.Query<DeferredFollows>().ToListAsync(cancellationToken);
            foreach (DeferredFollows queue in queues)
            {
                List<FailedFollowStart> failures = [.. queue.Failures.Where(failure => queue.Pending.Any(failure.Of))];
                if (failures.Count == 0)
                {
                    continue;
                }

                Parcel? parcel = await session.LoadAsync<Parcel>(queue.Id, cancellationToken);
                held.AddRange(failures.Select(failure => new HeldFollow(
                    tenant,
                    queue.Id,
                    parcel?.Title ?? string.Empty,
                    failure.Flow,
                    failure.ParentFlowRunId,
                    failure.Message,
                    failure.FailedAt,
                    HeldFollow.RetrySentence)));
            }
        }

        return [.. held
            .OrderBy(f => f.FailedAt)
            .ThenBy(f => f.Project, StringComparer.Ordinal)
            .ThenBy(f => f.ParcelId)
            .ThenBy(f => f.FollowedFlowRunId)
            .ThenBy(f => f.Flow, StringComparer.Ordinal)];
    }

    /// <summary>
    /// The projects a list answers <paramref name="principal"/> for: the one <paramref name="project"/> names, under
    /// <see cref="RequireReadableAsync"/>, or every project the principal may read when it names none.
    /// </summary>
    private async Task<IReadOnlyList<string>> ProjectsAsync(Principal principal, string? project, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("attention.list", principal);
        return project is null
            ? [.. (await ProjectService.VisibleAsync(store, principal, cancellationToken)).Select(p => p.Name)]
            : [await RequireReadableAsync(principal, project, cancellationToken)];
    }

    /// <summary>
    /// The project <paramref name="project"/> names, refused for a session principal bound to another, when
    /// the node has no record of it, and for a Module principal whose module is not switched on for it.
    /// </summary>
    private async Task<string> RequireReadableAsync(Principal principal, string project, CancellationToken cancellationToken)
    {
        string tenant = Tenants.RequireProject(project);
        SessionScope.RequireBoundProject(principal, tenant);
        if (await ProjectService.FindAsync(store, tenant, cancellationToken) is null)
        {
            throw new DomainException(ProjectService.Unregistered(tenant));
        }

        await ModuleScope.RequireSwitchedOnAsync(store, principal, tenant, cancellationToken);
        return tenant;
    }

    private async Task<IReadOnlyList<AttentionEntry>> PausedInAsync(string tenant, CancellationToken cancellationToken)
    {
        await using IQuerySession session = store.QuerySession(tenant);
        IReadOnlyList<FlowRun> flowRuns = await session.Query<FlowRun>()
            .Where(f => f.Status == FlowRunStatus.Paused)
            .ToListAsync(cancellationToken);

        List<AttentionEntry> paused = [];
        foreach (FlowRun flowRun in flowRuns)
        {
            IReadOnlyList<IEvent> events = await session.Events.FetchStreamAsync(flowRun.Id, token: cancellationToken);
            if (events.Count == 0
                || await ImportedEvents.OtherOriginAsync(store, session, events[0].Id, cancellationToken) is not null)
            {
                continue;
            }

            // A paused flow run's stream holds the pause that left it paused; the latest one is that pause.
            FlowRunPaused? latest = events.Select(e => e.Data).OfType<FlowRunPaused>().LastOrDefault();
            Parcel? parcel = await session.LoadAsync<Parcel>(flowRun.ParcelId, cancellationToken);
            paused.Add(new AttentionEntry(
                tenant,
                flowRun.Id,
                flowRun.ParcelId,
                parcel?.Title ?? string.Empty,
                flowRun.FlowName,
                flowRun.CurrentStep,
                flowRun.PauseReason ?? string.Empty,
                flowRun.Lever ?? string.Empty,
                latest?.PausedAt ?? flowRun.UpdatedAt));
        }

        return paused;
    }

    /// <summary>The holds recorded in <paramref name="tenant"/> that still stand (<see cref="HeldParcel"/>).</summary>
    private async Task<IReadOnlyList<AttentionEntry>> HeldInAsync(string tenant, CancellationToken cancellationToken)
    {
        await using IQuerySession session = store.QuerySession(tenant);
        IReadOnlyList<HeldParcel> holds = await session.Query<HeldParcel>().ToListAsync(cancellationToken);

        List<AttentionEntry> held = [];
        foreach (HeldParcel hold in holds)
        {
            Parcel? parcel = await session.LoadAsync<Parcel>(hold.Id, cancellationToken);
            if (parcel is null or { IsClosed: true })
            {
                continue;
            }

            IReadOnlyList<IEvent> since = await session.Events.FetchStreamAsync(hold.Id, token: cancellationToken);
            if (since.Any(e => e.Version > hold.Version && e.Data is ParcelMoved or ParcelFlowRunAttached))
            {
                continue;
            }

            held.Add(new AttentionEntry(
                tenant,
                null,
                hold.Id,
                parcel.Title,
                hold.Flow,
                string.Empty,
                hold.Reason,
                hold.Lever(tenant),
                hold.HeldAt));
        }

        return held;
    }
}
