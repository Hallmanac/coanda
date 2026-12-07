namespace Coanda.Core.FlowRuns.Events;

/// <summary>
/// An agent step on step <paramref name="Step"/> ended without its answer or its pause being recorded,
/// because a person paused or stopped the flow run while it ran or because its visit no longer expected
/// the session <paramref name="SessionId"/>. What it reported spending is kept all the same: the
/// <paramref name="Usage"/> counts toward the flow run's cost as an answer's measurement does. It
/// changes nothing else on the flow run.
/// <paramref name="Group"/> names the group step whose visit the step is a member of, or is null, and then left out of the stored event, for a step that is no member; a build without groups refuses a member's event rather than fold it onto the wrong visit.
/// </summary>
public sealed record AgentStepUsageRecorded(
    Guid FlowRunId,
    string Step,
    string Agent,
    Guid SessionId,
    Measurement Usage,
    DateTimeOffset RecordedAt,
    string? Group = null);
