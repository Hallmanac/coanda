using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Coanda.Cli;
using Coanda.Core;
using Coanda.Core.Parcels;
using Coanda.Daemon;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Tests.Daemon;

namespace Coanda.Tests.Cli;

/// <summary>
/// <c>coa parcel list --json</c> writes the project's parcels as one JSON array, the loopback API's parcel view,
/// with nothing around it, while <c>coa parcel list</c> without it still prints the table or the empty line.
/// </summary>
public sealed partial class ParcelListCommandTests
{
    private const string Project = "listed";
    private const string Repo = "git@example.invalid:listed.git";
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task With_json_it_writes_the_api_s_open_parcels_and_with_all_its_closed_ones_too()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        using var client = new DaemonClient(temp.Home);
        await RegisterAsync(temp.Home);
        ParcelView open = await AddAsync(client, "Still open");
        ParcelView closed = await AddAsync(client, "Closed already");
        await client.PostAsync<ParcelView>("/parcels/set-field", new ParcelSetFieldRequest(Project, open.Id, "objective", FieldValue.OfText("Read it")), None);
        await client.PostAsync<ParcelView>("/parcels/close", new ParcelCloseRequest(Project, closed.Id, "abandoned", "Not needed"), None);
        ParcelView later = await AddAsync(client, "Opened later");

        Ran openOnly = await CoaProcess.RunUtf8Async(temp.Home, None, "parcel", "list", "--json", "--project", Project);
        Ran all = await CoaProcess.RunUtf8Async(temp.Home, None, "parcel", "list", "--json", "--all", "--project", Project);
        JsonArray api = await client.GetAsync<JsonArray>($"/parcels?project={Project}", None);

        JsonArray openOutput = ParsedArray(openOnly);
        JsonArray allOutput = ParsedArray(all);
        Assert.True(JsonNode.DeepEquals(new JsonArray([.. api.Where(p => p?["resolution"] is null).Select(p => p?.DeepClone())]), openOutput), openOnly.Output);
        Assert.True(JsonNode.DeepEquals(api, allOutput), all.Output);
        Assert.Equal([open.Id.ToString(), later.Id.ToString()], openOutput.Select(p => p?["id"]?.GetValue<string>()));
        Assert.Equal([open.Id.ToString(), closed.Id.ToString(), later.Id.ToString()], allOutput.Select(p => p?["id"]?.GetValue<string>()));

        JsonNode first = openOutput[0] ?? throw new InvalidOperationException("No first parcel.");
        Assert.Equal("task", first["type"]?.GetValue<string>());
        Assert.Equal("refine", first["stage"]?.GetValue<string>());
        Assert.Equal("Still open", first["title"]?.GetValue<string>());
        Assert.Null(first["resolution"]);
        Assert.Equal("abandoned", allOutput[1]?["resolution"]?.GetValue<string>());
        JsonArray fields = first["fields"]?.AsArray() ?? throw new InvalidOperationException("No fields.");
        Assert.Equal(["objective", "criteria", "non-goals", "pull-request", "repos"], fields.Select(f => f?["name"]?.GetValue<string>()));
        Assert.Equal("Read it", fields[0]?["value"]?["text"]?.GetValue<string>());
        Assert.Null(fields[1]?["value"]);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task With_json_and_nothing_to_list_it_writes_an_empty_array()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        using var client = new DaemonClient(temp.Home);
        await RegisterAsync(temp.Home);
        ParcelView closed = await AddAsync(client, "Closed already");
        await client.PostAsync<ParcelView>("/parcels/close", new ParcelCloseRequest(Project, closed.Id, "abandoned", "Not needed"), None);

        Ran openOnly = await CoaProcess.RunUtf8Async(temp.Home, None, "parcel", "list", "--json", "--project", Project);
        Ran empty = await CoaProcess.RunUtf8Async(temp.Home, None, "parcel", "list", "--json", "--all", "--project", "nothing-here");

        Assert.Empty(ParsedArray(openOnly));
        Assert.Equal("[]", openOnly.Output.TrimEnd('\n'));
        Assert.Empty(ParsedArray(empty));
        Assert.Equal("[]", empty.Output.TrimEnd('\n'));

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task With_json_a_long_title_and_a_multi_line_field_read_back_unchanged()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        using var client = new DaemonClient(temp.Home);
        await RegisterAsync(temp.Home);
        string head = "A [bold] \"quoted\" café ☃ title ";
        string title = string.Concat(Enumerable.Repeat(head, 1000 / head.Length + 1))[..1000];
        string objective = "First line [red]\nsecond line \"é\"";
        ParcelView parcel = await AddAsync(client, title);
        await client.PostAsync<ParcelView>("/parcels/set-field", new ParcelSetFieldRequest(Project, parcel.Id, "objective", FieldValue.OfText(objective)), None);

