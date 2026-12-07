namespace Coanda.Core.Flows;

/// <summary>
/// What a session source names: two fields of the declaring step's parcel, one whose text is the id of
/// a flow run and one whose text is the name of a step of that flow run. Each is checked only as a
/// plain field name; a field the parcel's type does not declare, or the parcel leaves unset, is a state
/// the context states rather than a refusal. The values are read when the step spawns, never here.
/// </summary>
public sealed record SessionSource
{
    /// <summary>The field whose text value is the id of the flow run, or null when the content names none, which validation refuses.</summary>
    public string? FlowRunField { get; init; }

    /// <summary>The field whose text value is the name of a step of that flow run, or null as <see cref="FlowRunField"/> is.</summary>
    public string? StepField { get; init; }
}
