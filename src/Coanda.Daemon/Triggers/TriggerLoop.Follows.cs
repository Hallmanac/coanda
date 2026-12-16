using Coanda.Core;
using Coanda.Core.Definitions;
using Coanda.Core.FlowRuns;
using Coanda.Core.FlowRuns.Events;
using Coanda.Core.Parcels;
using Fisher;
using JasperFx.Events;
using JasperFx.Events.Documents;
using Microsoft.Extensions.Logging;

namespace Coanda.Daemon.Triggers;

public sealed partial class TriggerLoop
{
    // The ends whose waiting followers an earlier daemon left unwritten, read at start before the record is handled up
    // to the head it read, so an end left unwritten while it is handled is the next start's to decide again, not this one's.
    private IReadOnlySet<Guid> keptAtStart = new HashSet<Guid>();

    // The ends of keptAtStart whose decision at start waited, since this node's claim on the parcel was not yet held or
    // the parcel held entries back, each with its project and parcel: the loop decides them again once neither stands.
    private readonly HashSet<(string Project, Guid Parcel, Guid End)> keptWaiting = [];

    // The parcels whose kept ends were all decided once they waited, but whose follow queue failed to proceed after
    // them: the loop has it proceed again at its next look.
    private readonly HashSet<(string Project, Guid Parcel)> keptResuming = [];
    private DateTimeOffset nextKeptLook = DateTimeOffset.MinValue;

    /// <summary>
    /// Awaited after each follower of an end is started, set waiting, skipped, or refused, before the
    /// loop decides the next one. Null, as it is in a running daemon, awaits nothing; a test supplies it
    /// through <see cref="Api.DaemonOptions"/> to act between the choice for one follower and the next.
    /// </summary>
    internal Func<FollowChoice, CancellationToken, Task>? FollowDecided { get; set; }

    /// <summary>
    /// Awaited just before a follow from a parcel's follow queue starts on the free parcel. Null, as it is in a
    /// running daemon, awaits nothing; a test supplies it through <see cref="Api.DaemonOptions"/> to make that
    /// start fail, or to hold it open.
    /// </summary>
    internal Func<DeferredFollowStart, CancellationToken, Task>? DeferredFollowStarting { get; set; }

    /// <summary>
    /// Awaited just before a follower starts straight from a flow run's end on the free parcel. Null, as it is in
    /// a running daemon, awaits nothing; a test supplies it through <see cref="Api.DaemonOptions"/> to make that
    /// start fail, or to hold it open.
    /// </summary>
    internal Func<DirectFollowStart, CancellationToken, Task>? DirectFollowStarting { get; set; }

    /// <summary>
    /// Awaited just before the follows of a flow run's end that wait are written to its parcel's follow queue, given
    /// that parcel's id, whether at the end or when the next start decides them again after a failed write. Null, as
    /// it is in a running daemon, awaits nothing; a test supplies it through <see cref="Api.DaemonOptions"/> to make
    /// that write fail.
    /// </summary>
    internal Func<Guid, CancellationToken, Task>? FollowsDeferring { get; set; }

