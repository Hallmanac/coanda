using Coanda.Cli;
using Coanda.Core.Flows;
using Coanda.Core.Parcels.Events;
using Coanda.Core.Triggers;
using Coanda.Daemon;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Store;
using Coanda.Daemon.Transport;
using Coanda.Daemon.Triggers;
using Coanda.Tests.Daemon.FlowRuns;
using Fisher;
using JasperFx.Events;
using Microsoft.Extensions.DependencyInjection;
using static Coanda.Tests.Daemon.Triggers.TriggerFiring;

namespace Coanda.Tests.Daemon.Triggers;

/// <summary>
/// When writing an end's waiting followers to its parcel's follow queue fails, the daemon keeps them and decides them
/// again at its next start, before it resumes the follow queues: a follower already started is not started again, no
/// trigger on the end fires again, and no follower that closes the parcel starts on it before that decision.
/// </summary>
public sealed class UnwrittenFollowsTests
{
    /// <summary>A second follower of <see cref="TriggerFiring.Source"/>'s end, which waits behind <see cref="TriggerFiring.AfterSource"/>.</summary>
    private static readonly Flow AfterSourceToo = AfterSource with { Name = "after-source-too" };

    /// <summary>A follower of <see cref="TriggerFiring.AfterSource"/>'s end whose own end closes the parcel.</summary>
    private static readonly Flow CloseAfter = Closing with
    {
        Name = "close-after",
        Follow = new FlowFollow { Outcome = "approved", Flow = AfterSource.Name, DepthCap = 2 },
    };

    /// <summary>A follower of <see cref="TriggerFiring.Source"/>'s end whose own end closes the parcel.</summary>
    private static readonly Flow CloseSource = Closing with
    {
        Name = "close-source",
        Follow = new FlowFollow { Outcome = "approved", Flow = Source.Name, DepthCap = 1 },
    };

    /// <summary>A trigger on the end of <see cref="TriggerFiring.Source"/>, creating a parcel derived from it.</summary>
    private static readonly TriggerDefinition Evaluate = OnEnd("evaluate", "source");

    [Fact]
    public async Task A_follower_left_unwritten_is_started_at_the_next_start()
    {
        using var temp = new TemporaryHome();
        (Guid parcelId, Guid ended) = await SeedEndAsync(temp, withTrigger: false);

        Guid afterSource;
        await using (RunningDaemon first = await StartFailingAsync(temp, _ => true))
        {
            using var client = new DaemonClient(temp.Home);
            afterSource = await LeftUnwrittenAsync(first, client, parcelId, ended);

            // The ended follower's release starts nothing: the one left unwritten is in no follow queue.
            await FinishAsync(client, afterSource);
            await ReleaseHandledAsync(first, parcelId, afterSource);
            Assert.Equal([Source.Name, AfterSource.Name], await FlowNamesAsync(client, parcelId));
            await first.StopAsync(None);
        }

        await using RunningDaemon second = await Daemons.StartAsync(temp.Home, None);
        using var again = new DaemonClient(temp.Home);
        await FlowRunDriver.FollowerAsync(again, Project, parcelId, ended, AfterSourceToo.Name);

        Assert.Equal([Source.Name, AfterSource.Name, AfterSourceToo.Name], await FlowNamesAsync(again, parcelId));
        IDocumentStore store = second.Services.GetRequiredService<IDocumentStore>();

        // The loop deletes the kept follows only after it starts the follower, so the follower's start does not order it.
        await FlowRunDriver.UntilAsync(
            async () => await KeptAsync(store, parcelId) is null && await QueueAsync(store, parcelId) is null,
            "the parcel keeps no unwritten follows and has no follow queue");
        Assert.Null(await KeptAsync(store, parcelId));
        Assert.Null(await QueueAsync(store, parcelId));
        await second.StopAsync(None);
    }

