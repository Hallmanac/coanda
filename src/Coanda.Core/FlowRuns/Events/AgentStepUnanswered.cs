namespace Coanda.Core.FlowRuns.Events;

/// <summary>
/// The member <paramref name="Step"/> of the open visit to the group step <paramref name="Group"/> ended without an
/// answer, for <paramref name="Reason"/>, and the members after it still run. It keeps, on the member's own visit,
/// the <paramref name="Usage"/> its session reported and, when it gave no valid answer after its retry, the
/// <see cref="FileHash"/> of that session's prompt and transcript, so two members of one visit that both end this
/// way each keep their own. <paramref name="SessionId"/> is the session the visit expected when it had one.
/// </summary>
public sealed record AgentStepUnanswered(
    Guid FlowRunId,
    string Group,
    string Step,
    string Agent,
    string Reason,
    DateTimeOffset UnansweredAt,
    Guid? SessionId = null,
    Measurement? Usage = null,
    string? PromptHash = null,
    string? TranscriptHash = null);
