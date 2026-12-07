namespace Coanda.Daemon.Executors;

/// <summary>
/// What a group member's session source holds it to: the flow run the member runs on, its group, and the group's
/// other members, whose kept sessions on that flow run the source never gives (<see cref="KeptSessionFiles.ReadAsync"/>).
/// </summary>
/// <param name="FlowRunId">The flow run the member runs on.</param>
/// <param name="Group">The group step that names the member.</param>
/// <param name="Siblings">Every other member that group names.</param>
public sealed record MemberSiblings(Guid FlowRunId, string Group, IReadOnlyList<string> Siblings)
{
    /// <summary>Whether <paramref name="step"/> on the flow run <paramref name="flowRunId"/> is one of the member's siblings.</summary>
    public bool Names(Guid flowRunId, string step) =>
        flowRunId == FlowRunId && Siblings.Contains(step, StringComparer.Ordinal);
}