    [Fact]
    public async Task A_follower_already_started_is_not_started_again_and_the_trigger_on_the_end_creates_nothing_more()
    {
        using var temp = new TemporaryHome();
        (Guid parcelId, Guid ended) = await SeedEndAsync(temp, withTrigger: true);

        Guid afterSource;
        Guid created;
        await using (RunningDaemon first = await StartFailingAsync(temp, _ => true))
        {
            using var client = new DaemonClient(temp.Home);
            afterSource = await LeftUnwrittenAsync(first, client, parcelId, ended);

            // The trigger on the end fired in the same handling as the failed write.
            await FlowRunDriver.UntilAsync(async () => (await CreatedAsync(client, parcelId)).Count > 0, "the trigger's parcel is created");
            created = Assert.Single(await CreatedAsync(client, parcelId)).Id;
            await FlowRunDriver.BoundAsync(client, Project, created);
            await first.StopAsync(None);
        }

        await using RunningDaemon second = await Daemons.StartAsync(temp.Home, None);
        using var again = new DaemonClient(temp.Home);
        IDocumentStore store = second.Services.GetRequiredService<IDocumentStore>();

        // The follower left unwritten waits behind the follower already started, which is still live.
        await FlowRunDriver.UntilAsync(
            async () => await KeptAsync(store, parcelId) is null
                && (await QueueAsync(store, parcelId))?.Pending.Select(p => p.Flow).SequenceEqual([AfterSourceToo.Name]) == true,
            "the follower left unwritten is written to the parcel's follow queue");
        Assert.Equal([Source.Name, AfterSource.Name], await FlowNamesAsync(again, parcelId));
        Assert.Equal([created], (await CreatedAsync(again, parcelId)).Select(p => p.Id));
        Assert.Single(await FlowRunDriver.OfParcelAsync(again, Project, created));

        await FinishAsync(again, afterSource);
        await FlowRunDriver.FollowerAsync(again, Project, parcelId, ended, AfterSourceToo.Name);
        Assert.Equal([Source.Name, AfterSource.Name, AfterSourceToo.Name], await FlowNamesAsync(again, parcelId));
        Assert.Equal([created], (await CreatedAsync(again, parcelId)).Select(p => p.Id));
        await second.StopAsync(None);
    }

    [Fact]
    public async Task A_closing_follower_of_a_later_end_does_not_close_the_parcel_before_the_follower_left_unwritten_has_started()
    {
        using var temp = new TemporaryHome();
        (Guid parcelId, Guid ended) = await SeedEndAsync(temp, withTrigger: false, CloseAfter);

        // Only the first write fails: the later end's closing follower is written to the queue.
        int writes = 0;
        Guid afterSource;
        await using (RunningDaemon first = await StartFailingAsync(temp, _ => Interlocked.Increment(ref writes) == 1))
        {
            using var client = new DaemonClient(temp.Home);
            IDocumentStore store = first.Services.GetRequiredService<IDocumentStore>();
            afterSource = await LeftUnwrittenAsync(first, client, parcelId, ended);

            await FinishAsync(client, afterSource);
            await ReleaseHandledAsync(first, parcelId, afterSource);
            Assert.Equal([CloseAfter.Name], (await QueueAsync(store, parcelId))?.Pending.Select(p => p.Flow));
            Assert.Equal([Source.Name, AfterSource.Name], await FlowNamesAsync(client, parcelId));
            Assert.NotEqual("closed", (await ParcelAsync(client, parcelId)).Stage);
            await first.StopAsync(None);
        }

        await using RunningDaemon second = await Daemons.StartAsync(temp.Home, None);
        using var again = new DaemonClient(temp.Home);
        FlowRunView afterSourceToo = await FlowRunDriver.FollowerAsync(again, Project, parcelId, ended, AfterSourceToo.Name);
        Assert.Equal([Source.Name, AfterSource.Name, AfterSourceToo.Name], await FlowNamesAsync(again, parcelId));
        Assert.NotEqual("closed", (await ParcelAsync(again, parcelId)).Stage);

        await FinishAsync(again, afterSourceToo.Id);
        FlowRunView closeAfter = await FlowRunDriver.FollowerAsync(again, Project, parcelId, afterSource, CloseAfter.Name);
        await FinishAsync(again, closeAfter.Id);

        Assert.Equal([Source.Name, AfterSource.Name, AfterSourceToo.Name, CloseAfter.Name], await FlowNamesAsync(again, parcelId));
        Assert.Equal("closed", (await ParcelAsync(again, parcelId)).Stage);

        // The loop deletes the follow queue only after it starts the last follower, which its end does not order.
        IDocumentStore restarted = second.Services.GetRequiredService<IDocumentStore>();
        await FlowRunDriver.UntilAsync(async () => await QueueAsync(restarted, parcelId) is null, "the parcel has no follow queue");
        Assert.Null(await QueueAsync(restarted, parcelId));
        await second.StopAsync(None);
    }

