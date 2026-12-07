namespace Coanda.Daemon.Triggers;

/// <summary>
/// The follows the trigger loop could not start yet because their parcel already had a live flow run,
/// most often another follower of the same end. One document per parcel in the parcel's project, so
/// it survives a restart; each release of the parcel's live flow run starts the oldest pending follow,
/// and a follow still waiting keeps its place until a later release. The daemon's start does the same for
/// a parcel with no live flow run, so a queue no release is left to start does not wait forever. A follow
/// whose start is refused leaves the queue, since a rule would refuse it again; one whose start fails for any
/// other reason keeps its place, with every follow behind it held there, until a later release or start
/// starts it.
/// </summary>
public sealed class DeferredFollows
{
    /// <summary>The parcel's id: every follow waiting on a parcel waits in its one document.</summary>
    public Guid Id { get; set; }

    /// <summary>The follows waiting for the parcel, oldest first.</summary>
    public List<PendingFollow> Pending { get; set; } = [];
}

/// <summary>
/// A follow waiting to start: the ended flow run it follows, the flow that follows it, and whether
/// that flow closes the parcel when it ends, which makes it wait behind every follow that does
/// not. A follow recorded before the flag existed reads as not closing.
/// </summary>
public sealed record PendingFollow(Guid ParentFlowRunId, string Flow, bool Closes = false);
