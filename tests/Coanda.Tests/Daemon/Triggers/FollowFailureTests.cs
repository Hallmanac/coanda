using Coanda.Cli;
using Coanda.Core.Flows;
using Coanda.Core.FlowRuns.Events;
using Coanda.Core.Parcels.Events;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Attention;
using Coanda.Daemon.Store;
using Coanda.Daemon.Triggers;
using Coanda.Modules.Software;
using Coanda.Tests.Daemon.FlowRuns;
using Fisher;
using JasperFx.Events;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Daemon.Triggers;

/// <summary>
/// A follower of a flow run's end whose start straight from that end fails for a reason other than a refusal keeps its
/// place in the parcel's follow queue, with the later followers, the closing one included, waiting behind it, and the
/// queue starts it again at the ended flow run's release or at the next start; a stop while such a start is held open
/// leaves the end to the next start, which starts each follower once.
/// </summary>
public sealed class FollowFailureTests
{
    private const string Project = "alpha";
    private const string Merge = "merge";
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>A follower of the build flow's outcome that does not close, so it is decided ahead of the shipped merge.</summary>
    private static readonly Flow AlsoAfterBuild = new()
    {
        Name = "also-after-build",
        Accepts = ["task"],
        Outcome = "followed",
        Budget = 1m,
        SpawnCap = 1,
        Follow = new FlowFollow { Outcome = "pr-opened", Flow = "build", DepthCap = 1 },
        Steps =
        [
            new FlowStep
            {
                Name = "look",
                SystemStep = SoftwareSteps.Worktree,
                Transitions = [new FlowTransition { Field = "verdict", Value = FlowValue.Of("done"), VisitCap = 1, Target = Flow.End }],
            },
        ],
    };