    [Fact]
    public async Task A_closing_follower_left_unwritten_closes_the_parcel_ahead_of_a_closing_follower_of_a_later_end()
    {
        using var temp = new TemporaryHome();
        (Guid parcelId, Guid ended) = await SeedEndAsync(temp, withTrigger: false, CloseSource, CloseAfter);

        // Only the first write fails: the later end's closing follower is written to the queue.
        int writes = 0;
        Guid afterSource;
        await using (RunningDaemon first = await StartFailingAsync(temp, _ => Interlocked.Increment(ref writes) == 1))
        {
            using var client = new DaemonClient(temp.Home);
            IDocumentStore store = first.Services.GetRequiredService<IDocumentStore>();
            await ParcelTitledAsync(client, "Marker");
            Assert.Equal(
                [new PendingFollow(ended, AfterSourceToo.Name, false), new PendingFollow(ended, CloseSource.Name, true)],
                (await KeptAsync(store, parcelId))?.Pending);
            afterSource = (await FlowRunDriver.FollowerAsync(client, Project, parcelId, ended, AfterSource.Name)).Id;

            await FinishAsync(client, afterSource);
            await ReleaseHandledAsync(first, parcelId, afterSource);
            Assert.Equal([CloseAfter.Name], (await QueueAsync(store, parcelId))?.Pending.Select(p => p.Flow));
            await first.StopAsync(None);
        }

        await using RunningDaemon second = await Daemons.StartAsync(temp.Home, None);
        using var again = new DaemonClient(temp.Home);
        IDocumentStore restarted = second.Services.GetRequiredService<IDocumentStore>();
        FlowRunView afterSourceToo = await FlowRunDriver.FollowerAsync(again, Project, parcelId, ended, AfterSourceToo.Name);
        await FlowRunDriver.UntilAsync(
            async () => (await QueueAsync(restarted, parcelId))?.Pending.Select(p => p.Flow).SequenceEqual([CloseSource.Name, CloseAfter.Name]) == true,
            "the closing follower left unwritten is queued ahead of the later end's closing follower");

        await FinishAsync(again, afterSourceToo.Id);
        FlowRunView closeSource = await FlowRunDriver.FollowerAsync(again, Project, parcelId, ended, CloseSource.Name);
        await FinishAsync(again, closeSource.Id);

        Assert.Equal("closed", (await ParcelAsync(again, parcelId)).Stage);
        Assert.Equal([Source.Name, AfterSource.Name, AfterSourceToo.Name, CloseSource.Name], await FlowNamesAsync(again, parcelId));
        await second.StopAsync(None);
    }

