using Coanda.Core.Agents;
using Coanda.Core.Definitions;

namespace Coanda.Daemon.Api.Endpoints;

/// <summary>
/// An agent resolution returns for a project, with its published model spec and, when this node holds an overlay of
/// it, the overlay's model spec in <see cref="Overlay"/>. An overlay whose vendor is not <see cref="Model"/>'s was set
/// against another vendor, and a launch of the agent pauses on it rather than run with it.
/// </summary>
public sealed record AgentView(string Name, int Version, ModelSpec Model, string Hash, ModelSpec? Overlay = null)
{
    public static AgentView From(Definition definition, AgentOverlay? overlay) => new(
        definition.Name, definition.VersionNumber, AgentDefinition.FromJson(definition.Content).Model, definition.ContentHash, overlay?.Spec);
}

/// <summary>An overlay this node holds for a project's agent: the agent's name, the model spec it gives, and who set it and when.</summary>
public sealed record AgentOverlayView(string Agent, ModelSpec Model, string SetBy, DateTimeOffset SetAt)
{
    public static AgentOverlayView From(AgentOverlay overlay) => new(overlay.Agent, overlay.Spec, overlay.SetBy, overlay.SetAt);
}

/// <summary>Sets this node's overlay of the project's agent named <see cref="Agent"/> to a model and an effort of its published vendor.</summary>
public sealed record AgentOverlaySetRequest(string Project, string Agent, string Model, string Effort);

/// <summary>Clears this node's overlay of the project's agent named <see cref="Agent"/>.</summary>
public sealed record AgentOverlayClearRequest(string Project, string Agent);

/// <summary>
/// What a set or a clear of an overlay changed: the agent, the published model spec the overlay was set against
/// (for a clear, the one resolution returns now, or null when it returns no published agent of that name), and the
/// overlay's model spec (for a clear, the one it gave before it was cleared).
/// </summary>
public sealed record AgentOverlayChangeView(string Project, string Agent, ModelSpec? Published, ModelSpec Overlay);
