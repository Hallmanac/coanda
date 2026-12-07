using System.Text.Json.Serialization;

namespace Coanda.Core.Triggers;

/// <summary>
/// A target that creates a parcel of <see cref="ParcelType"/>, titled by the value of the event field
/// <see cref="TitleField"/>, and starts <see cref="Flow"/> on it. The parcel may also be created holding
/// values from the event: <see cref="Fields"/> maps fields its type declares to the event fields whose
/// values fill them, a text field with the value itself, a text-list field with a list holding that one
/// value, and a reference field with a reference whose identifier is the value and which has no URL. The
/// names are not resolved when the trigger is drafted; the trigger loop refuses a missing one when it fires. A trigger
/// that creates parcels may also give declared fields fixed values: <see cref="FixedValues"/> maps fields its type declares
/// to text written in the trigger's definition, which fills each field kind as an event field's value does. A field takes
/// its value either from the event or as a fixed value, never both.
/// </summary>
public sealed record CreateParcelTarget
{
    public string? ParcelType { get; init; }
    public string? TitleField { get; init; }
    public string? Flow { get; init; }

    /// <summary>
    /// Fields of the parcel type, spelled exactly as the type declares them, to the event fields whose values
    /// the parcel is created holding in them. Left out of the JSON when absent, and an empty map is written and
    /// hashed as an absent one.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, string>? Fields { get; init; }

    /// <summary>
    /// Fields of the parcel type, spelled exactly as the type declares them, to the text the parcel is created holding in
    /// them, written as it is. No field is named both here and in <see cref="Fields"/>. Left out of the JSON when absent,
    /// and an empty map is written and hashed as an absent one.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, string>? FixedValues { get; init; }
}
