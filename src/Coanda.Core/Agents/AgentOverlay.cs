using System.Text.Json.Serialization;
using Coanda.Core.Agents.Events;

namespace Coanda.Core.Agents;

/// <summary>
/// The model and effort one named agent of a project runs with on this node in place of its published ones: a
/// node-local setting, one per project and agent, kept in the node tenant. It records the vendor of the published
/// agent it was set against and never changes the vendor. A cleared overlay keeps its stream and its document,
/// marked <see cref="Cleared"/>, so a later set of the same agent appends to the same stream. State changes only
/// through <c>Apply</c>; the rules live in <see cref="AgentOverlayDecider"/>. The store snapshots this class inline.
/// </summary>
public sealed class AgentOverlay
{
    [JsonInclude]
    public Guid Id { get; private set; }
    [JsonInclude]
    public string Project { get; private set; } = string.Empty;
    [JsonInclude]
    public string Agent { get; private set; } = string.Empty;
    [JsonInclude]
    public string Vendor { get; private set; } = string.Empty;
    [JsonInclude]
    public string Model { get; private set; } = string.Empty;
    [JsonInclude]
    public string Effort { get; private set; } = string.Empty;
    [JsonInclude]
    public string SetBy { get; private set; } = string.Empty;
    [JsonInclude]
    public DateTimeOffset SetAt { get; private set; }
    [JsonInclude]
    public bool Cleared { get; private set; }
    [JsonInclude]
    public string? ClearedBy { get; private set; }
    [JsonInclude]
    public DateTimeOffset? ClearedAt { get; private set; }

    /// <summary>The model spec a launch of the agent runs with while the overlay is set.</summary>
    [JsonIgnore]
    public ModelSpec Spec => new(Vendor, Model, Effort);

    public static AgentOverlay Create(AgentOverlaySet set)
    {
        var overlay = new AgentOverlay();
        overlay.Apply(set);
        return overlay;
    }

    public void Apply(AgentOverlaySet set)
    {
        Id = set.OverlayId;
        Project = set.Project;
        Agent = set.Agent;
        Vendor = set.Vendor;
        Model = set.Model;
        Effort = set.Effort;
        SetBy = set.SetBy;
        SetAt = set.SetAt;
        Cleared = false;
        ClearedBy = null;
        ClearedAt = null;
    }

    public void Apply(AgentOverlayCleared cleared)
    {
        Cleared = true;
        ClearedBy = cleared.ClearedBy;
        ClearedAt = cleared.ClearedAt;
    }
}
