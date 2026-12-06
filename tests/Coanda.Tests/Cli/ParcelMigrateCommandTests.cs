using System.Text.RegularExpressions;
using Coanda.Cli;
using Coanda.Core;
using Coanda.Core.Types;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Tests.Daemon;
using Coanda.Tests.Daemon.FlowRuns;

namespace Coanda.Tests.Cli;

/// <summary>
/// <c>coa parcel migrate</c> moves a parcel onto the version of its type the project holds now and prints the type with
/// the version it left and the version it keeps, in the <c>type@hash</c> form <c>coa parcel show</c> prints; run again
/// it says the parcel already keeps that version, and a refusal prints the route's message and fails.
/// </summary>
public sealed partial class ParcelMigrateCommandTests
{
    private const string Project = "migrating";
    private static readonly CancellationToken None = CancellationToken.None;

    private static readonly ParcelType Earlier = new()
    {
        Name = "chore",
        Stages = ["todo", "doing", "paused", "closed"],
        EntryStages = ["todo"],
        TerminalStage = "closed",
        Resolutions = ["completed"],
        PausedStage = "paused",
        Moves = new Dictionary<string, IReadOnlyList<string>> { ["todo"] = ["doing"] },
    };

    [Fact]
    public async Task It_prints_both_versions_then_shows_the_new_one_and_says_so_when_the_parcel_already_keeps_it()
    {
        ParcelType later = Earlier with { Resolutions = ["completed", "dropped"] };
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await Publishing.TypeAsync(daemon, Project, Earlier);
        using var client = new DaemonClient(temp.Home);
        ParcelView parcel = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, Earlier.Name, "Migrate me", null), None);
        await Publishing.TypeAsync(daemon, Project, later);

        Ran migrated = await CoaProcess.RunAsync(temp.Home, None, "parcel", "migrate", Ids.Short(parcel.Id), "--project", Project);

        Assert.True(migrated.ExitCode == 0, migrated.Output + migrated.Error);
        Assert.Equal(Squashed($"Migrated {Ids.Short(parcel.Id)} from chore@{Earlier.Hash} to chore@{later.Hash}."), Squashed(migrated.Output));
        Ran shown = await CoaProcess.RunAsync(temp.Home, None, "parcel", "show", parcel.Id.ToString(), "--project", Project);
        Assert.Contains(Squashed($"Type│chore@{later.Hash}"), Squashed(shown.Output), StringComparison.Ordinal);

        Ran again = await CoaProcess.RunAsync(temp.Home, None, "parcel", "migrate", parcel.Id.ToString(), "--project", Project);
        Assert.True(again.ExitCode == 0, again.Output + again.Error);
        Assert.Equal(
            Squashed($"Parcel {Ids.Short(parcel.Id)} already keeps chore@{later.Hash}, the version the project holds now; nothing was recorded."),
            Squashed(again.Output));

        await client.PostAsync<ParcelView>("/parcels/close", new ParcelCloseRequest(Project, parcel.Id, "dropped", "Not needed."), None);
        Ran closed = await CoaProcess.RunAsync(temp.Home, None, "parcel", "migrate", parcel.Id.ToString(), "--project", Project);
        Assert.NotEqual(0, closed.ExitCode);
        Assert.Equal(
            Squashed($"Parcel {Ids.Short(parcel.Id)} is closed (dropped); a closed parcel keeps the version of its type it closed under, and nothing migrates it."),
            Squashed(closed.Output + closed.Error));

        await daemon.StopAsync(None);
    }

    /// <summary>The text with every escape sequence and all white space removed, since the CLI wraps and may colour what it prints.</summary>
    private static string Squashed(string text) => Whitespace().Replace(Escapes().Replace(text, string.Empty), string.Empty);

    [GeneratedRegex(@"\x1b\[[0-9;]*[A-Za-z]")]
    private static partial Regex Escapes();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