    [Fact]
    public async Task A_closing_follower_left_unwritten_stays_behind_a_closing_follower_of_an_earlier_end_already_waiting()
    {
        using var temp = new TemporaryHome();
        (Guid parcelId, Guid ended) = await SeedEndAsync(temp, withTrigger: false, CloseSource, CloseAfter);

        // Only the second write fails: the seeded end's waiting followers are written to the queue, and the closing
        // follower of the later end, held behind them, is kept unwritten.
        int writes = 0;
        Guid afterSource;
        await using (RunningDaemon first = await StartFailingAsync(temp, _ => Interlocked.Increment(ref writes) == 2))
        {
            using var client = new DaemonClient(temp.Home);
            IDocumentStore store = first.Services.GetRequiredService<IDocumentStore>();
            await ParcelTitledAsync(client, "Marker");
            Assert.Equal([AfterSourceToo.Name, CloseSource.Name], (await QueueAsync(store, parcelId))?.Pending.Select(p => p.Flow));
            afterSource = (await FlowRunDriver.FollowerAsync(client, Project, parcelId, ended, AfterSource.Name)).Id;

            await FinishAsync(client, afterSource);
            await ReleaseHandledAsync(first, parcelId, afterSource);
            await FlowRunDriver.FollowerAsync(client, Project, parcelId, ended, AfterSourceToo.Name);
            await FlowRunDriver.UntilAsync(
                async () => (await KeptAsync(store, parcelId))?.Pending.SequenceEqual([new PendingFollow(afterSource, CloseAfter.Name, true)]) == true,
                "the later end's closing follower is kept unwritten");
            Assert.Equal(
                [new PendingFollow(ended, CloseSource.Name, true)],
                Assert.Single((await KeptAsync(store, parcelId))?.Ends ?? []).ClosingAhead);
            await first.StopAsync(None);
        }

        await using RunningDaemon second = await Daemons.StartAsync(temp.Home, None);
        using var again = new DaemonClient(temp.Home);
        IDocumentStore restarted = second.Services.GetRequiredService<IDocumentStore>();
        await FlowRunDriver.UntilAsync(
            async () => await KeptAsync(restarted, parcelId) is null
                && (await QueueAsync(restarted, parcelId))?.Pending.Select(p => p.Flow).SequenceEqual([CloseSource.Name, CloseAfter.Name]) == true,
            "the closing follower left unwritten is queued behind the earlier end's closing follower");

        FlowRunView afterSourceToo = (await FlowRunDriver.OfParcelAsync(again, Project, parcelId)).Single(f => f.FlowName == AfterSourceToo.Name);
        await FinishAsync(again, afterSourceToo.Id);
        FlowRunView closeSource = await FlowRunDriver.FollowerAsync(again, Project, parcelId, ended, CloseSource.Name);
        await FinishAsync(again, closeSource.Id);

        Assert.Equal("closed", (await ParcelAsync(again, parcelId)).Stage);
        Assert.Equal([Source.Name, AfterSource.Name, AfterSourceToo.Name, CloseSource.Name], await FlowNamesAsync(again, parcelId));
        await second.StopAsync(None);
    }

    [Fact]
    public async Task A_follower_left_unwritten_on_a_parcel_whose_claim_is_not_yet_held_at_start_is_decided_once_it_is()
    {
        using var temp = new TemporaryHome();
        (Guid parcelId, Guid ended) = await SeedEndAsync(temp, withTrigger: false);

        Guid afterSource;
        await using (RunningDaemon first = await StartFailingAsync(temp, _ => true))
        {
            using var client = new DaemonClient(temp.Home);
            afterSource = await LeftUnwrittenAsync(first, client, parcelId, ended);
            await first.StopAsync(None);
        }

        long through;
        await using (IDocumentStore stopped = StoreConfiguration.Open(temp.Home.DatabasePath))
        {
            NodeIdentity identity = await NodeIdentity.EnsureAsync(temp.Home, None);
            through = await new Seeded(stopped, identity).ClaimAsync(parcelId, fetched: false);
        }

        await using RunningDaemon second = await Daemons.StartAsync(temp.Home, None);
        using var again = new DaemonClient(temp.Home);
        IDocumentStore store = second.Services.GetRequiredService<IDocumentStore>();
        await MarkAsync(store, "Marker again");
        await ParcelTitledAsync(again, "Marker again");
        Assert.Equal([AfterSourceToo.Name], (await KeptAsync(store, parcelId))?.Pending.Select(p => p.Flow));
        Assert.Null(await QueueAsync(store, parcelId));

        // A fetch after the push holds the parcel, and the running daemon decides the follower without another start.
        await LedgerProgress.AdvanceAsync(store, Project, LedgerProgress.FetchedId, through, None);
        await FlowRunDriver.UntilAsync(
            async () => await KeptAsync(store, parcelId) is null
                && (await QueueAsync(store, parcelId))?.Pending.Select(p => p.Flow).SequenceEqual([AfterSourceToo.Name]) == true,
            "the follower left unwritten is written to the parcel's follow queue once the claim is held");

        await FinishAsync(again, afterSource);
        await FlowRunDriver.FollowerAsync(again, Project, parcelId, ended, AfterSourceToo.Name);
        Assert.Equal([Source.Name, AfterSource.Name, AfterSourceToo.Name], await FlowNamesAsync(again, parcelId));
        await second.StopAsync(None);
    }

