using System.ComponentModel;
using System.Text.Encodings.Web;
using System.Text.Json;
using Coanda.Core;
using Coanda.Core.Parcels;
using Coanda.Daemon;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Parcels;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Coanda.Cli.Commands;

public sealed class ParcelAddSettings : ProjectSettings
{
    [CommandOption("-t|--type <TYPE>")]
    [Description("The parcel's type, one of the types the project holds (coa type list shows them).")]
    public string? Type { get; init; }

    [CommandOption("--title <TITLE>")]
    [Description("What the parcel is, in a line.")]
    public string? Title { get; init; }

    [CommandOption("--stage <STAGE>")]
    [Description("An entry stage of the type; defaults to the type's first entry stage.")]
    public string? Stage { get; init; }
}

public sealed class ParcelAddCommand : AsyncCommand<ParcelAddSettings>
{
    protected override async Task<int> ExecuteAsync(CommandContext context, ParcelAddSettings settings, CancellationToken cancellationToken)
    {
        // Checked before any daemon is contacted, so a missing or blank value never starts one.
        if (string.IsNullOrWhiteSpace(settings.Title))
        {
            throw new DomainException("Give --title the parcel's title, what it is in a line.");
        }

        using var client = new DaemonClient(NodeHome.Resolve());
        string project = settings.ResolveProject();
        if (string.IsNullOrWhiteSpace(settings.Type))
        {
            List<TypeView> types = await client.GetAsync<List<TypeView>>($"/types?project={Uri.EscapeDataString(project)}", cancellationToken);
            throw new DomainException(NoTypeRefusal(project, [.. types.Select(type => type.Name)]));
        }

        var request = new ParcelAddRequest(project, settings.Type, settings.Title, settings.Stage);
        ParcelView parcel = await client.PostAsync<ParcelView>("/parcels", request, cancellationToken);
        AnsiConsole.MarkupLine(Printable.Interpolated($"Created {parcel.Type} parcel {Ids.Short(parcel.Id)} in {parcel.Project} at {parcel.Stage}: {parcel.Title}"));
        return 0;
    }

    /// <summary>
    /// What <c>coa parcel add</c> says when it is given no <c>--type</c>: no type is compiled in as a default,
    /// so it names the types <paramref name="project"/> holds, <paramref name="types"/>, for the person to pick one.
    /// </summary>
    public static string NoTypeRefusal(string project, IReadOnlyList<string> types) =>
        types.Count == 0
            ? $"Name the parcel's type with --type. The project {project} holds no parcel type yet, so no parcel was created."
            : $"Name the parcel's type with --type. The project {project} holds {string.Join(", ", types)}. No parcel was created.";
}

public sealed class ParcelListSettings : ProjectSettings
{
    [CommandOption("--all")]
    [Description("Include closed parcels.")]
    public bool All { get; init; }

    [CommandOption("--json")]
    [Description("Write the parcels as one JSON array, in the loopback API's parcel view with every field's value, and nothing else.")]
    public bool Json { get; init; }
}

