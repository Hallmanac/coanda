using Coanda.Core.FlowRuns;

namespace Coanda.Daemon.Executors;

/// <summary>
/// How one agent step ended: a valid answer, or a pause with a reason and a lever. Either carries the
/// session the agent step ran in, which is still open so the runner can stop it or keep it for a
/// reattach, and the usage of every attempt summed, since a retry's cost counts against the flow's
/// budget too. Either carries the hashes of the session's prompt and transcript that the collect it
/// came from returned, when the executor keeps those files.
/// </summary>
public abstract record AgentStepOutcome(SessionHandle Session, Measurement Usage)
{
    /// <summary>The agent answered with a document its schema accepts.</summary>
    public sealed record Answered(SessionHandle Session, string Answer, string TranscriptPath, Measurement Usage, SessionFileHashes? Hashes = null)
        : AgentStepOutcome(Session, Usage);

    /// <summary>The agent gave no valid answer after its one retry; the lever is the transcript path.</summary>
    public sealed record Paused(SessionHandle Session, string Reason, string Lever, Measurement Usage, SessionFileHashes? Hashes = null)
        : AgentStepOutcome(Session, Usage);

    /// <summary>
    /// The agent's first answer was missing or invalid, but its session was not resumed for the retry,
    /// because the content of one or more of the skills its launch recorded no longer matches that
    /// record, or could not be read to tell: <paramref name="Changes"/> says so of each such skill, by
    /// name and module. The usage is the first attempt's.
    /// </summary>
    public sealed record SkillsChanged(SessionHandle Session, IReadOnlyList<string> Changes, Measurement Usage, SessionFileHashes? Hashes = null)
        : AgentStepOutcome(Session, Usage);
}
