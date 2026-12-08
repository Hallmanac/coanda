namespace Coanda.Core.Agents.Events;

/// <summary>
/// A published agent of a project was set to run on this node with another model and effort of the vendor
/// <paramref name="Vendor"/>, the vendor of the published agent it was set against. It is recorded in the node
/// tenant, never in the project's own, so nothing the project replicates or exports carries it, and it changes no
/// definition. A later one for the same project and agent replaces the model and effort, and one after a clear sets
/// the overlay again.
/// </summary>
public sealed record AgentOverlaySet(
    Guid OverlayId,
    string Project,
    string Agent,
    string Vendor,
    string Model,
    string Effort,
    string SetBy,
    DateTimeOffset SetAt);
