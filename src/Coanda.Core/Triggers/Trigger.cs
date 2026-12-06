using Coanda.Core.Flows;
using Coanda.Core.Types;

namespace Coanda.Core.Triggers;

/// <summary>
/// An event kind plus equality filters, and nothing more: it matches an event of its kind when
/// every filter names a field the event carries and that field's value equals the filter's value
/// exactly, or without regard to letter case for a field in <see cref="FieldsIgnoringCase"/>. A trigger
/// never computes; a need beyond equality is an agent step.
/// </summary>
public sealed record Trigger(string EventKind, IReadOnlyDictionary<string, string> Filters)
{
    private static readonly IReadOnlySet<string> NoFields = new HashSet<string>(StringComparer.Ordinal);

    private static readonly IReadOnlySet<string> TypeOnly = new HashSet<string>(StringComparer.Ordinal) { TriggerEvent.TypeField };

    /// <summary>
    /// The fields whose filter matches a value that differs from it only in letter case; none unless
    /// <see cref="ForDefinition"/> names them.
    /// </summary>
    public IReadOnlySet<string> FieldsIgnoringCase { get; private init; } = NoFields;

    /// <summary>The trigger a flow binding is: a parcel of the type entering the bound stage.</summary>
    public static Trigger ForBinding(ParcelType type, FlowBinding binding) => new(
        TriggerEvent.ParcelEnteredKind,
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [TriggerEvent.TypeField] = type.Name,
            [TriggerEvent.StageField] = binding.Stage,
        });

    /// <summary>
    /// The trigger a follow is: a flow run ending with the followed outcome, from the followed flow
    /// when the follow names one. Like every filter, each compares for exact equality; the flow's
    /// name is folded as <see cref="TriggerEvent.FlowRunEnded"/> folds it, so any spelling of the
    /// followed flow's name matches it.
    /// </summary>
    public static Trigger ForFollow(FlowFollow follow)
    {
        var filters = new Dictionary<string, string>(StringComparer.Ordinal) { [TriggerEvent.OutcomeField] = follow.Outcome };
        if (follow.Flow is not null)
        {
            filters[TriggerEvent.FlowField] = TriggerEvent.FlowKey(follow.Flow);
        }

        return new Trigger(TriggerEvent.FlowRunEndedKind, filters);
    }

    /// <summary>
    /// The trigger a trigger definition matches by: its event kind and its filters. On a flow run's end or
    /// on attention, a <c>flow</c> filter is folded as <see cref="ForFollow"/> folds a follow's flow name,
    /// since the definition stores it as written, and a <c>type</c> filter compares without regard to letter
    /// case, as type names do everywhere else; the event's <c>type</c> value keeps the type's own spelling,
    /// since a trigger may title its parcel from it. Every other filter, and every filter of a trigger on
    /// an external event, compares exactly, as written.
    /// </summary>
    public static Trigger ForDefinition(TriggerDefinition definition)
    {
        var filters = new Dictionary<string, string>(definition.Filters, StringComparer.Ordinal);
        if (!string.Equals(definition.EventKind, TriggerEvent.FlowRunEndedKind, StringComparison.Ordinal)
            && !string.Equals(definition.EventKind, TriggerEvent.AttentionKind, StringComparison.Ordinal))
        {
            return new Trigger(definition.EventKind, filters);
        }

        if (filters.TryGetValue(TriggerEvent.FlowField, out string? flow))
        {
            filters[TriggerEvent.FlowField] = TriggerEvent.FlowKey(flow);
        }

        return new Trigger(definition.EventKind, filters) { FieldsIgnoringCase = TypeOnly };
    }

    public bool Matches(TriggerEvent candidate) =>
        string.Equals(candidate.Kind, EventKind, StringComparison.Ordinal)
        && Filters.All(filter =>
            candidate.Fields.TryGetValue(filter.Key, out string? value)
            && string.Equals(
                value,
                filter.Value,
                FieldsIgnoringCase.Contains(filter.Key) ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
}
