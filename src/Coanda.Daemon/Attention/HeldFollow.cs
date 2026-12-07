namespace Coanda.Daemon.Attention;

/// <summary>
/// A follow held in its parcel's follow queue after a failed start, as the attention query gives it: the parcel's
/// project, id, and title, the flow that follows, the ended flow run whose end it follows, the message of its latest
/// failed start and when that start failed, and a sentence saying what tries it again. It is listed apart from the
/// paused flow runs (<see cref="AttentionEntry"/>) and the held parcels (<see cref="HeldParcelEntry"/>), and the
/// deliver-to-window step never sends it.
/// </summary>
public sealed record HeldFollow(
    string Project,
    Guid ParcelId,
    string ParcelTitle,
    string Flow,
    Guid FollowedFlowRunId,
    string Failure,
    DateTimeOffset FailedAt,
    string Retry)
{
    /// <summary>What a held follow's entry says tries it again.</summary>
    public const string RetrySentence =
        "It is tried again at the parcel's next release or the daemon's next start, and every follow behind it waits until it starts.";
}