    [Fact]
    public async Task An_end_whose_write_fails_again_at_the_first_restart_is_decided_at_the_second()
    {
        using var temp = new TemporaryHome();
        (Guid parcelId, Guid ended) = await SeedEndAsync(temp, withTrigger: false);

        Guid afterSource;
        await using (RunningDaemon first = await StartFailingAsync(temp, _ => true))
        {
            using var client = new DaemonClient(temp.Home);
            afterSource = await LeftUnwrittenAsync(first, client, parcelId, ended);
            await first.StopAsync(None);
        }

        var triedAgain = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using (RunningDaemon second = await StartFailingAsync(
            temp,
            _ =>
            {
                triedAgain.TrySetResult();
                return true;
            }))
        {
            await triedAgain.Task.WaitAsync(TestPatience.Bound);
            await second.StopAsync(None);
        }

        await using (IDocumentStore stopped = StoreConfiguration.Open(temp.Home.DatabasePath))
        {
            Assert.Equal([AfterSourceToo.Name], (await KeptAsync(stopped, parcelId))?.Pending.Select(p => p.Flow));
            Assert.Null(await QueueAsync(stopped, parcelId));
        }

        await using RunningDaemon third = await Daemons.StartAsync(temp.Home, None);
        using var again = new DaemonClient(temp.Home);
        IDocumentStore store = third.Services.GetRequiredService<IDocumentStore>();
        await FlowRunDriver.UntilAsync(
            async () => await KeptAsync(store, parcelId) is null
                && (await QueueAsync(store, parcelId))?.Pending.Select(p => p.Flow).SequenceEqual([AfterSourceToo.Name]) == true,
            "the follower left unwritten is written to the parcel's follow queue");

        await FinishAsync(again, afterSource);
        await FlowRunDriver.FollowerAsync(again, Project, parcelId, ended, AfterSourceToo.Name);
        Assert.Equal([Source.Name, AfterSource.Name, AfterSourceToo.Name], await FlowNamesAsync(again, parcelId));
        await third.StopAsync(None);
    }

    /// <summary>
    /// Seeds a task whose <see cref="TriggerFiring.Source"/> flow run ended, followed by <see cref="TriggerFiring.AfterSource"/>
    /// and <see cref="AfterSourceToo"/>, with the trigger on its end when <paramref name="withTrigger"/>, and a marker past it.
    /// </summary>
    private static async Task<(Guid ParcelId, Guid Ended)> SeedEndAsync(TemporaryHome temp, bool withTrigger, params Flow[] more)
    {
        Guid parcelId = Guid.Empty;
        Guid ended = Guid.Empty;
        await SeedAsync(temp, async seeded =>
        {
            foreach (Flow flow in new[] { AfterSourceToo }.Concat(more))
            {
                await FlowAsync(seeded.Store, flow);
            }

            if (withTrigger)
            {
                await TriggerAsync(seeded.Store, Evaluate);
            }

            parcelId = await TaskAsync(seeded.Store, "Followed twice");
            ended = await seeded.EndedAsync(parcelId, Source);
            await MarkAsync(seeded.Store, "Marker");
        });
        return (parcelId, ended);
    }