        Ran listed = await CoaProcess.RunUtf8Async(temp.Home, None, "parcel", "list", "--json", "--project", Project);

        JsonNode only = Assert.Single(ParsedArray(listed)) ?? throw new InvalidOperationException("A null parcel.");
        Assert.Equal(1000, title.Length);
        Assert.Equal(title, only["title"]?.GetValue<string>());
        Assert.Equal(objective, only["fields"]?[0]?["value"]?["text"]?.GetValue<string>());
        Assert.DoesNotContain('\x1b', listed.Output);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task Without_json_it_prints_the_table_or_the_empty_line_as_before()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        using var client = new DaemonClient(temp.Home);
        await RegisterAsync(temp.Home);

        Ran noneOpen = await CoaProcess.RunAsync(temp.Home, None, "parcel", "list", "--project", Project);
        Ran noneAtAll = await CoaProcess.RunAsync(temp.Home, None, "parcel", "list", "--all", "--project", Project);
        ParcelView parcel = await AddAsync(client, "Shown in a table");
        Ran table = await CoaProcess.RunAsync(temp.Home, None, "parcel", "list", "--project", Project);

        Assert.Equal(0, noneOpen.ExitCode);
        Assert.Equal($"No open parcels in {Project}.", noneOpen.Output.Trim());
        Assert.Equal($"No parcels in {Project}.", noneAtAll.Output.Trim());
        Assert.Equal(0, table.ExitCode);
        string squashed = Squashed(table.Output);
        Assert.Contains("Id", squashed, StringComparison.Ordinal);
        Assert.True(
            squashed.IndexOf("Id", StringComparison.Ordinal) < squashed.IndexOf("Type", StringComparison.Ordinal)
            && squashed.IndexOf("Type", StringComparison.Ordinal) < squashed.IndexOf("Stage", StringComparison.Ordinal)
            && squashed.IndexOf("Stage", StringComparison.Ordinal) < squashed.IndexOf("Title", StringComparison.Ordinal)
            && squashed.IndexOf("Title", StringComparison.Ordinal) < squashed.IndexOf("Updated", StringComparison.Ordinal),
            table.Output);
        Assert.Contains(Ids.Short(parcel.Id), table.Output, StringComparison.Ordinal);
        Assert.DoesNotContain(parcel.Id.ToString(), table.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("[", table.Output, StringComparison.Ordinal);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task Help_names_the_json_option_and_what_it_writes()
    {
        using var temp = new TemporaryHome();

        Ran help = await CoaProcess.RunAsync(temp.Home, None, "parcel", "list", "--help");

        Assert.Equal(0, help.ExitCode);
        Assert.Contains("--json", help.Output, StringComparison.Ordinal);
        Assert.Contains("JSONarray", Squashed(help.Output), StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_json_a_refused_listing_exits_non_zero_writing_its_refusal_to_standard_error_alone()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);

        Ran refused = await CoaProcess.RunUtf8Async(temp.Home, None, "parcel", "list", "--json", "--project", "_node");

        Assert.Equal(2, refused.ExitCode);
        Assert.Equal(string.Empty, refused.Output);
        Assert.Contains("_node", refused.Error, StringComparison.Ordinal);

        await daemon.StopAsync(None);
    }

    private static async Task RegisterAsync(NodeHome home)
    {
        Ran registered = await CoaProcess.RunAsync(home, None, "project", "add", Project, "--repo", Repo);
        Assert.True(registered.ExitCode == 0, registered.Output + registered.Error);
    }

    private static Task<ParcelView> AddAsync(DaemonClient client, string title) =>
        client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "task", title, null), None);

    /// <summary>
    /// The run's standard output as the one JSON array it must be: it exited 0 and wrote the array and at most
    /// one line break, with nothing before or after.
    /// </summary>
    private static JsonArray ParsedArray(Ran ran)
    {
        Assert.True(ran.ExitCode == 0, ran.Output + ran.Error);
        string json = ran.Output.EndsWith('\n') ? ran.Output[..^1] : ran.Output;
        Assert.StartsWith("[", json, StringComparison.Ordinal);
        Assert.EndsWith("]", json, StringComparison.Ordinal);
        return JsonNode.Parse(json)?.AsArray() ?? throw new InvalidOperationException("The output parsed as null.");
    }

    /// <summary>The text with every escape sequence and all white space removed, since the table wraps and may colour what it prints.</summary>
    private static string Squashed(string text) => Whitespace().Replace(Escapes().Replace(text, string.Empty), string.Empty);

    [GeneratedRegex(@"\x1b\[[0-9;]*[A-Za-z]")]
    private static partial Regex Escapes();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
