using System.Text.Json;
using Coanda.Cli;
using Coanda.Core;
using Coanda.Core.FlowRuns.Events;
using Coanda.Core.Parcels;
using Coanda.Core.Parcels.Events;
using Coanda.Core.Registry;
using Coanda.Daemon;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.FlowRuns;
using Coanda.Daemon.Store;
using Coanda.Daemon.SystemSteps;
using Coanda.Daemon.Transport;
using Coanda.Daemon.Triggers;
using Coanda.Tests.Daemon.FlowRuns;
using Fisher;
using JasperFx.Events;
using Microsoft.Extensions.DependencyInjection;
using static Coanda.Tests.Daemon.Triggers.DerivedWaiting;
using static Coanda.Tests.Daemon.Triggers.TriggerFiring;

namespace Coanda.Tests.Daemon.Triggers;

/// <summary>
/// A flow run its own wait-for-derived-parcels step paused resumes when the trigger loop reads the close of the last of
/// the step's parcels still open, recorded on this node or imported, or reads the step's own pause after every one of them
/// closed. Both resumes go ahead on a parcel this node holds and on an unclaimed one whichever node recorded the close,
/// wait while this node's own claim is not yet held, and never happen where another node's claim wins. The resumer names
/// the dispatch of the step's own pause, and on that visit the step answers done.
/// </summary>
public sealed class DerivedParcelsResumeTests
{
    [Theory]
    [InlineData(Standing.Held, false, true)]
    [InlineData(Standing.Held, true, true)]
    [InlineData(Standing.Unclaimed, false, true)]
    [InlineData(Standing.Unclaimed, true, true)]
    public async Task The_close_of_the_last_open_child_resumes_the_wait_where_the_claims_let_this_node(Standing standing, bool imported, bool resumes)
    {
        using var temp = new TemporaryHome();
        Waiting waiting = null!;
        await SeedAsync(temp, async seeded =>
        {
            await FlowAsync(seeded.Store, Fan);
            Guid parcelId = await TaskAsync(seeded.Store, "Fanned out");
            waiting = await WaitingAsync(seeded, parcelId, 2);
            await CloseAsync(seeded.Store, waiting.Children[0], imported);
            await seeded.StandAsync(parcelId, standing);
            await MarkAsync(seeded.Store, "Marker");
        });

        // A close that leaves another child open resumes nothing.
        await SettleAsync(temp, "Marker");
        await using (IDocumentStore stopped = StoreConfiguration.Open(temp.Home.DatabasePath))
        {
            Assert.Empty(await ResumesAsync(stopped, waiting.FlowRun));
            await CloseAsync(stopped, waiting.Children[1], imported);
            await MarkAsync(stopped, "Marker again");
        }

        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        using var client = new DaemonClient(temp.Home);
        IDocumentStore store = daemon.Services.GetRequiredService<IDocumentStore>();
        await ParcelTitledAsync(client, "Marker again");

        if (resumes)
        {
            FlowRunView shown = await AtApproveAsync(client, waiting.FlowRun);
            AssertResumedBy(waiting, Assert.Single(await ResumesAsync(store, waiting.FlowRun)));
            JsonElement result = shown.Steps.Last(s => s.Step == "wait").Result ?? throw new InvalidOperationException("The wait recorded no result.");
            Assert.Equal(WaitForDerivedParcelsSystemStep.Alike, result.GetProperty(WaitForDerivedParcelsSystemStep.SettledMember).GetString());
        }
        else
        {
            Assert.Empty(await ResumesAsync(store, waiting.FlowRun));
        }

        await daemon.StopAsync(None);
    }

