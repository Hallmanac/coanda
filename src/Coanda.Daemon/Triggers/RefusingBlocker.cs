using Coanda.Core;

namespace Coanda.Daemon.Triggers;

/// <summary>
/// A parcel blocking an entry that the trigger loop judged will never release it: its id, the resolution it closed
/// with, the hash of the type version its record names, and that version's type name, which is null when this node
/// does not hold that version, since what the loop cannot judge it never counts as a release.
/// </summary>
public sealed record RefusingBlocker(Guid Id, string Resolution, string TypeHash, string? TypeName)
{
    /// <summary>Why the blocker will not release the parcel it blocks, naming the blocker by its short id.</summary>
    public string Why =>
        TypeName is null
            ? $"{Ids.Short(Id)} is closed as '{Resolution}' under type version {TypeHash}, which this node does not hold"
            : $"{Ids.Short(Id)} is closed as '{Resolution}', which its type '{TypeName}' does not list as releasing";
}