    [Fact]
    public async Task A_follower_whose_start_from_the_end_fails_keeps_its_place_and_starts_from_the_queue_before_the_closing_follower_closes_the_parcel()
    {
        using var temp = new TemporaryHome();
        int failed = 0;
        Task FailAlso(DirectFollowStart start, CancellationToken token)
        {
            if (start.Flow == AlsoAfterBuild.Name)
            {
                Interlocked.Increment(ref failed);
                throw new InvalidOperationException("A start that fails for a reason other than a refusal.");
            }

            return Task.CompletedTask;
        }

        var decisions = new List<FollowChoice>();
        Task Record(FollowChoice decision, CancellationToken token)
        {
            lock (decisions)
            {
                decisions.Add(decision);
            }

            return Task.CompletedTask;
        }

        await using RunningDaemon daemon = await Daemons.StartAsync(
            temp.Home, new DaemonOptions { Executor = Scripts.CleanBuildExecutor(), DirectFollowStarting = FailAlso, FollowDecided = Record }, None);
        using var client = new DaemonClient(temp.Home);
        (Guid parcelId, FlowRunView build) = await BuildAsync(daemon, client);

        FlowRunView merge = await FlowRunDriver.MergedAsync(client, Project, parcelId, build.Id);

        Assert.Equal("merged", merge.Outcome);
        Assert.Equal("closed", (await client.GetAsync<ParcelView>($"/parcels/{parcelId}?project={Project}", None)).Stage);
        List<FlowRunView> flowRuns = await FlowRunDriver.OfParcelAsync(client, Project, parcelId);
        Assert.Equal(["build", AlsoAfterBuild.Name, Merge], flowRuns.OrderBy(f => f.StartedAt).Select(f => f.FlowName));
        Assert.All(flowRuns.Where(f => f.FlowName != "build"), f => Assert.Equal(build.Id, f.ParentFlowRunId));
        Assert.Equal(1, failed);
        lock (decisions)
        {
            Assert.Equal(
                [(AlsoAfterBuild.Name, true), (Merge, true)],
                decisions.Where(d => d.ParentFlowRunId == build.Id).Select(d => (d.Flow, d.Waits)));
        }

        IDocumentStore store = daemon.Services.GetRequiredService<IDocumentStore>();
        Guid alsoId = flowRuns.Single(f => f.FlowName == AlsoAfterBuild.Name).Id;
        long alsoReleased = await ReleaseSequenceAsync(store, parcelId, alsoId);
        await FlowRunDriver.UntilAsync(async () => await PositionAsync(store) >= alsoReleased, $"the trigger loop handles the release of flow run {alsoId}");
        Assert.Null(await QueueAsync(store, parcelId));

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_follower_whose_start_fails_from_the_end_and_from_the_queue_waits_for_the_next_start_and_the_closing_follower_closes_the_parcel_after_it()
    {
        using var temp = new TemporaryHome();
        Guid parcelId;
        Guid buildId;
        static Task Fail(string flow) =>
            flow == AlsoAfterBuild.Name
                ? throw new InvalidOperationException("A start that fails for a reason other than a refusal.")
                : Task.CompletedTask;

        var queuedFailed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task FailQueued(DeferredFollowStart start, CancellationToken token)
        {
            if (start.Flow == AlsoAfterBuild.Name)
            {
                queuedFailed.TrySetResult();
            }

            return Fail(start.Flow);
        }

        DaemonOptions failing = new()
        {
            Executor = Scripts.CleanBuildExecutor(),
            DirectFollowStarting = (start, _) => Fail(start.Flow),
            DeferredFollowStarting = FailQueued,
        };
        await using (RunningDaemon first = await Daemons.StartAsync(temp.Home, failing, None))
        {
            using var client = new DaemonClient(temp.Home);
            (parcelId, FlowRunView build) = await BuildAsync(first, client);
            buildId = build.Id;

            // The build's release retries the kept follower from the queue, which fails again and leaves the queue as it was.
            await queuedFailed.Task.WaitAsync(TestPatience.Bound);
            IDocumentStore store = first.Services.GetRequiredService<IDocumentStore>();
            long buildReleased = await ReleaseSequenceAsync(store, parcelId, buildId);
            await FlowRunDriver.UntilAsync(async () => await PositionAsync(store) >= buildReleased, $"the trigger loop handles the release of flow run {buildId}");

            DeferredFollows? queue = await QueueAsync(store, parcelId);
            Assert.NotNull(queue);
            Assert.Equal([AlsoAfterBuild.Name, Merge], queue.Pending.Select(p => p.Flow));
            Assert.Equal(["build"], (await FlowRunDriver.OfParcelAsync(client, Project, parcelId)).Select(f => f.FlowName));
            Assert.NotEqual("closed", (await client.GetAsync<ParcelView>($"/parcels/{parcelId}?project={Project}", None)).Stage);

            await first.StopAsync(None);
        }

        await using RunningDaemon second = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = Scripts.CleanBuildExecutor() }, None);
        using var again = new DaemonClient(temp.Home);
        await FlowRunDriver.MergedAsync(again, Project, parcelId, buildId);

        List<FlowRunView> flowRuns = await FlowRunDriver.OfParcelAsync(again, Project, parcelId);
        Assert.Equal(["build", AlsoAfterBuild.Name, Merge], flowRuns.OrderBy(f => f.StartedAt).Select(f => f.FlowName));
        Assert.All(flowRuns.Where(f => f.FlowName != "build"), f => Assert.Equal(buildId, f.ParentFlowRunId));
        Assert.Equal("closed", (await again.GetAsync<ParcelView>($"/parcels/{parcelId}?project={Project}", None)).Stage);
        IDocumentStore secondStore = second.Services.GetRequiredService<IDocumentStore>();
        Guid alsoId = flowRuns.Single(f => f.FlowName == AlsoAfterBuild.Name).Id;
        long alsoReleased = await ReleaseSequenceAsync(secondStore, parcelId, alsoId);
        await FlowRunDriver.UntilAsync(async () => await PositionAsync(secondStore) >= alsoReleased, $"the trigger loop handles the release of flow run {alsoId}");
        Assert.Null(await QueueAsync(secondStore, parcelId));

