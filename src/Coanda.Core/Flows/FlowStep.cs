using System.Text.Json;
using System.Text.Json.Serialization;

namespace Coanda.Core.Flows;

/// <summary>
/// A step of a flow. An agent step names an <see cref="Agent"/> and an <see cref="AnswerSchema"/>; a
/// system step names a <see cref="SystemStep"/> and holds zero or more named <see cref="Arguments"/>. Exactly
/// one of agent and system step is set. An agent step may declare the parcel <see cref="Fields"/> its context
/// carries, and the <see cref="Sources"/> it carries after them (steps of its flow run, a named flow's step on
/// the same parcel, the open parcels of a type, or the parcel's origin); a system step declares neither. A group
/// step names neither an agent nor a system step: it names its <see cref="Members"/>, agent steps of the same flow
/// run on one visit, and the answer field it <see cref="Join"/>s them on, and declares nothing else but its
/// transitions (<see cref="Flow.GroupRefusal"/>).
/// </summary>
public sealed record FlowStep
{
    public string Name { get; init; } = string.Empty;
    public string? Agent { get; init; }
    public string? AnswerSchema { get; init; }
    public string? SystemStep { get; init; }
    public IReadOnlyDictionary<string, JsonElement> Arguments { get; init; } = new Dictionary<string, JsonElement>();
    public IReadOnlyList<FlowTransition> Transitions { get; init; } = [];

    /// <summary>The parcel fields an agent step's context carries, in this order; none for a system step.</summary>
    public IReadOnlyList<string> Fields { get; init; } = [];

    /// <summary>The sources an agent step's context carries after its fields, in this order; none for a system step.</summary>
    public IReadOnlyList<FlowSource> Sources { get; init; } = [];

    /// <summary>
    /// The agent steps of the same flow a group step runs on each visit, in this order, or null for a step that is
    /// not a group. Left out of the content when null, so a step that is not a group writes and hashes as it did
    /// before groups existed.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Members { get; init; }

    /// <summary>
    /// The answer field a group step joins its members' answers on, or null for a step that is not a group. Left
    /// out of the content when null, as <see cref="Members"/> is.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Join { get; init; }

    /// <summary>Whether the step is a group step: it names members or a join field. Derived, so never written into content.</summary>
    [JsonIgnore]
    public bool IsGroup => Members is not null || Join is not null;

    /// <summary>Whether the step is an agent step; derived from <see cref="Agent"/>, so never written into content.</summary>
    [JsonIgnore]
    public bool IsAgentStep => !string.IsNullOrWhiteSpace(Agent);

    /// <summary>Whether the step is a system step; derived from <see cref="SystemStep"/>, so never written into content.</summary>
    [JsonIgnore]
    public bool IsSystemStep => !string.IsNullOrWhiteSpace(SystemStep);
}