    /// <summary>
    /// Decides each of <paramref name="followers"/> of <paramref name="parent"/>'s end in their order, as
    /// <see cref="EndedAsync"/> describes, and gives the ones that wait, in that order, for the parcel's follow queue,
    /// with the failed start of each one that waits because deciding it failed. A follower that already started from
    /// the end is passed over.
    /// </summary>
    private async Task<(List<PendingFollow> Waiting, List<FailedFollowStart> Failed)> DecideFollowersAsync(
        string project, FlowRun parent, IEnumerable<PendingFollow> followers, CancellationToken cancellationToken)
    {
        List<PendingFollow> waiting = [];
        List<FailedFollowStart> failed = [];
        foreach (PendingFollow follower in followers)
        {
            bool waits = false;
            try
            {
                // A closing follower also waits behind every follow already waiting on the parcel,
                // whichever end that follow came from, even if the parcel is free, and so behind every
                // follower of another end left unwritten for the next start to decide again. Among the
                // followers, only a closing one's end closes the parcel, and a follow's start is refused on
                // a closed parcel, so a closing one started now would leave every waiting follow to be
                // refused. A follower that does not close is not held by follows of an earlier end.
                bool held = waiting.Count > 0
                    || (follower.Closes && await ClosingWaitsAsync(project, parent.ParcelId, parent.Id, cancellationToken));
                waits = held
                    ? !await FollowedAsync(project, parent, follower.Flow, cancellationToken)
                    : await FollowAsync(project, parent, follower.Flow, fromQueue: false, cancellationToken);
                if (waits)
                {
                    waiting.Add(follower);
                }
            }
            catch (DomainException refused) when (!cancellationToken.IsCancellationRequested)
            {
                LogFollowRefused(follower.Flow, parent.Id, refused);
            }
            catch (Exception failure) when (!cancellationToken.IsCancellationRequested)
            {
                // A failure is not a rule, so the follower keeps its place: it waits in the parcel's queue, every later
                // follower waits behind it, and the queue starts it again. A start that did go through before the
                // failure is passed over there, since the queue starts no follow already started.
                logger.LogError(
                    failure,
                    "Flow '{Flow}' follows the end of flow run {FlowRun}, but deciding it failed, so it keeps its place in the parcel's follow queue, every later follower waits behind it, and the queue starts it again.",
                    follower.Flow, Ids.Short(parent.Id));
                waits = true;
                waiting.Add(follower);
                failed.Add(new FailedFollowStart(parent.Id, follower.Flow, failure.Message, clock.GetUtcNow()));
            }

            if (FollowDecided is { } decided)
            {
                await decided(new FollowChoice(project, parent.Id, follower.Flow, waits), cancellationToken);
            }
        }

        return (waiting, failed);
    }

