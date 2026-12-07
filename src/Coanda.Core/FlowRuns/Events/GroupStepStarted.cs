namespace Coanda.Core.FlowRuns.Events;

/// <summary>
/// A flow run entered the group step <paramref name="Step"/>, whose <paramref name="Members"/> it names as the flow
/// declares them: one more visit to the group, and no spawn, since no member is entered yet
/// (<see cref="GroupMembersEntered"/>). A type of its own, so a build without groups refuses it rather than fold it.
/// </summary>
public sealed record GroupStepStarted(
    Guid FlowRunId,
    string Step,
    IReadOnlyList<string> Members,
    DateTimeOffset StartedAt);
