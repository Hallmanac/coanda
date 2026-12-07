using Coanda.Core.Agents;

namespace Coanda.Daemon.Executors;

/// <summary>
/// The one seam through which the daemon reaches an agent, whatever vendor runs it. An adapter
/// renders the agent definition into its vendor's invocation; the per-parcel context arrives as a
/// separate value and is never folded into the definition.
/// </summary>
public interface IAgentExecutor
{
    /// <summary>
    /// Starts a session for the agent and returns its handle. <paramref name="answerSchema"/> is the
    /// agent's own (<see cref="AgentDefinition.ResolveAnswerSchema"/>), the one its reply must end in.
    /// When <paramref name="access"/> is given, every process of the session, a resume's included,
    /// runs with its variables set. <paramref name="skills"/> are the skills the agent names, resolved
    /// from the modules switched on for the parcel's project; every process of the session, a
    /// resume's included, is given each of them and told it has them, and a process whose skills
    /// cannot all be given is not started. <paramref name="folder"/> is the folder under the work directory the
    /// session's own files go into (<see cref="SessionFiles"/>): <see cref="SessionFolder.Root"/> for an agent step that
    /// is no group's member, and a folder of its own for a member of a group visit, which every process of the
    /// session, a resume's included, a resume after a daemon restart among them, writes into and is told of.
    /// </summary>
    ValueTask<SessionHandle> SpawnAsync(
        AgentDefinition agent,
        string context,
        string workingDirectory,
        SpawnCaps caps,
        AnswerSchema answerSchema,
        CredentialProfile? credentialProfile,
        SessionAccess? access,
        IReadOnlyList<SessionSkill> skills,
        SessionFolder folder,
        CancellationToken cancellationToken);

    /// <summary>
    /// Reads the session's latest answer, the path its transcript is kept at, its usage, and the hashes
    /// of its prompt and transcript when the executor keeps those files.
    /// </summary>
    ValueTask<CollectedAnswer> CollectAsync(SessionHandle handle, CancellationToken cancellationToken);

    /// <summary>Continues the session with a message, leaving a new answer to collect.</summary>
    ValueTask ResumeAsync(SessionHandle handle, string message, CancellationToken cancellationToken);

    /// <summary>Delivers a message into a live session without expecting an answer.</summary>
    ValueTask SendAsync(SessionHandle handle, string message, CancellationToken cancellationToken);

    /// <summary>
    /// Whether <see cref="SendAsync"/> takes <paramref name="message"/> for <paramref name="handle"/> as far
    /// as its length goes: false when the send would refuse it as longer than the session reads. An
    /// executor that bounds no message accepts every one.
    /// </summary>
    bool Accepts(SessionHandle handle, string message) => true;

    /// <summary>
    /// Ends the session, and reports the usage of its attempt in progress, the one no collect has
    /// returned since the last spawn or resume, or null when the executor reports none. A stop after
    /// a collect returned has no attempt in progress; a collect that failed returned nothing, so its
    /// attempt is still in progress. What the report says is the only way the usage of an agent step
    /// that ended before it answered reaches its flow run, and it says when that usage holds no cost.
    /// </summary>
    ValueTask<StopReport?> StopAsync(SessionHandle handle, CancellationToken cancellationToken);

    /// <summary>The handles of the sessions this executor holds that have not been stopped.</summary>
    ValueTask<IReadOnlyList<SessionHandle>> ListAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Takes a handle issued before a daemon restart and returns its session, with the attempt it is
    /// on and what its earlier attempts' collects returned, when it is still held and not stopped.
    /// A session gone on a retry is a <see cref="LostSession"/> carrying what its attempts before the
    /// retry returned, handed back once; any other session that is gone is null. A returned session carries the skills it
    /// is given with the folders the executor recorded for it, which a resume copies from. When <paramref name="access"/> is given, every process the
    /// session starts from then on, a resume's included, runs with its variables set in place of
    /// whatever access the session was spawned with; a process already running keeps its own.
    /// </summary>
    ValueTask<Reattachment?> ReattachAsync(SessionHandle handle, SessionAccess? access, CancellationToken cancellationToken);
}