    [Theory]
    [InlineData(Standing.Held, false, true)]
    [InlineData(Standing.Held, true, true)]
    [InlineData(Standing.Unclaimed, false, true)]
    [InlineData(Standing.Unclaimed, true, true)]
    // A claim lost before the daemon starts also has its flow run stopped by the start's yield; the close path's test
    // below loses the claim while the daemon runs, so there the claims alone refuse the resume.
    [InlineData(Standing.Lost, false, false)]
    [InlineData(Standing.Lost, true, false)]
    public async Task A_last_close_between_the_steps_check_and_its_pause_resumes_the_wait_once_the_pause_is_read(Standing standing, bool imported, bool resumes)
    {
        using var temp = new TemporaryHome();
        Waiting waiting = null!;
        await SeedAsync(temp, async seeded =>
        {
            await FlowAsync(seeded.Store, Fan);
            Guid parcelId = await TaskAsync(seeded.Store, "Raced");

            // The step found the child open; it closed before the step's pause was recorded.
            waiting = await WaitingAsync(seeded, parcelId, 1, children => CloseAsync(seeded.Store, children[0], imported));
            await seeded.StandAsync(parcelId, standing);
            await MarkAsync(seeded.Store, "Marker");
        });

        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        using var client = new DaemonClient(temp.Home);
        IDocumentStore store = daemon.Services.GetRequiredService<IDocumentStore>();
        await ParcelTitledAsync(client, "Marker");

        if (resumes)
        {
            await AtApproveAsync(client, waiting.FlowRun);
            AssertResumedBy(waiting, Assert.Single(await ResumesAsync(store, waiting.FlowRun)));
        }
        else
        {
            Assert.Empty(await ResumesAsync(store, waiting.FlowRun));
        }

        await daemon.StopAsync(None);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_last_close_resumes_nothing_once_another_nodes_claim_wins_the_waiting_parcel(bool imported)
    {
        using var temp = new TemporaryHome();
        Waiting waiting = null!;
        Guid parcelId = Guid.Empty;
        await SeedAsync(temp, async seeded =>
        {
            await FlowAsync(seeded.Store, Fan);
            parcelId = await TaskAsync(seeded.Store, "Lost while waiting");
            waiting = await WaitingAsync(seeded, parcelId, 1);
            await MarkAsync(seeded.Store, "Marker");
        });

        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        using var client = new DaemonClient(temp.Home);
        IDocumentStore store = daemon.Services.GetRequiredService<IDocumentStore>();
        await ParcelTitledAsync(client, "Marker");

        // The claim is lost while the daemon runs, so no start's or import's yield stops the flow run first.
        await new Seeded(store, await NodeIdentity.EnsureAsync(temp.Home, None)).LoseAsync(parcelId);
        await CloseAsync(store, waiting.Children[0], imported);
        await MarkAsync(store, "Marker again");
        await ParcelTitledAsync(client, "Marker again");

        Assert.Empty(await ResumesAsync(store, waiting.FlowRun));
        FlowRunView shown = await FlowRunDriver.ShowAsync(client, Project, waiting.FlowRun);
        Assert.Equal(("paused", "wait"), (shown.Status, shown.CurrentStep));
        await daemon.StopAsync(None);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task A_resume_held_back_while_this_nodes_claim_is_not_yet_held_happens_once_it_is(bool onPause, bool imported)
    {
        using var temp = new TemporaryHome();
        Waiting waiting = null!;
        Guid parcelId = Guid.Empty;
        long through = 0;
        await SeedAsync(temp, async seeded =>
        {
            await FlowAsync(seeded.Store, Fan);
            parcelId = await TaskAsync(seeded.Store, "Claimed, not yet held");
            waiting = onPause
                ? await WaitingAsync(seeded, parcelId, 1, children => CloseAsync(seeded.Store, children[0], imported))
                : await WaitingAsync(seeded, parcelId, 1);
            through = await seeded.ClaimAsync(parcelId, fetched: false);
            await MarkAsync(seeded.Store, "Marker");
        });

        if (!onPause)
        {
            await SettleAsync(temp, "Marker");
            await using IDocumentStore stopped = StoreConfiguration.Open(temp.Home.DatabasePath);
            await CloseAsync(stopped, waiting.Children[0], imported);
            await MarkAsync(stopped, "Marker again");
        }

        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        using var client = new DaemonClient(temp.Home);
        IDocumentStore store = daemon.Services.GetRequiredService<IDocumentStore>();
        await ParcelTitledAsync(client, onPause ? "Marker" : "Marker again");
        Assert.Empty(await ResumesAsync(store, waiting.FlowRun));
        Assert.Equal("wait", (await FlowRunDriver.ShowAsync(client, Project, waiting.FlowRun)).CurrentStep);

        // A fetch after the push holds the parcel, and the entry held back resumes the wait.
        await LedgerProgress.AdvanceAsync(store, Project, LedgerProgress.FetchedId, through, None);
        await FlowRunDriver.UntilAsync(
            async () =>
            {
                await using IQuerySession session = store.QuerySession(Project);
                return await session.LoadAsync<HeldBackEntries>(parcelId, None) is null;
            },
            "the held back entry is cleared");
        await AtApproveAsync(client, waiting.FlowRun);
        AssertResumedBy(waiting, Assert.Single(await ResumesAsync(store, waiting.FlowRun)));
        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_close_held_back_on_the_waiting_parcels_claim_handles_only_the_wait_again_and_not_the_entries_it_blocks()
    {
        using var temp = new TemporaryHome();
        Waiting waiting = null!;
        Guid parcelId = Guid.Empty;
        Guid blocked = Guid.Empty;
        long through = 0;
        await SeedAsync(temp, async seeded =>
        {
            await FlowAsync(seeded.Store, Fan);
            parcelId = await TaskAsync(seeded.Store, "Claimed, not yet held");
            waiting = await WaitingAsync(seeded, parcelId, 1);
            through = await seeded.ClaimAsync(parcelId, fetched: false);

            // An unclaimed task blocked by the child and by a task that stays open waits at its entry into build, and the
            // child's close handles that entry again, which still waits.
            Guid open = await TaskAsync(seeded.Store, "Stays open");
            blocked = await TaskAsync(seeded.Store, "Blocked by the child");
            await seeded.Parcels.BriefAsync(Principal.LocalOwner, Project, blocked, cancellationToken: None);
            await seeded.Parcels.RelateAsync(Principal.LocalOwner, Project, blocked, RelationKinds.BlockedBy, waiting.Children[0], null, None);
            await seeded.Parcels.RelateAsync(Principal.LocalOwner, Project, blocked, RelationKinds.BlockedBy, open, null, None);
            await seeded.Parcels.MoveAsync(Principal.LocalOwner, Project, blocked, "build", None);
            await CloseAsync(seeded.Store, waiting.Children[0], imported: false);
            await MarkAsync(seeded.Store, "Marker");
        });

        var logs = new RecordingLogger();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { LoggerProvider = logs }, None);
        using var client = new DaemonClient(temp.Home);
        IDocumentStore store = daemon.Services.GetRequiredService<IDocumentStore>();
        await ParcelTitledAsync(client, "Marker");
        Assert.Empty(await ResumesAsync(store, waiting.FlowRun));
        Assert.Equal(2, EntryHandlings(logs, blocked));

        // A fetch after the push holds the waiting parcel, and the close held back on it resumes the wait and nothing else.
        await LedgerProgress.AdvanceAsync(store, Project, LedgerProgress.FetchedId, through, None);
        await FlowRunDriver.UntilAsync(
            async () =>
            {
                await using IQuerySession session = store.QuerySession(Project);
                return await session.LoadAsync<HeldBackEntries>(parcelId, None) is null;
            },
            "the held back entry is cleared");
        await AtApproveAsync(client, waiting.FlowRun);
        AssertResumedBy(waiting, Assert.Single(await ResumesAsync(store, waiting.FlowRun)));
        Assert.Equal(2, EntryHandlings(logs, blocked));
        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_close_the_wait_does_not_end_and_a_pause_that_is_not_the_steps_own_resume_nothing_and_write_nothing()
    {
        using var temp = new TemporaryHome();
        Dictionary<string, Guid> flowRuns = [];
        Dictionary<string, long> versions = [];
        await SeedAsync(temp, async seeded =>
        {
            await FlowAsync(seeded.Store, Fan);

            // One child closes and another stays open.
            Waiting partly = await WaitingAsync(seeded, await TaskAsync(seeded.Store, "One of two closed"), 2);
            await CloseAsync(seeded.Store, partly.Children[0], imported: false);
            flowRuns["another child open"] = partly.FlowRun;

            // A parcel derived from the flow run's parcel by other means, as a trigger on attention derives one, is not waited on.
            Guid parcel = await TaskAsync(seeded.Store, "A bystander closed");
            Waiting bystanding = await WaitingAsync(seeded, parcel, 1);
            Guid bystander = (await seeded.Parcels.AddAsync(
                Principal.LocalOwner, Project, "task", "Bystander", null, null, new DerivedFrom(parcel, bystanding.FlowRun), None)).Id;
            await CloseAsync(seeded.Store, bystander, imported: false);
            flowRuns["a parcel not waited on"] = bystanding.FlowRun;

            // A person paused the flow run while the wait step's dispatch held no outcome; its child closed after.
            Guid personal = await TaskAsync(seeded.Store, "A person's pause");
            Guid personalRun = (await seeded.FlowRuns.StartAsync(Principal.LocalOwner, Project, personal, Fan.Name, None)).Id;
            IReadOnlyList<Guid> personalChildren = await DeriveAsync(seeded, personalRun, personal, 1);
            await DispatchWaitAsync(seeded, personalRun);
            await seeded.FlowRuns.PauseAsync(Principal.LocalOwner, Project, personalRun, "Held for a look.", "Resume when ready.", None);
            await CloseAsync(seeded.Store, personalChildren[0], imported: false);
            flowRuns["a person's pause"] = personalRun;

            // The step's dispatch failed, which pauses with no dispatch; its child closed after.
            Guid failing = await TaskAsync(seeded.Store, "A failed dispatch");
            Guid failingRun = (await seeded.FlowRuns.StartAsync(Principal.LocalOwner, Project, failing, Fan.Name, None)).Id;
            IReadOnlyList<Guid> failingChildren = await DeriveAsync(seeded, failingRun, failing, 1);
            await DispatchWaitAsync(seeded, failingRun);
            await seeded.FlowRuns.PauseAsync(
                FlowRunAdvancer.PrincipalFor(failingRun), Project, failingRun, "Step 'wait' could not complete the system step.", FlowRunLevers.PerformAgain("wait"), None);
            await CloseAsync(seeded.Store, failingChildren[0], imported: false);
            flowRuns["a failed dispatch"] = failingRun;

            // Another node started the flow run.
            Guid elsewhere = await TaskAsync(seeded.Store, "Started elsewhere");
            Waiting remote = await WaitingAsync(seeded, elsewhere, 1);
            await ImportAsync(seeded.Store, remote.FlowRun);
            await CloseAsync(seeded.Store, remote.Children[0], imported: false);
            flowRuns["started on another node"] = remote.FlowRun;

            foreach ((string why, Guid flowRun) in flowRuns)
            {
                versions[why] = await VersionAsync(seeded.Store, flowRun);
            }

            await MarkAsync(seeded.Store, "Marker");
        });

        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        using var client = new DaemonClient(temp.Home);
        IDocumentStore store = daemon.Services.GetRequiredService<IDocumentStore>();
        await ParcelTitledAsync(client, "Marker");

        foreach ((string why, Guid flowRun) in flowRuns)
        {
            FlowRunView shown = await FlowRunDriver.ShowAsync(client, Project, flowRun);
            Assert.True(shown is { Status: "paused", CurrentStep: "wait" }, $"{why}: {shown.Status} at {shown.CurrentStep}");
            Assert.True(versions[why] == await VersionAsync(store, flowRun), $"{why}: the flow run was written to");
        }

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_close_handled_again_after_a_stop_before_its_position_was_written_resumes_nothing_again()
    {
        using var temp = new TemporaryHome();
        Waiting waiting = null!;
        await SeedAsync(temp, async seeded =>
        {
            await FlowAsync(seeded.Store, Fan);
            waiting = await WaitingAsync(seeded, await TaskAsync(seeded.Store, "Fanned out"), 1);
            await MarkAsync(seeded.Store, "Marker");
        });

        await SettleAsync(temp, "Marker");
        await using (IDocumentStore stopped = StoreConfiguration.Open(temp.Home.DatabasePath))
        {
            await CloseAsync(stopped, waiting.Children[0], imported: false);
            await MarkAsync(stopped, "Marker again");
        }

        long closedAt;
        await using (RunningDaemon first = await Daemons.StartAsync(temp.Home, None))
        {
            using var client = new DaemonClient(temp.Home);
            await ParcelTitledAsync(client, "Marker again");
            await AtApproveAsync(client, waiting.FlowRun);
            await using IQuerySession read = first.Services.GetRequiredService<IDocumentStore>().QuerySession(Project);
            closedAt = (await read.Events.FetchStreamAsync(waiting.Children[0], token: None)).Last(e => e.Data is ParcelClosed).Sequence;
            await first.StopAsync(None);
        }

        // The position goes back to just before the close, as a stop between handling it and writing the position leaves it.
        await using (IDocumentStore stopped = StoreConfiguration.Open(temp.Home.DatabasePath))
        {
            await using IDocumentSession node = stopped.LightweightSession(Tenants.Node);
            node.Store(new TriggerPosition { Sequence = closedAt - 1 });
            await node.SaveChangesAsync(None);
        }

        await using RunningDaemon second = await Daemons.StartAsync(temp.Home, None);
        using var again = new DaemonClient(temp.Home);
        IDocumentStore store = second.Services.GetRequiredService<IDocumentStore>();
        await MarkAsync(store, "Marker once more");
        await ParcelTitledAsync(again, "Marker once more");

        AssertResumedBy(waiting, Assert.Single(await ResumesAsync(store, waiting.FlowRun)));
        FlowRunView shown = await FlowRunDriver.ShowAsync(again, Project, waiting.FlowRun);
        Assert.Equal(("paused", "approve"), (shown.Status, shown.CurrentStep));
        await second.StopAsync(None);
    }

    private static void AssertResumedBy(Waiting waiting, FlowRunResumed resumed)
    {
        Assert.Equal(DerivedParcelsWait.ResumerFor(waiting.Dispatch).Id, resumed.ResumedBy);
        Assert.Equal($"wait-for-derived-parcels:{waiting.Dispatch}", resumed.ResumedBy);
        Assert.Null(resumed.Answer);
    }

    /// <summary>How often the loop handled the parcel's entry into build and kept it waiting on a blocker not yet released.</summary>
    private static int EntryHandlings(RecordingLogger logs, Guid parcelId) =>
        logs.Entries.Count(e => e.Message.Contains($"Parcel {Ids.Short(parcelId)} in project {Project} entered 'build'", StringComparison.Ordinal)
            && e.Message.Contains("have not released it", StringComparison.Ordinal));

    /// <summary>Runs a daemon on the home until the loop has read the marker titled <paramref name="marker"/>, and stops it.</summary>
    private static async Task SettleAsync(TemporaryHome temp, string marker)
    {
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        using var client = new DaemonClient(temp.Home);
        await ParcelTitledAsync(client, marker);
        await daemon.StopAsync(None);
    }

    /// <summary>Waits for the flow run to go on from its wait step to the person's step its done names.</summary>
    private static async Task<FlowRunView> AtApproveAsync(DaemonClient client, Guid flowRunId)
    {
        FlowRunView? shown = null;
        await FlowRunDriver.UntilAsync(
            async () =>
            {
                shown = await FlowRunDriver.ShowAsync(client, Project, flowRunId);
                return shown is { Status: "paused", CurrentStep: "approve" };
            },
            "the flow run goes on to its approve step");
        return shown ?? throw new InvalidOperationException("Unreachable: the wait returned without a flow run.");
    }
}
