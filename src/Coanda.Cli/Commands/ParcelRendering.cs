using Coanda.Core.Parcels;
using Coanda.Daemon.Api.Endpoints;
using Spectre.Console;

namespace Coanda.Cli.Commands;

/// <summary>
/// The rows <c>coa parcel show</c> writes: the parcel's own, its origin, each relation it records, and every
/// field the parcel's type version declares, in its order, with the value the parcel holds or the words
/// "not set". Every cell is escaped markup with its control characters escaped, except that a field's value
/// keeps its line breaks and tabs, so a list or a paragraph still prints across lines.
/// </summary>
internal static class ParcelRendering
{
    public const string NotSet = "not set";

    /// <summary>What the origin row says when a person's add created the parcel, which records no origin.</summary>
    public const string NoOrigin = "none (a person added it)";

    /// <summary>The table <c>coa parcel show</c> writes: a key and a value on each of <see cref="ShowRows"/>.</summary>
    public static Table ShowTable(ParcelView parcel)
    {
        var table = new Table().HideHeaders().AddColumns("k", "v");
        foreach (string[] row in ShowRows(parcel))
        {
            table.AddRow(row);
        }

        return table;
    }

    /// <summary>Every row <c>coa parcel show</c> writes, in order.</summary>
    public static IEnumerable<string[]> ShowRows(ParcelView parcel) =>
    [
        .. HeadRows(parcel),
        OriginRow(parcel),
        .. RelationRows(parcel),
        .. FieldRows(parcel),
    ];

    /// <summary>The parcel's own rows: its id, project, type, stage, title, times, how it ended once it has, and its live flow run.</summary>
    public static IEnumerable<string[]> HeadRows(ParcelView parcel)
    {
        List<string[]> rows =
        [
            ["Id", parcel.Id.ToString()],
            ["Project", Printable.Markup(parcel.Project)],
            ["Type", Printable.Markup($"{parcel.Type}@{parcel.TypeHash}")],
            ["Stage", Printable.Markup(parcel.Stage)],
            ["Title", Printable.Markup(parcel.Title)],
            ["Created", Printable.Markup($"{parcel.CreatedAt.ToLocalTime():yyyy-MM-dd HH:mm zzz} by {parcel.CreatedBy}")],
            ["Updated", parcel.UpdatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm zzz")],
        ];
        if (parcel.Resolution is not null)
        {
            rows.Add(["Resolution", Printable.Markup($"{parcel.Resolution}: {parcel.CloseReason ?? string.Empty}")]);
        }

        rows.Add(["Flow run", parcel.LiveFlowRunId is Guid flowRun ? flowRun.ToString() : "none"]);
        return rows;
    }

    public static string[] OriginRow(ParcelView parcel) => ["Origin", Printable.Markup(parcel.Origin ?? NoOrigin)];

    /// <summary>One row per relation, in the order the parcel recorded them, or one row saying it records none.</summary>
    public static IEnumerable<string[]> RelationRows(ParcelView parcel) =>
        parcel.Relations.Count == 0
            ? [["Relations", "none"]]
            : parcel.Relations.Select(relation => new[] { "Relation", Printable.Markup(Describe(relation)) });

    private static string Describe(ParcelRelation relation) =>
        relation.FlowRunId is Guid flowRun
            ? $"{relation.Kind} parcel {relation.RelatedParcelId}, flow run {flowRun}"
            : $"{relation.Kind} parcel {relation.RelatedParcelId}";

    public static IEnumerable<string[]> FieldRows(ParcelView parcel) =>
        parcel.Fields.Select(field => new[] { Printable.Markup(field.Name), Printable.MarkupLines(Describe(field.Value)) });

    private static string Describe(FieldValue? value) => value switch
    {
        { Text: { } text } => text,
        { Items: { } items } => string.Join('\n', items.Select(item => $"- {item}")),
        { Reference: { Url: { } url } reference } => $"{reference.Id} ({url})",
        { Reference: { } reference } => reference.Id,
        _ => NotSet,
    };
}
