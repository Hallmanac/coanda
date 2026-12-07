namespace Coanda.Daemon.Triggers;

/// <summary>
/// The followers of flow run ends that the trigger loop set to wait on a parcel but could not write to the parcel's
/// follow queue (<see cref="DeferredFollows"/>), kept so the daemon's next start decides those ends' followers again
/// before it resumes the follow queues. One document per parcel in the parcel's project, written apart from the
/// follow queue, whose write is what failed. While it keeps any follower, no follower that closes the parcel starts
/// on it. It names flow runs and flows, never an event's sequence, so a record export carries it as it is stored.
/// </summary>
public sealed class UnwrittenFollows
{
    /// <summary>The parcel's id: every follower left unwritten on a parcel is kept in its one document.</summary>
    public Guid Id { get; set; }

    /// <summary>The followers left unwritten, each end's in the order the end decided them.</summary>
    public List<PendingFollow> Pending { get; set; } = [];

    /// <summary>
    /// For each end with followers kept here, the closing follows that were already waiting on the parcel when they
    /// were kept, so the decision again queues the end's followers behind those and ahead of every closing follow
    /// queued since.
    /// </summary>
    public List<KeptEnd> Ends { get; set; } = [];
}

/// <summary>
/// An end whose waiting followers were left unwritten, and the closing follows waiting on its parcel when they were
/// kept: those in the parcel's follow queue and those of other ends already kept unwritten. An end's closing followers
/// wait behind those, as they would have had the write gone through, and ahead of any closing follow queued later.
/// </summary>
public sealed record KeptEnd(Guid ParentFlowRunId, List<PendingFollow> ClosingAhead);
