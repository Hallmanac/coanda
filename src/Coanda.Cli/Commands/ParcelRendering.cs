using Coanda.Core.Parcels;
using Coanda.Daemon.Api.Endpoints;
using Spectre.Console;

namespace Coanda.Cli.Commands;

/// <summary>
/// The rows <c>coa parcel show</c> writes below the parcel's own: its origin, each relation it records, and
/// every field the parcel's type version declares, in its order, with the value the parcel holds or the words
/// "not set". Every cell is escaped markup.
/// </summary>
internal static class ParcelRendering
{
    public const string NotSet = "not set";

    /// <summary>What the origin row says when a person's add created the parcel, which records no origin.</summary>
    public const string NoOrigin = "none (a person added it)";

    public static string[] OriginRow(ParcelView parcel) => ["Origin", Markup.Escape(parcel.Origin ?? NoOrigin)];

    /// <summary>One row per relation, in the order the parcel recorded them, or one row saying it records none.</summary>
    public static IEnumerable<string[]> RelationRows(ParcelView parcel) =>
        parcel.Relations.Count == 0
            ? [["Relations", "none"]]
            : parcel.Relations.Select(relation => new[] { "Relation", Markup.Escape(Describe(relation)) });

    private static string Describe(ParcelRelation relation) =>
        relation.FlowRunId is Guid flowRun
            ? $"{relation.Kind} parcel {relation.RelatedParcelId}, flow run {flowRun}"
            : $"{relation.Kind} parcel {relation.RelatedParcelId}";

    public static IEnumerable<string[]> FieldRows(ParcelView parcel) =>
        parcel.Fields.Select(field => new[] { Markup.Escape(field.Name), Markup.Escape(Describe(field.Value)) });

    private static string Describe(FieldValue? value) => value switch
    {
        { Text: { } text } => text,
        { Items: { } items } => string.Join('\n', items.Select(item => $"- {item}")),
        { Reference: { Url: { } url } reference } => $"{reference.Id} ({url})",
        { Reference: { } reference } => reference.Id,
        _ => NotSet,
    };
}
