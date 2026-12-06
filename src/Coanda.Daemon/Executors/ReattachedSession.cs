using Coanda.Core.FlowRuns;

namespace Coanda.Daemon.Executors;

/// <summary>
/// A session a reattach found still held, and where it stands: its handle, the place of its latest
/// attempt in it (one for the spawn, and one more for every resume since), and the usage a collect
/// returned for every attempt before that one, which an agent step picking the session up again counts
/// as its own. The attempts before the latest are none for a session still on its spawn, so its
/// earlier usage is <see cref="Nothing"/>. <see cref="Finished"/> says whether the latest attempt's
/// process had already ended, with an answer to collect, when the session was reattached: its collect
/// then returns at once, whatever time has passed since its launch. <see cref="Skills"/> are the skills
/// every process of the session is given, with the folders a resume of it copies them from.
/// </summary>
public sealed record ReattachedSession(SessionHandle Handle, int Attempt, Measurement Earlier, bool Finished = false) : Reattachment(Handle)
{
    /// <summary>
    /// The skills the session is given, each with the folder the executor copies it from before a
    /// resumed process starts, as the executor recorded them for the session rather than as this
    /// daemon's modules hold them; none for a session given none. Left as the shared empty list when
    /// there are none, so a session of no skill equals one built without them.
    /// </summary>
    public IReadOnlyList<SessionSkill> Skills { get; init; } = [];

    /// <summary>
    /// The usage of no attempt at all, with four zero token counts, so that adding a split
    /// measurement to it keeps the split.
    /// </summary>
    public static readonly Measurement Nothing = new(0, 0m, 0, TimeSpan.Zero, 0, 0, 0, 0);

    /// <summary>A session still on the attempt its spawn started, so nothing came before it.</summary>
    public static ReattachedSession OnSpawn(SessionHandle handle) => new(handle, 1, Nothing);
}
