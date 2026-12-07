namespace Coanda.Core.FlowRuns.Events;

/// <summary>
/// A resumed agent step whose visit paused without an answer is performed again on the same
/// visit, so <paramref name="Agent"/> is spawned once more: one more spawn for the flow run, and no
/// visit, since the step was not entered again.
/// <paramref name="Group"/> names the group step whose visit the step is a member of, or is null, and then left out of the stored event, for a step that is no member; a build without groups refuses a member's event rather than fold it onto the wrong visit.
/// </summary>
public sealed record AgentStepRespawned(
    Guid FlowRunId,
    string Step,
    string Agent,
    DateTimeOffset RespawnedAt,
    string? Group = null);
