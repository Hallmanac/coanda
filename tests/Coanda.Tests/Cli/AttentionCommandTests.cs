using Coanda.Cli.Commands;
using Coanda.Cli;
using Coanda.Core;
using Coanda.Daemon;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Attention;
using Coanda.Modules.Software;
using Coanda.Tests.Daemon;
using Coanda.Tests.Daemon.Attention;
using Fisher;

namespace Coanda.Tests.Cli;

/// <summary>
/// <c>coa attention list</c>, run as the built executable against a daemon the test started: every
/// project's paused flow runs with no <c>--project</c>, whatever <c>COANDA_PROJECT</c> or the current
/// directory names, one project's with it, and a sentence when nothing is paused; after them, under a heading of their
/// own, the parcels held because a blocker closed without releasing them; and after those, under a heading of their
/// own, the follows held after a failed start, with a sentence in place of the first table when no flow run is paused.
/// </summary>
public sealed class AttentionCommandTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task The_list_prints_every_projects_paused_flow_runs_unless_project_names_one()
    {
        using var temp = new TemporaryHome();
        AttentionListTests.Seeded seeded;
        await using (IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath, SoftwareDefinitions.All))
        {
            seeded = await AttentionListTests.SeedAsync(store, new AttentionListTests.Clock(), withRunning: false);
        }

        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        string directory = Directory.CreateDirectory(Path.Combine(temp.Home.Path, "alpha")).FullName;

        // With no --project, neither COANDA_PROJECT nor the directory's name narrows it.
        Ran all = await CoaProcess.RunAsync(temp.Home, "alpha", directory, None, "attention", "list");
        Assert.True(all.ExitCode == 0, all.Error);
        Assert.All(AttentionRendering.Columns, column => Assert.Contains(column, all.Output, StringComparison.Ordinal));
        string[] order = [Ids.Short(seeded.Early), Ids.Short(seeded.Middle), Ids.Short(seeded.Late)];
        Assert.Equal(order, order.OrderBy(id => all.Output.IndexOf(id, StringComparison.Ordinal)));
        Assert.All(order, id => Assert.Contains(id, all.Output, StringComparison.Ordinal));
        Assert.Contains("beta", all.Output, StringComparison.Ordinal);
        string early = Assert.Single(all.Output.Split('\n'), line => line.Contains(Ids.Short(seeded.Early), StringComparison.Ordinal));
        foreach (string field in new[] { "alpha", Ids.Short(seeded.EarlyParcel), "Early", "build", "Waiting on the API owner", "Resume it once they answer" })
        {
            Assert.Contains(field, early, StringComparison.Ordinal);
        }

        Ran beta = await CoaProcess.RunAsync(temp.Home, None, "attention", "list", "--project", "beta");
        Assert.True(beta.ExitCode == 0, beta.Error);
        Assert.Contains(Ids.Short(seeded.Middle), beta.Output, StringComparison.Ordinal);
        Assert.DoesNotContain(Ids.Short(seeded.Early), beta.Output, StringComparison.Ordinal);
        Assert.DoesNotContain(Ids.Short(seeded.Late), beta.Output, StringComparison.Ordinal);

        Ran unregistered = await CoaProcess.RunAsync(temp.Home, None, "attention", "list", "--project", "gamma");
        Assert.Equal(2, unregistered.ExitCode);
        Assert.Contains("Project 'gamma' is not registered", unregistered.Output, StringComparison.Ordinal);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task With_nothing_paused_the_list_prints_a_sentence_saying_so()
    {
        using var temp = new TemporaryHome();
        await using (IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath, SoftwareDefinitions.All))
        {
            await RegisteredProjects.AddAsync(store, "alpha", None);
        }

        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);

        Ran all = await CoaProcess.RunAsync(temp.Home, None, "attention", "list");
        Assert.Equal(0, all.ExitCode);
        Assert.Equal("Nothing on this node needs a person.", all.Output.Trim());

        Ran alpha = await CoaProcess.RunAsync(temp.Home, None, "attention", "list", "--project", "alpha");
        Assert.Equal(0, alpha.ExitCode);
        Assert.Equal("Nothing in project 'alpha' needs a person on this node.", alpha.Output.Trim());

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_follow_held_after_a_failed_start_prints_in_a_section_of_its_own_after_the_paused_flow_runs()
    {
        using var temp = new TemporaryHome();
        AttentionListTests.Seeded seeded;
        Guid parcelId;
        Guid followed;
        await using (IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath, SoftwareDefinitions.All))
        {
            var clock = new AttentionListTests.Clock();
            seeded = await AttentionListTests.SeedAsync(store, clock, withRunning: false);
            (parcelId, followed) = await AttentionListTests.HeldFollowAsync(
                store, clock, "alpha", "Held after a failed start", "The seeded failure", new DateTimeOffset(2026, 11, 20, 9, 40, 0, TimeSpan.Zero));
        }

        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, AttentionApiTests.FailingHeldFollow(), None);
        using var client = new DaemonClient(temp.Home);
        await AttentionApiTests.HeldWithDaemonFailureAsync(client);

        Ran all = await CoaProcess.RunAsync(temp.Home, None, "attention", "list");
        Assert.True(all.ExitCode == 0, all.Error);
        int heading = all.Output.IndexOf(AttentionRendering.HeldHeading, StringComparison.Ordinal);
        Assert.True(heading > all.Output.IndexOf(Ids.Short(seeded.Late), StringComparison.Ordinal), "The held follows print after the paused flow runs.");
        Assert.All(AttentionRendering.HeldColumns, column => Assert.Contains(column, all.Output[heading..], StringComparison.Ordinal));
        string row = Assert.Single(all.Output.Split('\n'), line => line.Contains(Ids.Short(parcelId), StringComparison.Ordinal));
        foreach (string field in new[]
        {
            "alpha", "Held after a failed start", AttentionListTests.HeldFlow, Ids.Short(followed), AttentionApiTests.DaemonFailure, HeldFollow.RetrySentence,
        })
        {
            Assert.Contains(field, row, StringComparison.Ordinal);
        }

        // The paused flow runs' table holds no held follow.
        Assert.DoesNotContain(Ids.Short(parcelId), all.Output[..heading], StringComparison.Ordinal);

        Ran alpha = await CoaProcess.RunAsync(temp.Home, None, "attention", "list", "--project", "alpha");
        Assert.True(alpha.ExitCode == 0, alpha.Error);
        Assert.Contains(AttentionRendering.HeldHeading, alpha.Output, StringComparison.Ordinal);
        Assert.Contains(Ids.Short(parcelId), alpha.Output, StringComparison.Ordinal);

        Ran beta = await CoaProcess.RunAsync(temp.Home, None, "attention", "list", "--project", "beta");
        Assert.True(beta.ExitCode == 0, beta.Error);
        Assert.Contains(Ids.Short(seeded.Middle), beta.Output, StringComparison.Ordinal);
        Assert.DoesNotContain(AttentionRendering.HeldHeading, beta.Output, StringComparison.Ordinal);
        Assert.DoesNotContain(Ids.Short(parcelId), beta.Output, StringComparison.Ordinal);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task With_no_flow_run_paused_a_held_follow_prints_after_a_sentence_saying_none_is()
    {
        using var temp = new TemporaryHome();
        Guid parcelId;
        await using (IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath, SoftwareDefinitions.All))
        {
            await RegisteredProjects.AddAsync(store, "alpha", None);
            (parcelId, _) = await AttentionListTests.HeldFollowAsync(
                store, new AttentionListTests.Clock(), "alpha", "Held with nothing paused", "The seeded failure", new DateTimeOffset(2026, 11, 20, 9, 40, 0, TimeSpan.Zero));
        }

        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, AttentionApiTests.FailingHeldFollow(), None);
        using var client = new DaemonClient(temp.Home);
        await AttentionApiTests.HeldWithDaemonFailureAsync(client);

        Ran all = await CoaProcess.RunAsync(temp.Home, None, "attention", "list");
        Assert.True(all.ExitCode == 0, all.Error);
        string[] lines = all.Output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(AttentionRendering.NothingPaused(null), lines[0]);
        Assert.Equal(AttentionRendering.HeldHeading, lines[1]);
        Assert.Contains(lines, line => line.Contains(Ids.Short(parcelId), StringComparison.Ordinal) && line.Contains(AttentionApiTests.DaemonFailure, StringComparison.Ordinal));
        Assert.DoesNotContain("Nothing on this node needs a person.", all.Output, StringComparison.Ordinal);

        Ran alpha = await CoaProcess.RunAsync(temp.Home, None, "attention", "list", "--project", "alpha");
        Assert.True(alpha.ExitCode == 0, alpha.Error);
        string[] alphaLines = alpha.Output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(AttentionRendering.NothingPaused("alpha"), alphaLines[0]);
        Assert.Equal(AttentionRendering.HeldHeading, alphaLines[1]);
        Assert.Contains(Ids.Short(parcelId), alpha.Output, StringComparison.Ordinal);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_held_parcel_prints_in_a_section_of_its_own_with_its_blockers_and_lever_and_alone_after_a_sentence_saying_nothing_is_paused()
    {
        using var temp = new TemporaryHome();
        AttentionListTests.Seeded seeded;
        AttentionListTests.HeldParcelSeed held;
        AttentionListTests.HeldParcelSeed alone;
        await using (IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath, SoftwareDefinitions.All))
        {
            var clock = new AttentionListTests.Clock();
            seeded = await AttentionListTests.SeedAsync(store, clock, withRunning: false);
            held = await AttentionListTests.HeldParcelAsync(store, clock, "alpha", "Held by a blocker", new DateTimeOffset(2026, 11, 20, 9, 40, 0, TimeSpan.Zero));
            await RegisteredProjects.AddAsync(store, "gamma", None);
            alone = await AttentionListTests.HeldParcelAsync(store, clock, "gamma", "Held with nothing paused", new DateTimeOffset(2026, 11, 20, 9, 45, 0, TimeSpan.Zero));
        }

        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);

        Ran all = await CoaProcess.RunAsync(temp.Home, None, "attention", "list");
        Assert.True(all.ExitCode == 0, all.Error);
        int heading = all.Output.IndexOf(AttentionRendering.ParcelHeading, StringComparison.Ordinal);
        Assert.True(heading > all.Output.IndexOf(Ids.Short(seeded.Late), StringComparison.Ordinal), "The held parcels print after the paused flow runs.");
        Assert.All(AttentionRendering.ParcelColumns, column => Assert.Contains(column, all.Output[heading..], StringComparison.Ordinal));
        Assert.DoesNotContain(Ids.Short(held.ParcelId), all.Output[..heading], StringComparison.Ordinal);
        Assert.DoesNotContain(AttentionRendering.HeldHeading, all.Output, StringComparison.Ordinal);
        string row = Assert.Single(all.Output.Split('\n'), line => line.Contains(Ids.Short(held.ParcelId), StringComparison.Ordinal));
        foreach (string field in new[]
        {
            "alpha", "Held by a blocker", "build",
            $"{Ids.Short(held.Abandoned)} is closed as 'abandoned', which its type 'task' does not list as releasing",
            $"{Ids.Short(held.Unheld)} is closed as 'completed' under type version {AttentionListTests.UnheldTypeHash}, which this node does not hold",
            Ids.Short(held.Open),
            $"coa flow start build --parcel {Ids.Short(held.ParcelId)} --project alpha",
            "or close the parcel",
        })
        {
            Assert.Contains(field, row, StringComparison.Ordinal);
        }

        Ran alpha = await CoaProcess.RunAsync(temp.Home, None, "attention", "list", "--project", "alpha");
        Assert.True(alpha.ExitCode == 0, alpha.Error);
        Assert.Contains(Ids.Short(held.ParcelId), alpha.Output, StringComparison.Ordinal);
        Assert.DoesNotContain(Ids.Short(alone.ParcelId), alpha.Output, StringComparison.Ordinal);

        Ran beta = await CoaProcess.RunAsync(temp.Home, None, "attention", "list", "--project", "beta");
        Assert.True(beta.ExitCode == 0, beta.Error);
        Assert.DoesNotContain(AttentionRendering.ParcelHeading, beta.Output, StringComparison.Ordinal);

        // A held parcel is listed even when nothing else needs a person.
        Ran gamma = await CoaProcess.RunAsync(temp.Home, None, "attention", "list", "--project", "gamma");
        Assert.True(gamma.ExitCode == 0, gamma.Error);
        string[] lines = gamma.Output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(AttentionRendering.NothingPaused("gamma"), lines[0]);
        Assert.Equal(AttentionRendering.ParcelHeading, lines[1]);
        Assert.Contains(lines, line => line.Contains(Ids.Short(alone.ParcelId), StringComparison.Ordinal) && line.Contains("Held with nothing paused", StringComparison.Ordinal));

        await daemon.StopAsync(None);
    }

    [Fact]
    public void A_held_parcels_row_carries_every_field_escaped_and_a_held_entry_of_another_kind_has_none()
    {
        Guid blocker = Guid.Parse("0192a3b4-0000-7000-8000-00000000b001");
        Guid open = Guid.Parse("0192a3b4-0000-7000-8000-00000000b002");
        var parcel = new HeldParcelView(
            "build\u001B[2J",
            "build",
            [new HeldBlockerView(blocker, "abandoned", "abc", true, "Closed \u001B]0;owned\u0007 as abandoned")],
            [open],
            "Held",
            "Start it by hand, or close the parcel.",
            new DateTimeOffset(2026, 11, 20, 9, 10, 0, TimeSpan.Zero));
        var entry = new HeldView(HeldView.ParcelKind, "alpha", Guid.Parse("0192a3b4-0000-7000-8000-00000000ef01"), "A [bracketed] title", null, parcel);

        string[]? row = AttentionRendering.ParcelRow(entry);

        Assert.NotNull(row);
        Assert.Equal(AttentionRendering.ParcelColumns.Length, row.Length);
        Assert.Equal(
            ["alpha", Ids.Short(entry.ParcelId), "A [bracketed] title", @"build\u001B[2J", "build", @"Closed \u001B]0;owned\u0007 as abandoned", Ids.Short(open), "Start it by hand, or close the parcel."],
            row[..8]);
        Assert.All(row, cell => Assert.DoesNotContain(cell, PrintableTests.IsControl));
        Assert.Equal("none", AttentionRendering.ParcelRow(entry with { Parcel = parcel with { StillOpen = [] } })?[6]);
        Assert.Equal("Held", AttentionRendering.ParcelRow(entry with { Parcel = parcel with { NotReleasing = [] } })?[5]);
        Assert.Null(AttentionRendering.HeldRow(entry));
        Assert.Null(AttentionRendering.ParcelRow(entry with { Kind = HeldView.FollowKind, Parcel = null }));
    }

    [Fact]
    public void A_held_follows_row_carries_every_field_escaped_and_a_held_entry_of_another_kind_has_none()
    {
        var follow = new HeldFollowView(
            "review", Guid.Parse("0192a3b4-0000-7000-8000-00000000abcd"), "Failed \u001B[2J here", new DateTimeOffset(2026, 11, 20, 9, 10, 0, TimeSpan.Zero), "Tried again later.");
        var entry = new HeldView(HeldView.FollowKind, "alpha", Guid.Parse("0192a3b4-0000-7000-8000-00000000ef01"), "A [bracketed] title", follow);

        string[]? row = AttentionRendering.HeldRow(entry);

        Assert.NotNull(row);
        Assert.Equal(AttentionRendering.HeldColumns.Length, row.Length);
        Assert.Equal(["alpha", Ids.Short(entry.ParcelId), "A [bracketed] title", "review", Ids.Short(follow.FollowedFlowRunId), @"Failed \u001B[2J here"], row[..6]);
        Assert.Equal("Tried again later.", row[7]);
        Assert.All(row, cell => Assert.DoesNotContain(cell, PrintableTests.IsControl));
        Assert.Null(AttentionRendering.HeldRow(entry with { Kind = HeldView.ParcelKind, Follow = null }));
        Assert.Equal("/attention/held", AttentionRendering.HeldPathFor(null));
        Assert.Equal("/attention/held?project=a%20b", AttentionRendering.HeldPathFor("a b"));
    }

    [Fact]
    public void A_row_carries_every_field_as_given_and_the_path_names_a_project_only_when_one_is_given()
    {
        Guid flowRun = Guid.Parse("0192a3b4-0000-7000-8000-00000000abcd");
        var entry = new AttentionView(
            "alpha", flowRun, Guid.Parse("0192a3b4-0000-7000-8000-00000000ef01"),
            "A [bracketed] title", "build", "review", "Waiting on [someone]", "coa flow-run resume", new DateTimeOffset(2026, 11, 20, 9, 10, 0, TimeSpan.Zero));

        string[] row = AttentionRendering.Row(entry);

        Assert.Equal(AttentionRendering.Columns.Length, row.Length);
        Assert.Equal(["alpha", Ids.Short(flowRun), Ids.Short(entry.ParcelId), "A [bracketed] title", "build", "review", "Waiting on [someone]", "coa flow-run resume"], row[..8]);
        Assert.Equal("/attention", AttentionRendering.PathFor(null));
        Assert.Equal("/attention?project=a%20b", AttentionRendering.PathFor("a b"));
    }

    [Fact]
    public void A_pause_reason_holding_an_escape_sequence_prints_as_escaped_text()
    {
        var entry = new AttentionView(
            "alpha", Guid.Parse("0192a3b4-0000-7000-8000-00000000abcd"), Guid.Parse("0192a3b4-0000-7000-8000-00000000ef01"),
            "A [bracketed] title", "build", "review", "Waiting \u001B[2J\u001B]0;owned\u0007 on [someone]", "coa flow-run resume",
            new DateTimeOffset(2026, 11, 20, 9, 10, 0, TimeSpan.Zero));

        string[] row = AttentionRendering.Row(entry);

        Assert.Equal(@"Waiting \u001B[2J\u001B]0;owned\u0007 on [someone]", row[6]);
        Assert.Equal("A [bracketed] title", row[3]);
        Assert.All(row, cell => Assert.DoesNotContain(cell, PrintableTests.IsControl));
    }
}
