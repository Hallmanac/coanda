namespace Coanda.Core.FlowRuns.Events;

/// <summary>
/// The visit to the group step <paramref name="Group"/> entered every one of its <paramref name="Members"/> at
/// once, each an agent step visit of its own under its own step name: one more visit to each member and one
/// more spawn for each. It is recorded only once the group keeps its rules and the flow's spawn cap covers every
/// member, so a group visit enters all of its members or none.
/// </summary>
public sealed record GroupMembersEntered(
    Guid FlowRunId,
    string Group,
    IReadOnlyList<GroupMember> Members,
    DateTimeOffset EnteredAt);
