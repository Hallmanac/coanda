namespace Coanda.Daemon.Triggers;

/// <summary>
/// The follows the trigger loop could not start yet because their parcel already had a live flow run,
/// most often another follower of the same end. One document per parcel in the parcel's project, so
/// it survives a restart; each release of the parcel's live flow run starts the oldest pending follow,
/// and a follow still waiting keeps its place until a later release. The daemon's start does the same for
/// a parcel with no live flow run, so a queue no release is left to start does not wait forever. A follow
/// whose start is refused leaves the queue, since a rule would refuse it again; one whose start fails for any
/// other reason keeps its place, with every follow behind it held there, until a later release or start
/// starts it, and the latest failure of its start is kept beside it (<see cref="Failures"/>), which the attention
/// query lists as a follow held after a failed start.
/// </summary>
public sealed class DeferredFollows
{
    /// <summary>The parcel's id: every follow waiting on a parcel waits in its one document.</summary>
    public Guid Id { get; set; }

    /// <summary>The follows waiting for the parcel, oldest first.</summary>
    public List<PendingFollow> Pending { get; set; } = [];

    /// <summary>
    /// The latest failed start of each follow in <see cref="Pending"/> whose start has failed, at most one per follow,
    /// kept apart from the follow so a follow is the same entry of the queue whether or not its start has failed. A
    /// queue written before failures were kept reads as holding none.
    /// </summary>
    public List<FailedFollowStart> Failures { get; set; } = [];

    /// <summary>
    /// Keeps each of <paramref name="failures"/> as the latest failed start of its follow, in place of any earlier
    /// one, and keeps only the failures of follows still in <see cref="Pending"/>.
    /// </summary>
    public void Keep(IEnumerable<FailedFollowStart> failures)
    {
        List<FailedFollowStart> latest = [.. failures];
        Failures =
        [
            .. Failures
                .Where(kept => !latest.Any(f => f.SameFollowAs(kept)))
                .Concat(latest)
                .Where(f => Pending.Any(f.Of)),
        ];
    }
}

/// <summary>
/// The latest failed start of a follow waiting in a parcel's follow queue, for a reason other than a refusal: the
/// ended flow run the follow follows and the flow that follows it, which name the follow, the failure's message, and
/// when it failed.
/// </summary>
public sealed record FailedFollowStart(Guid ParentFlowRunId, string Flow, string Message, DateTimeOffset FailedAt)
{
    /// <summary>Whether this is a failed start of <paramref name="follow"/>.</summary>
    public bool Of(PendingFollow follow) =>
        follow.ParentFlowRunId == ParentFlowRunId && string.Equals(follow.Flow, Flow, StringComparison.Ordinal);

    /// <summary>Whether this and <paramref name="other"/> are failed starts of the same follow.</summary>
    public bool SameFollowAs(FailedFollowStart other) =>
        other.ParentFlowRunId == ParentFlowRunId && string.Equals(other.Flow, Flow, StringComparison.Ordinal);
}

/// <summary>
/// A follow waiting to start: the ended flow run it follows, the flow that follows it, and whether
/// that flow may close the parcel (<see cref="Coanda.Core.Flows.Flow.MayClose"/>), through its own
/// closing resolution or one a transition to its end names, though some of its ends may not; a flow
/// that may close waits behind every follow that may not. A follow recorded before the flag existed
/// reads as one that may not close.
/// </summary>
public sealed record PendingFollow(Guid ParentFlowRunId, string Flow, bool Closes = false);