public sealed class ParcelListCommand : AsyncCommand<ParcelListSettings>
{
    protected override async Task<int> ExecuteAsync(CommandContext context, ParcelListSettings settings, CancellationToken cancellationToken)
    {
        using var client = new DaemonClient(NodeHome.Resolve());
        string project = settings.ResolveProject();
        List<ParcelView> parcels = await client.GetAsync<List<ParcelView>>($"/parcels?project={Uri.EscapeDataString(project)}", cancellationToken);
        IEnumerable<ParcelView> shown = settings.All ? parcels : parcels.Where(p => p.Resolution is null);
        if (settings.Json)
        {
            await WriteJsonAsync(Console.OpenStandardOutput(), [.. shown], cancellationToken);
            return 0;
        }

        var table = new Table().AddColumns("Id", "Type", "Stage", "Title", "Updated");
        foreach (ParcelView parcel in shown)
        {
            string stage = parcel.Resolution is null ? parcel.Stage : $"{parcel.Stage} ({parcel.Resolution})";
            table.AddRow(
                Ids.Short(parcel.Id),
                Printable.Markup(parcel.Type),
                Printable.Markup(stage),
                Printable.Markup(parcel.Title),
                parcel.UpdatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
        }

        if (table.Rows.Count == 0)
        {
            AnsiConsole.MarkupLine(EmptyLine(project, settings.All));
            return 0;
        }

        AnsiConsole.Write(table);
        return 0;
    }

    /// <summary>
    /// Writes <paramref name="parcels"/> to <paramref name="output"/> as one JSON array and a line break,
    /// in UTF-8 whatever the console's encoding. It writes with the web defaults the loopback API answers
    /// with, so the array is the API's parcel view; non-ASCII text is written as it is rather than escaped.
    /// </summary>
    public static async Task WriteJsonAsync(Stream output, IReadOnlyList<ParcelView> parcels, CancellationToken cancellationToken)
    {
        await JsonSerializer.SerializeAsync(output, parcels, JsonOutput, cancellationToken);
        await output.WriteAsync(LineBreak, cancellationToken);
        await output.FlushAsync(cancellationToken);
    }

    private static readonly JsonSerializerOptions JsonOutput = new(JsonSerializerOptions.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly byte[] LineBreak = "\n"u8.ToArray();

    /// <summary>
    /// The markup line printed when there is no parcel to list: with <paramref name="all"/>, closed parcels
    /// are listed too, so the line says the project holds none rather than that none is open.
    /// </summary>
    public static string EmptyLine(string project, bool all) =>
        all
            ? $"No parcels in {Printable.Markup(project)}."
            : $"No open parcels in {Printable.Markup(project)}.";
}

public class ParcelIdSettings : ProjectSettings
{
    [CommandArgument(0, "<ID>")]
    [Description("The parcel's id or its short form, the last eight characters.")]
    public required string Id { get; init; }
}

public sealed class ParcelShowCommand : AsyncCommand<ParcelIdSettings>
{
    protected override async Task<int> ExecuteAsync(CommandContext context, ParcelIdSettings settings, CancellationToken cancellationToken)
    {
        using var client = new DaemonClient(NodeHome.Resolve());
        string project = settings.ResolveProject();
        ParcelView parcel = await ParcelLookup.FindAsync(client, project, settings.Id, cancellationToken);

        AnsiConsole.Write(ParcelRendering.ShowTable(parcel));
        return 0;
    }
}

public sealed class ParcelMoveSettings : ParcelIdSettings
{
    [CommandArgument(1, "<STAGE>")]
    [Description("The stage to move to; the parcel's type decides whether the move is allowed.")]
    public required string To { get; init; }
}

public sealed class ParcelMoveCommand : AsyncCommand<ParcelMoveSettings>
{
    protected override async Task<int> ExecuteAsync(CommandContext context, ParcelMoveSettings settings, CancellationToken cancellationToken)
    {
        using var client = new DaemonClient(NodeHome.Resolve());
        string project = settings.ResolveProject();
        ParcelView found = await ParcelLookup.FindAsync(client, project, settings.Id, cancellationToken);
        ParcelView parcel = await client.PostAsync<ParcelView>("/parcels/move", new ParcelMoveRequest(project, found.Id, settings.To), cancellationToken);
        AnsiConsole.MarkupLine(Printable.Interpolated($"Moved {Ids.Short(parcel.Id)} from {found.Stage} to {parcel.Stage}."));
        return 0;
    }
}

/// <summary>
/// Moves a parcel onto the version of its type the project holds now, and prints the type with the version it
/// left and the version it keeps, each as <c>type@hash</c>, the form <c>coa parcel show</c> prints; a parcel
/// already at that version is left as it is, and the command says so.
/// </summary>
public sealed class ParcelMigrateCommand : AsyncCommand<ParcelIdSettings>
{
    protected override async Task<int> ExecuteAsync(CommandContext context, ParcelIdSettings settings, CancellationToken cancellationToken)
    {
        using var client = new DaemonClient(NodeHome.Resolve());
        string project = settings.ResolveProject();
        ParcelView found = await ParcelLookup.FindAsync(client, project, settings.Id, cancellationToken);
        ParcelMigrateResult migrated = await client.PostAsync<ParcelMigrateResult>(
            "/parcels/migrate", new ParcelMigrateRequest(project, found.Id), cancellationToken);
        AnsiConsole.MarkupLine(Describe(migrated));
        return 0;
    }

    /// <summary>The migration as one markup line, with the type and its hashes escaped.</summary>
    public static string Describe(ParcelMigrateResult migrated) =>
        migrated.Migrated
            ? Printable.Interpolated($"Migrated {Ids.Short(migrated.Parcel.Id)} from {migrated.Type}@{migrated.FromTypeHash} to {migrated.Type}@{migrated.ToTypeHash}.")
            : Printable.Interpolated($"Parcel {Ids.Short(migrated.Parcel.Id)} already keeps {migrated.Type}@{migrated.ToTypeHash}, the version the project holds now; nothing was recorded.");
}

public sealed class ParcelSetSettings : ParcelIdSettings
{
    [CommandArgument(1, "<FIELD>")]
    [Description("The field to set, one the parcel's type declares; `coa parcel show` lists them.")]
    public required string Field { get; init; }

    [CommandOption("--text <TEXT>")]
    [Description("The value of a text field.")]
    public string? Text { get; init; }

    [CommandOption("--item <ITEM>")]
    [Description("One item of a list field's value; repeat it for each item, in order. The items given replace the field's whole list, so give every item the list should hold.")]
    public string[]? Items { get; init; }

    [CommandOption("--ref <ID>")]
    [Description("The identifier of a reference field's value.")]
    public string? Reference { get; init; }

    [CommandOption("--url <URL>")]
    [Description("The URL of a reference field's value, alongside --ref; optional.")]
    public string? Url { get; init; }

    /// <summary>
    /// The value as given, in whichever shapes the options name. Whether it is the field's kind, and
    /// not empty, is the daemon's to decide, so a value giving no shape or two is sent as it is.
    /// </summary>
    public FieldValue ToValue() => new()
    {
        Text = Text,
        Items = Items is { Length: > 0 } ? Items : null,
        Reference = Reference is null && Url is null ? null : new FieldReference(Reference ?? string.Empty, Url),
    };
}

public sealed class ParcelSetCommand : AsyncCommand<ParcelSetSettings>
{
    protected override async Task<int> ExecuteAsync(CommandContext context, ParcelSetSettings settings, CancellationToken cancellationToken)
    {
        using var client = new DaemonClient(NodeHome.Resolve());
        string project = settings.ResolveProject();
        ParcelView found = await ParcelLookup.FindAsync(client, project, settings.Id, cancellationToken);
        ParcelView parcel = await client.PostAsync<ParcelView>(
            "/parcels/set-field", new ParcelSetFieldRequest(project, found.Id, settings.Field, settings.ToValue()), cancellationToken);
        AnsiConsole.MarkupLine(Printable.Interpolated($"Set {settings.Field} on {Ids.Short(parcel.Id)}."));
        return 0;
    }
}

public sealed class ParcelCloseSettings : ParcelIdSettings
{
    [CommandOption("-r|--resolution <RESOLUTION>")]
    [Description("How it ended: one of the resolutions its type defines, which coa type list shows.")]
    public string? Resolution { get; init; }

    [CommandOption("--reason <REASON>")]
    [Description("Why, in a sentence.")]
    public string? Reason { get; init; }
}

public sealed class ParcelCloseCommand : AsyncCommand<ParcelCloseSettings>
{
    protected override async Task<int> ExecuteAsync(CommandContext context, ParcelCloseSettings settings, CancellationToken cancellationToken)
    {
        // Checked before any daemon is contacted, so a missing or blank value never starts one.
        if (string.IsNullOrWhiteSpace(settings.Resolution))
        {
            throw new DomainException("Give --resolution one of the resolutions the parcel's type defines.");
        }

        if (string.IsNullOrWhiteSpace(settings.Reason))
        {
            throw new DomainException("Give --reason why the parcel closes, in a sentence.");
        }

        using var client = new DaemonClient(NodeHome.Resolve());
        string project = settings.ResolveProject();
        ParcelView found = await ParcelLookup.FindAsync(client, project, settings.Id, cancellationToken);
        ParcelView parcel = await client.PostAsync<ParcelView>(
            "/parcels/close", new ParcelCloseRequest(project, found.Id, settings.Resolution, settings.Reason), cancellationToken);
        AnsiConsole.MarkupLine(Printable.Interpolated($"Closed {Ids.Short(parcel.Id)} as {parcel.Resolution}."));
        return 0;
    }
}

public sealed class ParcelRelateSettings : ParcelIdSettings
{
    [CommandOption("--blocked-by <OTHER>")]
    [Description("The parcel that blocks this one, by its id or its short form: until it closes with a resolution its type lists as releasing, or with any resolution when its type lists none, a flow bound to a stage this parcel enters waits.")]
    public string? BlockedBy { get; init; }
}

/// <summary>
/// Records that one parcel is blocked by another. A full id for the other parcel goes to the daemon as it is,
/// so a parcel the project does not hold is refused there, with the rule's own words; a short form is looked
/// up among the project's parcels first.
/// </summary>
public sealed class ParcelRelateCommand : AsyncCommand<ParcelRelateSettings>
{
    protected override async Task<int> ExecuteAsync(CommandContext context, ParcelRelateSettings settings, CancellationToken cancellationToken)
    {
        // Checked before any daemon is contacted, so a missing or blank value never starts one.
        if (string.IsNullOrWhiteSpace(settings.BlockedBy))
        {
            throw new DomainException("Give --blocked-by the blocking parcel's id or its short form.");
        }

        using var client = new DaemonClient(NodeHome.Resolve());
        string project = settings.ResolveProject();
        ParcelView found = await ParcelLookup.FindAsync(client, project, settings.Id, cancellationToken);
        Guid blocker = Guid.TryParse(settings.BlockedBy, out Guid id)
            ? id
            : (await ParcelLookup.FindAsync(client, project, settings.BlockedBy, cancellationToken)).Id;
        ParcelView parcel = await client.PostAsync<ParcelView>(
            "/parcels/relate", new ParcelRelateRequest(project, found.Id, RelationKinds.BlockedBy, blocker), cancellationToken);
        AnsiConsole.MarkupLine(Printable.Interpolated($"Recorded that {Ids.Short(parcel.Id)} is blocked by {Ids.Short(blocker)}."));
        return 0;
    }
}

/// <summary>
/// Claims a parcel for this node, publishes this node's ledger and fetches its peers', and says where that
/// leaves the claim: 0 when this node holds the parcel, 1 when another node's claim wins or this node's is
/// not yet held. Run again, it records nothing new and publishes and fetches again.
/// </summary>
public sealed class ParcelClaimCommand : AsyncCommand<ParcelIdSettings>
{
    protected override async Task<int> ExecuteAsync(CommandContext context, ParcelIdSettings settings, CancellationToken cancellationToken)
    {
        using var client = new DaemonClient(NodeHome.Resolve());
        string project = settings.ResolveProject();
        ParcelView found = await ParcelLookup.FindAsync(client, project, settings.Id, cancellationToken);
        ParcelClaimResult claimed = await client.PostAsync<ParcelClaimResult>("/parcels/claim", new ParcelClaimRequest(project, found.Id), cancellationToken);
        AnsiConsole.WriteLine(Describe(claimed));
        return claimed.Result == ParcelClaimResult.Held
            ? 0
            : 1;
    }

    /// <summary>The claim's result as one line, with the winner and the reason the daemon sent escaped.</summary>
    public static string Describe(ParcelClaimResult claimed)
    {
        string parcel = Ids.Short(claimed.ParcelId);
        string recorded = claimed.Recorded
            ? $"Recorded this node's claim on parcel {parcel}"
            : $"This node had already claimed parcel {parcel}";
        return Printable.Text(claimed.Result switch
        {
            ParcelClaimResult.Held => $"{recorded}; this node holds it.",
            ParcelClaimResult.Lost => $"Parcel {parcel} is lost to node {claimed.Winner}, whose claim wins it; this node does not hold it.",
            _ => $"{recorded}; it is not yet held: {claimed.Reason}",
        });
    }
}

public sealed class TypeListCommand : AsyncCommand<ProjectSettings>
{
    protected override async Task<int> ExecuteAsync(CommandContext context, ProjectSettings settings, CancellationToken cancellationToken)
    {
        using var client = new DaemonClient(NodeHome.Resolve());
        string project = settings.ResolveProject();
        List<TypeView> types = await client.GetAsync<List<TypeView>>($"/types?project={Uri.EscapeDataString(project)}", cancellationToken);
        var table = new Table().AddColumns(DefinitionRendering.TypeListColumns);
        foreach (TypeView type in types)
        {
            table.AddRow(DefinitionRendering.TypeListRow(type));
        }

        AnsiConsole.Write(table);
        return 0;
    }
}

public sealed class FlowListCommand : AsyncCommand<ProjectSettings>
{
    protected override async Task<int> ExecuteAsync(CommandContext context, ProjectSettings settings, CancellationToken cancellationToken)
    {
        using var client = new DaemonClient(NodeHome.Resolve());
        string project = settings.ResolveProject();
        List<FlowView> flows = await client.GetAsync<List<FlowView>>($"/flows?project={Uri.EscapeDataString(project)}", cancellationToken);
        var table = new Table().AddColumns(DefinitionRendering.FlowListColumns);
        foreach (FlowView flow in flows)
        {
            table.AddRow(DefinitionRendering.FlowListRow(flow));
        }

        AnsiConsole.Write(table);
        return 0;
    }
}

internal static class ParcelLookup
{
    /// <summary>Accepts a full id, the short form (last eight characters), or at least four characters of either end.</summary>
    public static async Task<ParcelView> FindAsync(DaemonClient client, string project, string idOrPrefix, CancellationToken cancellationToken)
    {
        if (Guid.TryParse(idOrPrefix, out Guid id))
        {
            return await client.GetAsync<ParcelView>($"/parcels/{id}?project={Uri.EscapeDataString(project)}", cancellationToken);
        }

        if (idOrPrefix.Length < 4)
        {
            throw new DomainException("Give at least four characters of the parcel id.");
        }

        List<ParcelView> parcels = await client.GetAsync<List<ParcelView>>($"/parcels?project={Uri.EscapeDataString(project)}", cancellationToken);
        List<ParcelView> matches = parcels.Where(p => Ids.Matches(p.Id, idOrPrefix)).ToList();
        return matches switch
        {
            [var one] => one,
            [] => throw new DomainException($"No parcel in '{project}' matches '{idOrPrefix}'."),
            _ => throw new DomainException($"'{idOrPrefix}' matches {matches.Count} parcels in '{project}'; give more characters."),
        };
    }
}
