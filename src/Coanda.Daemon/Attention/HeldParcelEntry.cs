using Coanda.Daemon.Triggers;

namespace Coanda.Daemon.Attention;

/// <summary>
/// A parcel held at its entry into a stage because a parcel blocking it there closed in a way that never releases it
/// (<see cref="HeldParcel"/>), as the attention query gives it: the parcel's project, id, and title, the stage it
/// entered, the flow that stage binds, which did not start, each blocker the trigger loop judged will not release it,
/// each other blocker of that entry this node's record does not hold as closed when the query is answered, the
/// sentence the loop recorded saying why it is held, what a person acts on to release it, and when the hold was
/// recorded. It is listed apart from the paused flow runs (<see cref="AttentionEntry"/>) and the held follows
/// (<see cref="HeldFollow"/>), and the deliver-to-window step never sends it.
/// </summary>
public sealed record HeldParcelEntry(
    string Project,
    Guid ParcelId,
    string ParcelTitle,
    string Stage,
    string Flow,
    IReadOnlyList<RefusingBlocker> Refusing,
    IReadOnlyList<Guid> StillOpen,
    string Reason,
    string Lever,
    DateTimeOffset HeldAt);
