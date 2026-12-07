using System.Text.Json.Serialization;

namespace Coanda.Core.Flows;

/// <summary>
/// One source an agent step's context carries, naming exactly one kind:
/// <list type="bullet">
/// <item>a step of the same flow, <c>{"Step": "&lt;step&gt;"}</c>, whose latest recorded answer or
/// result on the same flow run the context carries;</item>
/// <item>a step of a named flow, <c>{"Flow": "&lt;flow&gt;", "Step": "&lt;step&gt;"}</c>, whose latest
/// recording on the same parcel the context carries; the flow may be the declaring step's own and
/// the step may be the declaring step itself, so a re-review reads its own flow's earlier answer;</item>
/// <item>the open parcels of a named parcel type, <c>{"Type": "&lt;type&gt;"}</c>, optionally declaring how
/// many it lists, <c>{"Type": "&lt;type&gt;", "Limit": &lt;n&gt;}</c>, from 1 to <see cref="LimitCeiling"/>,
/// and <see cref="DefaultLimit"/> when it declares none;</item>
/// <item>the parcel's origin, <c>{"Origin": true}</c>: the parcel it was derived from and the flow run
/// that caused it;</item>
/// <item>the parcels the step's own flow run derived, <c>{"Derived": true}</c>, optionally declaring how
/// many it lists, <c>{"Derived": true, "Limit": &lt;n&gt;}</c>, within the type source's bounds: each
/// parcel named in the parcel ids of a derive-parcels result recorded on the flow run, once, in the order
/// derived (by the order the visits were entered, then by position in the result), with its type, stage,
/// title, resolution or that it is still open, and every field it holds. When more were derived than
/// the limit, it lists the most recently derived ones after a line counting the earlier ones left out; a
/// parcel not in this node's record within the project renders as one line saying so, and a flow run
/// that derived nothing renders as one line saying so. A parcel related to this one by derived-from
/// that the flow run did not derive itself, as a trigger's is, is not listed;</item>
/// <item>the kept session of an agent step that two of the parcel's fields name,
/// <c>{"Session": {"FlowRunField": "&lt;field&gt;", "StepField": "&lt;field&gt;"}}</c>: the prompt and the
/// transcript that the latest answered visit of the named step on the named flow run kept on this node,
/// each given as a file when it matches the hash its answer recorded (<see cref="SessionSource"/>).</item>
/// </list>
/// Each kind's property is nullable and left out of the content when unset, so a step source writes
/// and hashes as it did before the other kinds existed, a type source declaring no limit writes and
/// hashes as it did before a limit could be declared, and a flow naming no derived source writes and
/// hashes as it did before that kind existed. Content naming no kind, or more than one, is
/// read and then refused by validation with the source's position rather than by the reader. A named
/// flow or type is checked only as a plain name: an absent one reads as empty in the context.
/// </summary>
public sealed record FlowSource
{
    /// <summary>The flow whose <see cref="Step"/> this source reads on the same parcel, or null for a step of the same flow run.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Flow { get; init; }

    /// <summary>The step this source reads: of the same flow, or of <see cref="Flow"/> when that is set; null when the source names none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Step { get; init; }

    /// <summary>The parcel type whose open parcels this source reads, or null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Type { get; init; }

    /// <summary>True when this source reads the parcel's origin; null otherwise. False names no kind and is refused.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Origin { get; init; }

    /// <summary>True when this source reads the parcels the step's own flow run derived; null otherwise. False names no kind and is refused.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Derived { get; init; }

    /// <summary>The parcel fields naming the flow run and the step whose kept session this source gives, or null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SessionSource? Session { get; init; }

    /// <summary>The most parcels a type source or a derived source lists when it declares no <see cref="Limit"/>.</summary>
    public const int DefaultLimit = 50;

    /// <summary>
    /// The most parcels a type source or a derived source may declare it lists. It is set from the total context cap's
    /// length: a source at the ceiling leaves room for another at the default and for the rest of a step's
    /// context. The total context cap, not this ceiling, is the final bound on what a step receives.
    /// </summary>
    public const int LimitCeiling = 100;

    /// <summary>
    /// How many parcels a type source or a derived source lists, from 1 to <see cref="LimitCeiling"/>;
    /// null for <see cref="DefaultLimit"/>. A type source lists that many of the most recently created
    /// open parcels of its type, and a derived source that many of the most recently derived parcels of
    /// its flow run, in derive order; each says in a line of its own how many it left out. Only a type
    /// source or a derived source declares one.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Limit { get; init; }
}