    /// <summary>A daemon whose writes of waiting follows fail whenever <paramref name="fails"/> says so for the parcel.</summary>
    private static Task<RunningDaemon> StartFailingAsync(TemporaryHome temp, Func<Guid, bool> fails) =>
        Daemons.StartAsync(
            temp.Home,
            new DaemonOptions
            {
                FollowsDeferring = (parcel, _) => fails(parcel)
                    ? throw new InvalidOperationException("The store refused the follow queue's write.")
                    : Task.CompletedTask,
            },
            None);

    /// <summary>
    /// Waits for the loop to pass the seeded end, and asserts its first follower started and its second, whose write
    /// failed, is kept unwritten and in no follow queue; gives the first follower's id.
    /// </summary>
    private static async Task<Guid> LeftUnwrittenAsync(RunningDaemon daemon, DaemonClient client, Guid parcelId, Guid ended)
    {
        await ParcelTitledAsync(client, "Marker");
        IDocumentStore store = daemon.Services.GetRequiredService<IDocumentStore>();
        UnwrittenFollows kept = await KeptAsync(store, parcelId) ?? throw new InvalidOperationException("The follower left unwritten was not kept.");
        Assert.Equal([new PendingFollow(ended, AfterSourceToo.Name, false)], kept.Pending);
        Assert.Null(await QueueAsync(store, parcelId));
        FlowRunView afterSource = await FlowRunDriver.FollowerAsync(client, Project, parcelId, ended, AfterSource.Name);
        Assert.Equal([Source.Name, AfterSource.Name], await FlowNamesAsync(client, parcelId));
        return afterSource.Id;
    }

    /// <summary>Resumes the flow run at its one wait-for-human step, which ends it with its outcome.</summary>
    private static async Task FinishAsync(DaemonClient client, Guid flowRunId)
    {
        await FlowRunDriver.UntilAsync(client, Project, flowRunId, "paused");
        await FlowRunDriver.ResumeAsync(client, Project, flowRunId, null);
        await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");
    }

    private static async Task ReleaseHandledAsync(RunningDaemon daemon, Guid parcelId, Guid flowRunId)
    {
        IDocumentStore store = daemon.Services.GetRequiredService<IDocumentStore>();
        long released;
        await using (IQuerySession session = store.QuerySession(Project))
        {
            IReadOnlyList<IEvent> events = await session.Events.FetchStreamAsync(parcelId, token: None);
            released = events.Single(e => e.Data is ParcelFlowRunReleased release && release.FlowRunId == flowRunId).Sequence;
        }

        await FlowRunDriver.UntilAsync(async () => await PositionAsync(store) >= released, $"the trigger loop handles the release of flow run {flowRunId}");
    }

    private static async Task<long> PositionAsync(IDocumentStore store)
    {
        await using IQuerySession session = store.QuerySession(Tenants.Node);
        TriggerPosition? position = await session.LoadAsync<TriggerPosition>(TriggerPosition.LoopId, None);
        return position?.Sequence ?? 0;
    }

    private static async Task<List<string>> FlowNamesAsync(DaemonClient client, Guid parcelId) =>
        [.. (await FlowRunDriver.OfParcelAsync(client, Project, parcelId)).OrderBy(f => f.StartedAt).Select(f => f.FlowName)];

    private static Task<ParcelView> ParcelAsync(DaemonClient client, Guid parcelId) =>
        client.GetAsync<ParcelView>($"/parcels/{parcelId}?project={Project}", None);

    private static async Task<UnwrittenFollows?> KeptAsync(IDocumentStore store, Guid parcelId)
    {
        await using IQuerySession session = store.QuerySession(Project);
        return await session.LoadAsync<UnwrittenFollows>(parcelId, None);
    }

    private static async Task<DeferredFollows?> QueueAsync(IDocumentStore store, Guid parcelId)
    {
        await using IQuerySession session = store.QuerySession(Project);
        return await session.LoadAsync<DeferredFollows>(parcelId, None);
    }
}
