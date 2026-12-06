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
        CommandRegistry.Require("attention.list", principal);
        IReadOnlyList<string> projects = project is null
            ? [.. (await ProjectService.VisibleAsync(store, principal, cancellationToken)).Select(p => p.Name)]
            : [await RequireReadableAsync(principal, project, cancellationToken)];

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
