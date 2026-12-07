using System.ComponentModel;
using Coanda.Daemon;
using Coanda.Daemon.Api.Endpoints;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Coanda.Cli.Commands;

/// <summary>
/// The settings of <c>coa attention list</c>. Its project option has no default: with none given it lists
/// every project the node holds, rather than narrowing to <c>COANDA_PROJECT</c> or the current directory's
/// name as <see cref="ProjectSettings"/> does.
/// </summary>
public sealed class AttentionListSettings : CommandSettings
{
    [CommandOption("-p|--project <NAME>")]
    [Description("The one project to list. With none given, every project the node holds is listed.")]
    public string? Project { get; init; }
}

public sealed class AttentionListCommand : AsyncCommand<AttentionListSettings>
{
    protected override async Task<int> ExecuteAsync(CommandContext context, AttentionListSettings settings, CancellationToken cancellationToken)
    {
        using var client = new DaemonClient(NodeHome.Resolve());
        List<AttentionView> paused = await client.GetAsync<List<AttentionView>>(AttentionRendering.PathFor(settings.Project), cancellationToken);
        List<HeldView> held = await client.GetAsync<List<HeldView>>(AttentionRendering.HeldPathFor(settings.Project), cancellationToken);
        List<string[]> parcelRows = [.. held.Select(AttentionRendering.ParcelRow).OfType<string[]>()];
        List<string[]> heldRows = [.. held.Select(AttentionRendering.HeldRow).OfType<string[]>()];

        if (paused.Count == 0 && parcelRows.Count == 0 && heldRows.Count == 0)
        {
            AnsiConsole.WriteLine(AttentionRendering.Nothing(settings.Project));
            return 0;
        }

        // Written to a terminal, each table fits its width. Written anywhere else, there is no width to fit, so
        // no row is wrapped at the 80 columns the console would otherwise assume.
        if (Console.IsOutputRedirected)
        {
            AnsiConsole.Profile.Width = Math.Max(AnsiConsole.Profile.Width, AttentionRendering.UnwrappedWidth);
        }

        if (paused.Count == 0)
        {
            AnsiConsole.WriteLine(AttentionRendering.NothingPaused(settings.Project));
        }
        else
        {
            AnsiConsole.Write(TableOf(AttentionRendering.Columns, paused.Select(AttentionRendering.Row)));
        }

        if (parcelRows.Count > 0)
        {
            AnsiConsole.WriteLine();
            AnsiConsole.WriteLine(AttentionRendering.ParcelHeading);
            AnsiConsole.Write(TableOf(AttentionRendering.ParcelColumns, parcelRows));
        }

        if (heldRows.Count > 0)
        {
            AnsiConsole.WriteLine();
            AnsiConsole.WriteLine(AttentionRendering.HeldHeading);
            AnsiConsole.Write(TableOf(AttentionRendering.HeldColumns, heldRows));
        }

        return 0;
    }

    /// <summary>
    /// A table of <paramref name="rows"/> under <paramref name="columns"/>, whose ids, names, and times keep to one
    /// line each, so a narrow terminal wraps only the free text.
    /// </summary>
    private static Table TableOf(IEnumerable<string> columns, IEnumerable<string[]> rows)
    {
        var table = new Table().Border(TableBorder.Simple);
        foreach (string column in columns)
        {
            var added = new TableColumn(column);
            table.AddColumn(AttentionRendering.Wraps(column) ? added : added.NoWrap());
        }

        foreach (string[] row in rows)
        {
            table.AddRow([.. row.Select(Markup.Escape)]);
        }

        return table;
    }
}