        await second.StopAsync(None);
    }

    [Fact]
    public async Task A_stop_while_a_follower_starts_from_the_end_leaves_the_end_to_the_next_start_which_starts_each_follower_once()
    {
        using var temp = new TemporaryHome();
        Guid parcelId;
        Guid buildId;
        var holding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task HoldAlso(DirectFollowStart start, CancellationToken token)
        {
            if (start.Flow == AlsoAfterBuild.Name)
            {
                holding.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
        }

        await using (RunningDaemon first = await Daemons.StartAsync(
            temp.Home, new DaemonOptions { Executor = Scripts.CleanBuildExecutor(), DirectFollowStarting = HoldAlso }, None))
        {
            using var client = new DaemonClient(temp.Home);
            (parcelId, FlowRunView build) = await BuildAsync(first, client);
            buildId = build.Id;
            await holding.Task.WaitAsync(TestPatience.Bound);
            await first.StopAsync(None);
        }

        await using (IDocumentStore stopped = StoreConfiguration.Open(temp.Home.DatabasePath))
        {
            long ended = await EndedSequenceAsync(stopped, buildId);
            Assert.True(await PositionAsync(stopped) < ended, "The loop's position passed the end whose handling the stop interrupted.");
        }

        await using RunningDaemon second = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = Scripts.CleanBuildExecutor() }, None);
        using var again = new DaemonClient(temp.Home);
        await FlowRunDriver.MergedAsync(again, Project, parcelId, buildId);

        List<FlowRunView> flowRuns = await FlowRunDriver.OfParcelAsync(again, Project, parcelId);
        Assert.Equal(["build", AlsoAfterBuild.Name, Merge], flowRuns.OrderBy(f => f.StartedAt).Select(f => f.FlowName));
        Assert.All(flowRuns.Where(f => f.FlowName != "build"), f => Assert.Equal(buildId, f.ParentFlowRunId));
        Assert.Equal("closed", (await again.GetAsync<ParcelView>($"/parcels/{parcelId}?project={Project}", None)).Stage);

        await second.StopAsync(None);
    }

    [Fact]
    public async Task A_follower_held_after_a_failed_start_is_listed_with_its_latest_failure_across_a_restart_and_is_gone_once_it_starts()
    {
        using var temp = new TemporaryHome();
        Guid parcelId;
        Guid buildId;
        const string FirstFailure = "The first daemon could not start it.";
        const string SecondFailure = "The second daemon could not start it either.";
        Task Fail(string flow, string message) =>
            flow == AlsoAfterBuild.Name
                ? throw new InvalidOperationException(message)
                : Task.CompletedTask;

        var queuedFailed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        DaemonOptions failing = new()
        {
            Executor = Scripts.CleanBuildExecutor(),
            DirectFollowStarting = (start, _) => Fail(start.Flow, FirstFailure),
            DeferredFollowStarting = (start, _) =>
            {
                if (start.Flow == AlsoAfterBuild.Name)
                {
                    queuedFailed.TrySetResult();
                }

                return Fail(start.Flow, FirstFailure);
            },
        };
        await using (RunningDaemon first = await Daemons.StartAsync(temp.Home, failing, None))
        {
            using var client = new DaemonClient(temp.Home);
            DateTimeOffset before = DateTimeOffset.UtcNow;
            (parcelId, FlowRunView build) = await BuildAsync(first, client);
            buildId = build.Id;
            await queuedFailed.Task.WaitAsync(TestPatience.Bound);
            IDocumentStore store = first.Services.GetRequiredService<IDocumentStore>();
            long buildReleased = await ReleaseSequenceAsync(store, parcelId, buildId);
            await FlowRunDriver.UntilAsync(async () => await PositionAsync(store) >= buildReleased, $"the trigger loop handles the release of flow run {buildId}");

            // The merge waits behind the held follower and its start never failed, so only the held follower is listed.
            HeldView held = Assert.Single(await client.GetAsync<List<HeldView>>("/attention/held", None));
            Assert.Equal(HeldView.FollowKind, held.Kind);
            Assert.Equal(Project, held.Project);
            Assert.Equal(parcelId, held.ParcelId);
            Assert.Equal("Build, then follow straight from the end", held.ParcelTitle);
            HeldFollowView follow = Assert.IsType<HeldFollowView>(held.Follow);
            Assert.Equal(AlsoAfterBuild.Name, follow.Flow);
            Assert.Equal(buildId, follow.FollowedFlowRunId);
            Assert.Equal(FirstFailure, follow.Failure);
            Assert.InRange(follow.FailedAt, before, DateTimeOffset.UtcNow);
            Assert.Equal(HeldFollow.RetrySentence, follow.Retry);
            Assert.Equal([held], await client.GetAsync<List<HeldView>>($"/attention/held?project={Project}", None));

            // No held follow is ever an entry of the paused flow runs' list.
            Assert.Empty(await client.GetAsync<List<AttentionView>>("/attention", None));

            await first.StopAsync(None);
        }

        // The second daemon's start retries the held follower, which fails again: it stays listed with that failure.
        DaemonOptions failingAgain = new()
        {
            Executor = Scripts.CleanBuildExecutor(),
            DeferredFollowStarting = (start, _) => Fail(start.Flow, SecondFailure),
        };
        await using (RunningDaemon second = await Daemons.StartAsync(temp.Home, failingAgain, None))
        {
            using var client = new DaemonClient(temp.Home);
            await FlowRunDriver.UntilAsync(
                async () => (await client.GetAsync<List<HeldView>>("/attention/held", None)).SingleOrDefault()?.Follow?.Failure == SecondFailure,
                "the held follower is listed with the second daemon's failure");
            HeldView held = Assert.Single(await client.GetAsync<List<HeldView>>("/attention/held", None));
            Assert.Equal(AlsoAfterBuild.Name, held.Follow?.Flow);
            Assert.Equal(buildId, held.Follow?.FollowedFlowRunId);
            Assert.Equal(["build"], (await FlowRunDriver.OfParcelAsync(client, Project, parcelId)).Select(f => f.FlowName));

            await second.StopAsync(None);
        }

        // Once it starts, it is no longer listed.
        await using RunningDaemon third = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = Scripts.CleanBuildExecutor() }, None);
        using var again = new DaemonClient(temp.Home);
        await FlowRunDriver.FollowerAsync(again, Project, parcelId, buildId, AlsoAfterBuild.Name);
        await FlowRunDriver.UntilAsync(
            async () => (await again.GetAsync<List<HeldView>>("/attention/held", None)).Count == 0,
            "the started follower leaves the held follows");
        await FlowRunDriver.MergedAsync(again, Project, parcelId, buildId);
        Assert.Empty(await again.GetAsync<List<HeldView>>("/attention/held", None));

        await third.StopAsync(None);
    }

    private static async Task<(Guid ParcelId, FlowRunView Build)> BuildAsync(RunningDaemon daemon, DaemonClient client)
    {
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await Publishing.FlowAsync(daemon, Project, AlsoAfterBuild);
        ParcelView parcel = await FlowRunDriver.TaskAtBuildAsync(client, Project, "Build, then follow straight from the end");
        FlowRunView build = await FlowRunDriver.BoundAsync(client, Project, parcel.Id);
        return (parcel.Id, await FlowRunDriver.UntilAsync(client, Project, build.Id, "ended"));
    }

    private static async Task<DeferredFollows?> QueueAsync(IDocumentStore store, Guid parcelId)
    {
        await using IQuerySession session = store.QuerySession(Project);
        return await session.LoadAsync<DeferredFollows>(parcelId, None);
    }

    private static async Task<long> PositionAsync(IDocumentStore store)
    {
        await using IQuerySession session = store.QuerySession(Tenants.Node);
        TriggerPosition? position = await session.LoadAsync<TriggerPosition>(TriggerPosition.LoopId, None);
        return position?.Sequence ?? 0;
    }

    private static async Task<long> ReleaseSequenceAsync(IDocumentStore store, Guid parcelId, Guid flowRunId)
    {
        await using IQuerySession session = store.QuerySession(Project);
        IReadOnlyList<IEvent> events = await session.Events.FetchStreamAsync(parcelId, token: None);
        return events.Single(e => e.Data is ParcelFlowRunReleased released && released.FlowRunId == flowRunId).Sequence;
    }

    private static async Task<long> EndedSequenceAsync(IDocumentStore store, Guid flowRunId)
    {
        await using IQuerySession session = store.QuerySession(Project);
        IReadOnlyList<IEvent> events = await session.Events.FetchStreamAsync(flowRunId, token: None);
        return events.Single(e => e.Data is FlowRunEnded).Sequence;
    }
}