    /// <summary>
    /// Keeps <paramref name="waiting"/>, the followers of <paramref name="parent"/>'s end that the parcel's follow queue
    /// could not be written with, in <see cref="UnwrittenFollows"/>, for the daemon's next start to decide again. When
    /// keeping them fails too, says so and goes on: nothing then starts them. With them it keeps the closing follows
    /// already waiting on the parcel, in its follow queue or kept for another end, which the end's closing followers
    /// would have waited behind had the write gone through (<see cref="KeptEnd"/>).
    /// </summary>
    private async Task KeepUnwrittenAsync(
        string project, FlowRun parent, IReadOnlyList<PendingFollow> waiting, Exception failure, CancellationToken cancellationToken)
    {
        logger.LogError(
            failure,
            "Writing the waiting followers of the end of flow run {FlowRun} to the follow queue of parcel {Parcel} in project {Project} failed, so they are kept for the daemon's next start to decide again, and no follower that closes the parcel starts on it until then.",
            Ids.Short(parent.Id), Ids.Short(parent.ParcelId), project);
        try
        {
            await using IDocumentSession session = store.LightweightSession(project);
            UnwrittenFollows unwritten = await session.LoadAsync<UnwrittenFollows>(parent.ParcelId, cancellationToken)
                ?? new UnwrittenFollows { Id = parent.ParcelId };
            if (!unwritten.Ends.Any(end => end.ParentFlowRunId == parent.Id))
            {
                List<PendingFollow> queued = await QueuedOrNoneAsync(session, project, parent, cancellationToken);
                List<PendingFollow> closingAhead =
                [
                    .. queued.Concat(unwritten.Pending.Where(p => p.ParentFlowRunId != parent.Id))
                        .Where(p => p.Closes)
                        .Distinct(),
                ];
                unwritten.Ends.Add(new KeptEnd(parent.Id, closingAhead));
            }

            unwritten.Pending = [.. unwritten.Pending.Union(waiting)];
            session.Store(unwritten);
            await session.SaveChangesAsync(cancellationToken);
        }
        catch (Exception keeping) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(
                keeping,
                "The waiting followers of the end of flow run {FlowRun} were not written to the follow queue of parcel {Parcel} in project {Project}, and keeping them for the next start failed too, so nothing starts them.",
                Ids.Short(parent.Id), Ids.Short(parent.ParcelId), project);
        }
    }

    /// <summary>
    /// The follows waiting in the parcel's follow queue as <see cref="KeepUnwrittenAsync"/> finds it. A failure to read it
    /// is logged and reads as an empty queue, so the followers are still kept, and the end's closing ones go ahead of
    /// every closing follow in the queue when they are decided again.
    /// </summary>
    private async Task<List<PendingFollow>> QueuedOrNoneAsync(IQuerySession session, string project, FlowRun parent, CancellationToken cancellationToken)
    {
        try
        {
            DeferredFollows? queued = await session.LoadAsync<DeferredFollows>(parent.ParcelId, cancellationToken);
            return queued?.Pending ?? [];
        }
        catch (Exception failure) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                failure,
                "Reading the follow queue of parcel {Parcel} in project {Project} failed while keeping the followers of the end of flow run {FlowRun}, so its closing followers go ahead of every closing follow in the queue when they are decided again.",
                Ids.Short(parent.ParcelId), project, Ids.Short(parent.Id));
            return [];
        }
    }

    /// <summary>
    /// Starts <paramref name="flowName"/> as a follower of <paramref name="parent"/>, unless that
    /// flow run already has a follower of the flow. True when the parcel holds a live flow run, so the
    /// follow has to wait for its release. <paramref name="fromQueue"/> says the follow comes from the
    /// parcel's follow queue rather than straight from the end, which decides only the test hook awaited before the start.
    /// </summary>
    private async Task<bool> FollowAsync(string project, FlowRun parent, string flowName, bool fromQueue, CancellationToken cancellationToken)
    {
        if (await FollowedAsync(project, parent, flowName, cancellationToken))
        {
            return false;
        }

        if (await HasLiveFlowRunAsync(project, parent.ParcelId, cancellationToken))
        {
            return true;
        }

        Task starting = fromQueue
            ? DeferredFollowStarting?.Invoke(new DeferredFollowStart(project, parent.ParcelId, parent.Id, flowName), cancellationToken) ?? Task.CompletedTask
            : DirectFollowStarting?.Invoke(new DirectFollowStart(project, parent.ParcelId, parent.Id, flowName), cancellationToken) ?? Task.CompletedTask;
        await starting;

        FlowRun flowRun;
        try
        {
            flowRun = await flowRuns.FollowAsync(PrincipalFor(parent.Id), project, parent.Id, flowName, cancellationToken);
        }
        catch (DomainException) when (!cancellationToken.IsCancellationRequested)
        {
            // A flow run started on the parcel between the check and the start: wait for its release too.
            if (!await HasLiveFlowRunAsync(project, parent.ParcelId, cancellationToken))
            {
                throw;
            }

            return true;
        }

        logger.LogInformation(
            "The end of flow run {Parent} started flow run {FlowRun} of '{Flow}' at depth {Depth} on parcel {Parcel} in project {Project}.",
            Ids.Short(parent.Id), Ids.Short(flowRun.Id), flowName, flowRun.Depth, Ids.Short(parent.ParcelId), project);
        _ = advancer.RequestAdvance(project, flowRun.Id);
        return false;
    }

    /// <summary>
    /// Whether a follower of <paramref name="parentFlowRunId"/>'s end that closes the parcel waits behind follows
    /// already waiting on it: any in the parcel's follow queue, or any of another end left unwritten for the next start
    /// to decide again (<see cref="UnwrittenFollows"/>).
    /// </summary>
    private async Task<bool> ClosingWaitsAsync(string project, Guid parcelId, Guid parentFlowRunId, CancellationToken cancellationToken)
    {
        await using IQuerySession session = store.QuerySession(project);
        DeferredFollows? deferred = await session.LoadAsync<DeferredFollows>(parcelId, cancellationToken);
        return deferred?.Pending.Count > 0
            || await HasUnwrittenAsync(session, parcelId, parentFlowRunId, cancellationToken);
    }

    /// <summary>Whether the parcel keeps any follower left unwritten (<see cref="UnwrittenFollows"/>) of an end other than <paramref name="exceptEndOf"/>'s.</summary>
    private static async Task<bool> HasUnwrittenAsync(IQuerySession session, Guid parcelId, Guid? exceptEndOf, CancellationToken cancellationToken)
    {
        UnwrittenFollows? unwritten = await session.LoadAsync<UnwrittenFollows>(parcelId, cancellationToken);
        return unwritten?.Pending.Any(p => p.ParentFlowRunId != exceptEndOf) == true;
    }

    /// <summary>Whether <paramref name="parent"/> already has a follower of <paramref name="flowName"/> on its parcel.</summary>
    private async Task<bool> FollowedAsync(string project, FlowRun parent, string flowName, CancellationToken cancellationToken)
    {
        IReadOnlyList<FlowRun> existing = await flowRuns.ListAsync(LoopPrincipal, project, parent.ParcelId, cancellationToken);
        return existing.Any(f => f.ParentFlowRunId == parent.Id && DefinitionResolution.SameName(f.FlowName, flowName));
    }

    /// <summary>
    /// Adds follows to the ones waiting on the parcel, after those already waiting and without
    /// repeating one, then moves every follow that closes the parcel behind every follow that does
    /// not, keeping each group's order: a closing follow that started first would leave the others
    /// to be refused on a closed parcel. With <paramref name="closingAhead"/>, the follows are the followers of an end
    /// left unwritten, decided again, and they go ahead of every closing follow already waiting except those of
    /// <paramref name="closingAhead"/>, the ones that were waiting when the end's followers were kept
    /// (<see cref="KeptEnd"/>): a closing follow queued since waited behind them only because their write failed.
    /// Each of <paramref name="failed"/>, the failed starts of some of the follows, is kept as its follow's latest
    /// (<see cref="DeferredFollows.Failures"/>).
    /// </summary>
    private async Task DeferFollowsAsync(
        string project,
        Guid parcelId,
        IReadOnlyList<PendingFollow> follows,
        IReadOnlyList<FailedFollowStart> failed,
        IReadOnlyCollection<PendingFollow>? closingAhead,
        CancellationToken cancellationToken)
    {
        if (FollowsDeferring is { } deferring)
        {
            await deferring(parcelId, cancellationToken);
        }

        await using IDocumentSession session = store.LightweightSession(project);
        DeferredFollows deferred = await session.LoadAsync<DeferredFollows>(parcelId, cancellationToken)
            ?? new DeferredFollows { Id = parcelId };
        List<PendingFollow> ahead = closingAhead is null
            ? deferred.Pending
            : [.. deferred.Pending.Where(follow => !follow.Closes || closingAhead.Contains(follow))];
        deferred.Pending = [.. ahead.Union(follows).Union(deferred.Pending).OrderBy(follow => follow.Closes)];
        deferred.Keep(failed);
        session.Store(deferred);
        await session.SaveChangesAsync(cancellationToken);
        logger.LogInformation(
            "{Count} follow(s) of parcel {Parcel} wait for the parcel's live flow run to be released before they start, one at a time.",
            follows.Count, Ids.Short(parcelId));
    }

    /// <summary>
    /// A release of the parcel's live flow run: the parcel's follow queue proceeds. Any node's release frees the
    /// parcel: a follow waits here only once this node's claims let it start, so whichever node recorded the
    /// release, the follow is this node's own.
    /// </summary>
    private async Task StartDeferredFollowsAsync(string project, Guid parcelId, long sequence, CancellationToken cancellationToken)
    {
        DeferredFollows? deferred;
        await using (IQuerySession session = store.QuerySession(project))
        {
            deferred = await session.LoadAsync<DeferredFollows>(parcelId, cancellationToken);
        }

        if (deferred is null || !await TriggersAsync(project, parcelId, own: true, sequence, "a release of its live flow run", cancellationToken))
        {
            return;
        }

        await ProceedAsync(project, parcelId, deferred, cancellationToken);
    }

    /// <summary>
    /// At start, once the loop has handled the record up to the head it read: every follow queue whose parcel is
    /// free proceeds as it does after a release, so a queue a release never came to start again, as one whose
    /// head kept its place after a failed start on a free parcel, does not wait forever. A queue whose parcel
    /// has a live flow run waits for that flow run's release. One whose parcel holds back entries, or whose claims
    /// do not let this node start a flow run, starts nothing and is not held back, since there is no entry to
    /// hold: a later release, or the next start, finds it again.
    /// </summary>
    private async Task ResumeFollowQueuesAsync(CancellationToken cancellationToken)
    {
        foreach (string project in await ProjectsAsync(cancellationToken))
        {
            IReadOnlyList<DeferredFollows> queues;
            await using (IQuerySession session = store.QuerySession(project))
            {
                queues = await session.Query<DeferredFollows>().ToListAsync(cancellationToken);
            }

            foreach (DeferredFollows queue in queues.Where(q => q.Pending.Count > 0))
            {
                try
                {
                    await ResumeFollowQueueAsync(project, queue, "at start", cancellationToken);
                }
                catch (Exception failure) when (!cancellationToken.IsCancellationRequested)
                {
                    logger.LogError(
                        failure, "The trigger loop could not resume the follow queue of parcel {Parcel} in project {Project} at start.",
                        Ids.Short(queue.Id), project);
                }
            }
        }
    }

    private async Task ResumeFollowQueueAsync(string project, DeferredFollows queue, string when, CancellationToken cancellationToken)
    {
        if (await HasLiveFlowRunAsync(project, queue.Id, cancellationToken))
        {
            return;
        }

        if (await HasHeldBackAsync(project, queue.Id, cancellationToken))
        {
            logger.LogInformation(
                "Parcel {Parcel} in project {Project} holds back entries, so its follow queue starts nothing {When}.",
                Ids.Short(queue.Id), project, when);
            return;
        }

        if (await StandingAsync(project, queue.Id, cancellationToken) is { } standing && !ClaimDecider.Triggers(standing, ownEvent: true))
        {
            logger.LogInformation(
                "Parcel {Parcel} in project {Project} is not this node's to start a flow run on, so its follow queue starts nothing {When}.",
                Ids.Short(queue.Id), project, when);
            return;
        }

        logger.LogInformation(
            "Parcel {Parcel} in project {Project} has no live flow run, so its follow queue proceeds {When}.",
            Ids.Short(queue.Id), project, when);
        await ProceedAsync(project, queue.Id, queue, cancellationToken);
    }

    /// <summary>
    /// Starts the follows waiting on the parcel, oldest first, until one has to wait for a release
    /// again, which the first one started makes the next do. A follow leaves the list once it has
    /// started, was already started, or was refused, which is logged and passed over, since a rule would
    /// refuse it again. A follow whose start fails for any other reason is logged and keeps its place at the
    /// head, with every follow behind it held there in its order, so no closing follow closes the parcel past
    /// it; the next release of the parcel's live flow run, or the daemon's next start, starts it again, and its failure
    /// is kept as its latest (<see cref="DeferredFollows.Failures"/>) until it starts or leaves the queue. A follow
    /// that closes the parcel also keeps its place, with every follow behind it, while the parcel keeps followers
    /// of an end left unwritten (<see cref="UnwrittenFollows"/>), until the next start has decided them. A stop
    /// leaves the list as it was.
    /// </summary>
    private async Task ProceedAsync(string project, Guid parcelId, DeferredFollows deferred, CancellationToken cancellationToken)
    {
        List<PendingFollow> remaining = [.. deferred.Pending];
        List<FailedFollowStart> failed = [];
        while (remaining.Count > 0)
        {
            PendingFollow next = remaining[0];
            if (next.Closes && await KeepsUnwrittenAsync(project, parcelId, cancellationToken))
            {
                logger.LogInformation(
                    "Flow '{Flow}' follows the end of flow run {FlowRun} and may close parcel {Parcel}, but the parcel keeps followers of an end that were not written to its follow queue, so it waits until the daemon's next start has decided them.",
                    next.Flow, Ids.Short(next.ParentFlowRunId), Ids.Short(parcelId));
                break;
            }

            try
            {
                FlowRun parent = await flowRuns.ShowAsync(LoopPrincipal, project, next.ParentFlowRunId, cancellationToken)
                    ?? throw new DomainException($"No flow run {Ids.Short(next.ParentFlowRunId)} in project '{project}'.");
                if (await FollowAsync(project, parent, next.Flow, fromQueue: true, cancellationToken))
                {
                    break;
                }
            }
            catch (DomainException refused) when (!cancellationToken.IsCancellationRequested)
            {
                LogFollowRefused(next.Flow, next.ParentFlowRunId, refused);
            }
            catch (Exception failure) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogError(
                    failure,
                    "Flow '{Flow}' follows the end of flow run {FlowRun}, but its start failed, so it keeps its place at the head of the parcel's follow queue, the follows behind it wait, and the next release or daemon start starts it again.",
                    next.Flow, Ids.Short(next.ParentFlowRunId));
                failed.Add(new FailedFollowStart(next.ParentFlowRunId, next.Flow, failure.Message, clock.GetUtcNow()));
                break;
            }

            remaining.RemoveAt(0);
        }

        await using IDocumentSession write = store.LightweightSession(project);
        if (remaining.Count == 0)
        {
            write.Delete<DeferredFollows>(parcelId);
        }
        else
        {
            deferred.Pending = remaining;
            deferred.Keep(failed);
            write.Store(deferred);
        }

        await write.SaveChangesAsync(cancellationToken);
    }

    private async Task<bool> KeepsUnwrittenAsync(string project, Guid parcelId, CancellationToken cancellationToken)
    {
        await using IQuerySession session = store.QuerySession(project);
        return await HasUnwrittenAsync(session, parcelId, null, cancellationToken);
    }

    /// <summary>Every ended flow run whose waiting followers are kept unwritten (<see cref="UnwrittenFollows"/>), in every project.</summary>
    private async Task<IReadOnlySet<Guid>> UnwrittenEndsAsync(CancellationToken cancellationToken)
    {
        HashSet<Guid> ends = [];
        foreach (string project in await ProjectsAsync(cancellationToken))
        {
            await using IQuerySession session = store.QuerySession(project);
            foreach (UnwrittenFollows unwritten in await session.Query<UnwrittenFollows>().ToListAsync(cancellationToken))
            {
                ends.UnionWith(unwritten.Pending.Select(p => p.ParentFlowRunId));
            }
        }

        return ends;
    }

    /// <summary>
    /// At start, once the loop has handled the record up to the head it read, and before the follow queues resume:
    /// the followers of each end of <see cref="keptAtStart"/> kept unwritten (<see cref="UnwrittenFollows"/>) are
    /// decided again, each end's in the order it decided them, as its first handling decided them
    /// (<see cref="DecideFollowersAsync"/>), so one that started since is passed over, and the ones that wait are
    /// written to the parcel's follow queue, ahead of every follow there that closes the parcel, other than those that
    /// were waiting when the end's followers were kept (<see cref="KeptEnd"/>). No trigger on the end fires again: they fired when the
    /// end was first handled. An end failing is logged and stays kept for the next start.
    /// </summary>
    private async Task DecideUnwrittenAsync(CancellationToken cancellationToken)
    {
        IReadOnlySet<Guid> ends = keptAtStart;
        if (ends.Count == 0)
        {
            return;
        }

        foreach (string project in await ProjectsAsync(cancellationToken))
        {
            IReadOnlyList<UnwrittenFollows> kept;
            await using (IQuerySession session = store.QuerySession(project))
            {
                kept = await session.Query<UnwrittenFollows>().ToListAsync(cancellationToken);
            }

            foreach (UnwrittenFollows parcel in kept)
            {
                foreach (Guid parentId in parcel.Pending.Select(p => p.ParentFlowRunId).Distinct().Where(ends.Contains))
                {
                    try
                    {
                        await DecideUnwrittenEndAsync(project, parcel.Id, parentId, cancellationToken);
                    }
                    catch (Exception failure) when (!cancellationToken.IsCancellationRequested)
                    {
                        logger.LogError(
                            failure,
                            "Deciding again the followers of the end of flow run {FlowRun} left unwritten on parcel {Parcel} in project {Project} failed, so they stay kept for the next start.",
                            Ids.Short(parentId), Ids.Short(parcel.Id), project);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Decides again, once a look a <see cref="HeldBackInterval"/> at most, the followers of each end whose decision at
    /// start waited (<see cref="keptWaiting"/>), after the loop has handled again the entries it held back. A parcel
    /// whose ends were all decided then has its follow queue proceed as it does at start
    /// (<see cref="ResumeFollowQueueAsync"/>), since no release may come to start the follows just written to it, nor
    /// the closing follows that waited behind the ends. An end whose decision fails, or a parcel whose queue fails to
    /// proceed after its ends, is logged and tried again at the next look.
    /// </summary>
    private async Task DecideKeptWaitingAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = clock.GetUtcNow();
        if ((keptWaiting.Count == 0 && keptResuming.Count == 0) || now < nextKeptLook)
        {
            return;
        }

        nextKeptLook = now + HeldBackInterval;
        List<(string Project, Guid Parcel)> parcels = [.. keptWaiting.Select(kept => (kept.Project, kept.Parcel)).Union(keptResuming)];
        foreach ((string project, Guid parcelId) in parcels)
        {
            List<Guid> ends = [.. keptWaiting.Where(kept => kept.Project == project && kept.Parcel == parcelId).Select(kept => kept.End)];
            foreach (Guid parentId in ends)
            {
                try
                {
                    await DecideUnwrittenEndAsync(project, parcelId, parentId, cancellationToken);
                }
                catch (Exception failure) when (!cancellationToken.IsCancellationRequested)
                {
                    keptWaiting.Add((project, parcelId, parentId));
                    logger.LogError(
                        failure,
                        "Deciding again the followers of the end of flow run {FlowRun} left unwritten on parcel {Parcel} in project {Project} failed, so they stay kept and the next look tries again.",
                        Ids.Short(parentId), Ids.Short(parcelId), project);
                }
            }

            if (keptWaiting.Any(kept => kept.Project == project && kept.Parcel == parcelId))
            {
                continue;
            }

            keptResuming.Add((project, parcelId));
            try
            {
                DeferredFollows? queue;
                await using (IQuerySession session = store.QuerySession(project))
                {
                    queue = await session.LoadAsync<DeferredFollows>(parcelId, cancellationToken);
                }

                if (queue is not null)
                {
                    await ResumeFollowQueueAsync(project, queue, "once the followers left unwritten on it are decided", cancellationToken);
                }

                keptResuming.Remove((project, parcelId));
            }
            catch (Exception failure) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogError(
                    failure,
                    "The follow queue of parcel {Parcel} in project {Project} could not proceed once the followers left unwritten on it were settled; the next look tries again.",
                    Ids.Short(parcelId), project);
            }
        }
    }

    /// <summary>
    /// Decides again the followers of <paramref name="parentId"/>'s end kept unwritten on the parcel, and keeps, in
    /// their place, only what that decision could not settle (<see cref="UndecidedAsync"/>).
    /// </summary>
    private async Task DecideUnwrittenEndAsync(string project, Guid parcelId, Guid parentId, CancellationToken cancellationToken)
    {
        keptWaiting.Remove((project, parcelId, parentId));
        List<PendingFollow> follows;
        List<PendingFollow> closingAhead;
        await using (IQuerySession session = store.QuerySession(project))
        {
            UnwrittenFollows? unwritten = await session.LoadAsync<UnwrittenFollows>(parcelId, cancellationToken);
            follows = [.. unwritten?.Pending.Where(p => p.ParentFlowRunId == parentId) ?? []];
            closingAhead = unwritten?.Ends.FirstOrDefault(end => end.ParentFlowRunId == parentId)?.ClosingAhead ?? [];
        }

        if (follows.Count == 0)
        {
            return;
        }

        IReadOnlyList<PendingFollow> undecided = await UndecidedAsync(project, parcelId, parentId, follows, closingAhead, cancellationToken);

        await using IDocumentSession write = store.LightweightSession(project);
        UnwrittenFollows? current = await write.LoadAsync<UnwrittenFollows>(parcelId, cancellationToken);
        if (current is null)
        {
            return;
        }

        current.Pending = [.. current.Pending.Where(p => p.ParentFlowRunId != parentId || undecided.Contains(p))];
        current.Ends = [.. current.Ends.Where(end => current.Pending.Any(p => p.ParentFlowRunId == end.ParentFlowRunId))];
        if (current.Pending.Count == 0)
        {
            write.Delete<UnwrittenFollows>(parcelId);
        }
        else
        {
            write.Store(current);
        }

        await write.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Decides <paramref name="follows"/>, the followers of <paramref name="parentId"/>'s end kept unwritten on the
    /// parcel, and gives the ones still to be decided at the next start. The parcel's claims are weighed as they stand
    /// now, for the end as this node recorded or imported it, as its first handling weighed them, except that nothing is
    /// held back, since holding the end back would handle it whole again, its triggers included: while this node's own
    /// claim is not yet held, or the parcel holds entries back, the followers stay kept, and the loop decides them again
    /// once neither stands (<see cref="DecideKeptWaitingAsync"/>). On a parcel the claims no
    /// longer let this node start a flow run on, or with no such flow run or parcel, nothing starts and nothing is kept.
    /// Otherwise each follower is decided (<see cref="DecideFollowersAsync"/>), and the ones that wait are written to
    /// the parcel's follow queue, behind the closing follows of <paramref name="closingAhead"/> and ahead of every
    /// other; when that write fails again, they stay kept.
    /// </summary>
    private async Task<IReadOnlyList<PendingFollow>> UndecidedAsync(
        string project,
        Guid parcelId,
        Guid parentId,
        IReadOnlyList<PendingFollow> follows,
        IReadOnlyCollection<PendingFollow> closingAhead,
        CancellationToken cancellationToken)
    {
        FlowRun? parent = await flowRuns.ShowAsync(LoopPrincipal, project, parentId, cancellationToken);
        bool? own = await EndRecordedHereAsync(project, parentId, cancellationToken);
        if (parent is null || own is not bool ownEnd)
        {
            logger.LogWarning(
                "Project {Project} has no ended flow run {FlowRun}, so the followers of its end left unwritten on parcel {Parcel} start nothing.",
                project, Ids.Short(parentId), Ids.Short(parcelId));
            return [];
        }

        if (await HasHeldBackAsync(project, parcelId, cancellationToken))
        {
            logger.LogInformation(
                "Parcel {Parcel} in project {Project} holds back entries, so the followers of the end of flow run {FlowRun} left unwritten stay kept until it holds none back.",
                Ids.Short(parcelId), project, Ids.Short(parentId));
            keptWaiting.Add((project, parcelId, parentId));
            return follows;
        }

        switch (await StandingAsync(project, parcelId, cancellationToken))
        {
            case null:
                logger.LogWarning(
                    "Project {Project} has no parcel {Parcel}, so the followers of the end of flow run {FlowRun} left unwritten start nothing.",
                    project, Ids.Short(parcelId), Ids.Short(parentId));
                return [];
            case ClaimStanding.NotYetHeld:
                logger.LogInformation(
                    "This node's claim on parcel {Parcel} in project {Project} is not yet held, so the followers of the end of flow run {FlowRun} left unwritten stay kept until it is held or lost.",
                    Ids.Short(parcelId), project, Ids.Short(parentId));
                keptWaiting.Add((project, parcelId, parentId));
                return follows;
            case { } standing when !ClaimDecider.Triggers(standing, ownEnd):
                logger.LogInformation(
                    "Parcel {Parcel} in project {Project} is not this node's to start a flow run on, so the followers of the end of flow run {FlowRun} left unwritten start nothing.",
                    Ids.Short(parcelId), project, Ids.Short(parentId));
                return [];
        }

        (List<PendingFollow> waiting, List<FailedFollowStart> failed) = await DecideFollowersAsync(project, parent, follows, cancellationToken);
        if (waiting.Count == 0)
        {
            return [];
        }

        try
        {
            await DeferFollowsAsync(project, parcelId, waiting, failed, closingAhead, cancellationToken);
            return [];
        }
        catch (Exception failure) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(
                failure,
                "Writing the waiting followers of the end of flow run {FlowRun} to the follow queue of parcel {Parcel} in project {Project} failed again, so they stay kept for the next start to decide again.",
                Ids.Short(parentId), Ids.Short(parcelId), project);
            return waiting;
        }
    }

    /// <summary>Whether this node recorded the end of <paramref name="flowRunId"/>, as the loop reads its entry; null when it has not ended.</summary>
    private async Task<bool?> EndRecordedHereAsync(string project, Guid flowRunId, CancellationToken cancellationToken)
    {
        await using IQuerySession session = store.QuerySession(project);
        IReadOnlyList<IEvent> events = await session.Events.FetchStreamAsync(flowRunId, token: cancellationToken);
        if (events.LastOrDefault(e => e.Data is FlowRunEnded) is not { } end)
        {
            return null;
        }

        (_, bool own, _) = (await TaggedAsync(session, [end], cancellationToken)).Single();
        return own;
    }

    private void LogFollowRefused(string flowName, Guid parentId, DomainException refused) =>
        logger.LogWarning(
            "Flow '{Flow}' follows the end of flow run {FlowRun}, but its start was refused: {Rule}",
            flowName, Ids.Short(parentId), refused.Message);
}
