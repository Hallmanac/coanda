namespace Coanda.Core.FlowRuns.Events;

/// <summary>
/// The executor returned the session <paramref name="SessionId"/> for the launch the flow run's current
/// agent step last recorded, before the session was first collected. It counts nothing.
/// <paramref name="Group"/> names the group step whose visit the step is a member of, or is null, and then left out of the stored event, for a step that is no member; a build without groups refuses a member's event rather than fold it onto the wrong visit.
/// </summary>
public sealed record AgentStepSessionOpened(
    Guid FlowRunId,
    string Step,
    Guid SessionId,
    DateTimeOffset OpenedAt,
    string? Group = null);
