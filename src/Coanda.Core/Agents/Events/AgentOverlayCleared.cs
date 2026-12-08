namespace Coanda.Core.Agents.Events;

/// <summary>
/// The overlay of a project's agent on this node was cleared, so the agent's next launch here runs with its
/// published model spec again. Recorded in the node tenant, in the overlay's own stream.
/// </summary>
public sealed record AgentOverlayCleared(
    Guid OverlayId,
    string Project,
    string Agent,
    string ClearedBy,
    DateTimeOffset ClearedAt);
