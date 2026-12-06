using System.Text.RegularExpressions;
using Coanda.Cli;
using Coanda.Core;
using Coanda.Core.Parcels;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Tests.Daemon;

namespace Coanda.Tests.Cli;

/// <summary>
/// <c>coa parcel relate</c> records a blocked-by through the daemon's relate route, takes either parcel by its
/// short form, and when the route refuses prints the route's message and exits with a failure.
/// <c>coa parcel show</c> then prints the relation and the parcel's origin.
/// </summary>
public sealed partial class ParcelRelateCommandTests
{
    private const string Project = "related";
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task It_records_a_blocked_by_that_show_prints_and_a_refusal_prints_the_routes_message_and_fails()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        using var client = new DaemonClient(temp.Home);
        ParcelView blocked = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "task", "Blocked", null), None);
        ParcelView blocker = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "task", "Blocker", null), None);

        Ran related = await CoaProcess.RunAsync(
            temp.Home, None, "parcel", "relate", Ids.Short(blocked.Id), "--blocked-by", Ids.Short(blocker.Id), "--project", Project);

        Assert.True(related.ExitCode == 0, related.Output + related.Error);
        Assert.Equal(Squashed($"Recorded that {Ids.Short(blocked.Id)} is blocked by {Ids.Short(blocker.Id)}."), Squashed(related.Output));
        Assert.Equal(
            [new ParcelRelation(RelationKinds.BlockedBy, blocker.Id, null)],
            (await client.GetAsync<ParcelView>($"/parcels/{blocked.Id}?project={Project}", None)).Relations);

        Ran shown = await CoaProcess.RunAsync(temp.Home, None, "parcel", "show", blocked.Id.ToString(), "--project", Project);
        Assert.True(shown.ExitCode == 0, shown.Output + shown.Error);
        Assert.Contains(Squashed($"Relation│blocked-by parcel {blocker.Id}"), Squashed(shown.Output), StringComparison.Ordinal);
        Assert.Contains(Squashed("Origin│none (a person added it)"), Squashed(shown.Output), StringComparison.Ordinal);

        // The same relation again is the decider's to refuse, and the CLI prints its message and fails.
        Ran again = await CoaProcess.RunAsync(
            temp.Home, None, "parcel", "relate", blocked.Id.ToString(), "--blocked-by", blocker.Id.ToString(), "--project", Project);
        Assert.NotEqual(0, again.ExitCode);
        Assert.Equal(
            Squashed($"Parcel {Ids.Short(blocked.Id)} already records a blocked-by relation to parcel {Ids.Short(blocker.Id)}."),
            Squashed(again.Output + again.Error));

        // A full id the project does not hold goes to the route as it is, so the refusal is the route's.
        Guid unheld = Ids.New();
        Ran unknown = await CoaProcess.RunAsync(
            temp.Home, None, "parcel", "relate", blocked.Id.ToString(), "--blocked-by", unheld.ToString(), "--project", Project);
        Assert.NotEqual(0, unknown.ExitCode);
        Assert.Equal(
            Squashed($"No parcel {Ids.Short(unheld)} in project '{Project}' on this node; a relation names a parcel of the same project that this node holds."),
            Squashed(unknown.Output + unknown.Error));
        Assert.Single((await client.GetAsync<ParcelView>($"/parcels/{blocked.Id}?project={Project}", None)).Relations);

        await daemon.StopAsync(None);
    }

    /// <summary>The text with every escape sequence and all white space removed, since the CLI wraps and may colour what it prints.</summary>
    private static string Squashed(string text) => Whitespace().Replace(Escapes().Replace(text, string.Empty), string.Empty);

    [GeneratedRegex(@"\x1b\[[0-9;]*[A-Za-z]")]
    private static partial Regex Escapes();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
