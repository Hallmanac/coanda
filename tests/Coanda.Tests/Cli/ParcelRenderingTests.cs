using Coanda.Cli.Commands;
using Coanda.Core.Parcels;
using Coanda.Core.Types;
using Coanda.Daemon.Api.Endpoints;

namespace Coanda.Tests.Cli;

public sealed class ParcelRenderingTests
{
    [Fact]
    public void Each_kind_of_value_is_built_from_its_own_options()
    {
        Assert.Equivalent(FieldValue.OfText("Ship it."), new ParcelSetSettings { Id = "x", Field = "objective", Text = "Ship it." }.ToValue(), strict: true);
        Assert.Equivalent(FieldValue.OfItems("one", "two"), new ParcelSetSettings { Id = "x", Field = "criteria", Items = ["one", "two"] }.ToValue(), strict: true);
        Assert.Equivalent(FieldValue.OfReference("42"), new ParcelSetSettings { Id = "x", Field = "pull-request", Reference = "42" }.ToValue(), strict: true);
        Assert.Equivalent(
            FieldValue.OfReference("42", "https://example.com/pull/42"),
            new ParcelSetSettings { Id = "x", Field = "pull-request", Reference = "42", Url = "https://example.com/pull/42" }.ToValue(),
            strict: true);
        // two shapes are sent as given, for the daemon to refuse
        Assert.Null(new ParcelSetSettings { Id = "x", Field = "objective", Text = "a", Items = ["b"] }.ToValue().Kind);
    }

    [Fact]
    public void List_with_nothing_to_show_says_no_open_parcels_and_with_all_says_no_parcels()
    {
        Assert.Equal("No open parcels in coanda.", ParcelListCommand.EmptyLine("coanda", all: false));
        Assert.Equal("No parcels in coanda.", ParcelListCommand.EmptyLine("coanda", all: true));
        Assert.Equal("No parcels in [[x]].", ParcelListCommand.EmptyLine("[x]", all: true));
    }

    [Fact]
    public void Show_prints_every_declared_field_in_order_with_its_value_or_not_set_and_escapes_markup()
    {
        var parcel = new ParcelView(
            Guid.Empty, "coanda", "task", "0123456789abcdef", "refine", "x", "brian", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null, null, null,
            [
                new ParcelFieldView("objective", FieldKinds.Text, FieldValue.OfText("Use [bold] as text")),
                new ParcelFieldView("criteria", FieldKinds.TextList, null),
            ],
            [],
            null);

        Assert.Equal([["objective", "Use [[bold]] as text"], ["criteria", "not set"]], ParcelRendering.FieldRows(parcel));
    }

    [Fact]
    public void Show_prints_each_relation_in_order_with_its_flow_run_when_it_names_one_and_the_origin_escaped()
    {
        Guid source = Guid.Parse("01920000-0000-7000-8000-000000000001");
        Guid blocker = Guid.Parse("01920000-0000-7000-8000-000000000002");
        Guid flowRun = Guid.Parse("01920000-0000-7000-8000-000000000003");
        ParcelView related = Parcel(
            [new ParcelRelation(RelationKinds.DerivedFrom, source, flowRun), new ParcelRelation(RelationKinds.BlockedBy, blocker, null)],
            "trigger:[docked]");

        Assert.Equal(
            [
                ["Relation", $"derived-from parcel {source}, flow run {flowRun}"],
                ["Relation", $"blocked-by parcel {blocker}"],
            ],
            ParcelRendering.RelationRows(related));
        Assert.Equal(["Origin", "trigger:[[docked]]"], ParcelRendering.OriginRow(related));
    }

    [Fact]
    public void Show_says_a_parcel_with_no_relation_records_none_and_one_a_person_added_has_no_origin()
    {
        ParcelView added = Parcel([], null);

        Assert.Equal([["Relations", "none"]], ParcelRendering.RelationRows(added));
        Assert.Equal(["Origin", ParcelRendering.NoOrigin], ParcelRendering.OriginRow(added));
    }

    [Fact]
    public void Show_prints_a_title_and_a_text_value_holding_an_escape_sequence_as_escaped_text_and_a_line_feed_across_two_lines()
    {
        var parcel = new ParcelView(
            Guid.Empty, "coanda", "task", "0123456789abcdef", "refine", "Title \u001B[2J cleared", "brian", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch,
            null, null, null,
            [
                new ParcelFieldView("objective", FieldKinds.Text, FieldValue.OfText("Objective \u001B]0;owned\u0007 titled")),
                new ParcelFieldView("notes", FieldKinds.Text, FieldValue.OfText("First [line]\nSecond line")),
            ],
            [],
            null);

        List<string[]> rows = [.. ParcelRendering.ShowRows(parcel)];
        Assert.Contains(["Title", @"Title \u001B[[2J cleared"], rows);
        Assert.Contains(["objective", @"Objective \u001B]]0;owned\u0007 titled"], rows);
        Assert.Contains(["notes", "First [[line]]\nSecond line"], rows);

        string printed = PrintableTests.Written(console =>
        {
            console.Write(ParcelRendering.ShowTable(parcel));
            return 0;
        }, out _);
        Assert.DoesNotContain(printed, character => PrintableTests.IsControl(character) && character is not '\n' and not '\r');
        Assert.Contains(@"Title \u001B[2J cleared", printed, StringComparison.Ordinal);
        Assert.Contains(@"Objective \u001B]0;owned\u0007 titled", printed, StringComparison.Ordinal);
        string first = Assert.Single(printed.Split('\n'), line => line.Contains("First [line]", StringComparison.Ordinal));
        Assert.DoesNotContain("Second line", first, StringComparison.Ordinal);
        Assert.Single(printed.Split('\n'), line => line.Contains("Second line", StringComparison.Ordinal));
    }

    private static ParcelView Parcel(IReadOnlyList<ParcelRelation> relations, string? origin) => new(
        Guid.Empty, "coanda", "task", "0123456789abcdef", "refine", "x", "brian", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null, null, null,
        [], relations, origin);
}
