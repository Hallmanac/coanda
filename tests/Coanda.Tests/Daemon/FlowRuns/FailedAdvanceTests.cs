using Coanda.Cli;
using Coanda.Core;
using Coanda.Core.FlowRuns;
using Coanda.Core.Flows;
using Coanda.Core.Registry;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Attention;
using Coanda.Daemon.FlowRuns;
using Coanda.Daemon.SystemSteps;
using Coanda.Tests.Daemon.SystemSteps;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Daemon.FlowRuns;

/// <summary>
/// A flow run whose advance fails on this node is advanced again by the daemon's periodic check rather than left
/// until the next start, and is paused with the failure as its reason, so it shows in attention, when an advance
/// that began after the check advanced it again fails too. An advance that returns normally ends the check's
/// interest in the flow run.
/// </summary>
public sealed class FailedAdvanceTests
{
    private const string Project = "alpha";
    private const string StoreTimedOut = "The store timed out.";
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly TimeSpan Patience = TestPatience.Bound;
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(100);
    private static readonly Flow Dispatching = RunningSystemStep.FlowNamed();

    private static readonly string PausedReason =
        $"Advancing the flow run at step 'work' failed, and failed again when it was advanced again: {StoreTimedOut}";

    [Fact]
    public async Task A_flow_run_whose_first_advance_throws_goes_on_to_its_step_once_the_check_advances_it_again()
    {
        using var temp = new TemporaryHome();
        var step = new RunningSystemStep { Answer = (_, _) => Task.FromResult<SystemStepAnswer>(RunningSystemStep.Done()) };
        var advances = new Counter();
        await using RunningDaemon daemon = await StartDaemonAsync(temp, step, advancing: (flowRunId, _) => advances.Next(flowRunId) == 1
            ? throw new InvalidOperationException(StoreTimedOut)
            : Task.CompletedTask);
        using var client = new DaemonClient(temp.Home);

        Guid flowRunId = await StartFlowRunAsync(daemon, client);
        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");

        Assert.Equal("dispatched", ended.Outcome);
        Assert.Equal(2, advances.Count);
        Assert.Single(step.Dispatches);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_flow_run_whose_advance_fails_again_after_the_check_is_paused_naming_its_step_and_the_failure_listed_in_attention_and_a_resume_advances_it()
    {
        using var temp = new TemporaryHome();
        var step = new RunningSystemStep { Answer = (_, _) => Task.FromResult<SystemStepAnswer>(RunningSystemStep.Done()) };
        var advances = new Counter();
        await using RunningDaemon daemon = await StartDaemonAsync(temp, step, advancing: (flowRunId, _) => advances.Next(flowRunId) <= 2
            ? throw new InvalidOperationException(StoreTimedOut)
            : Task.CompletedTask);
        using var client = new DaemonClient(temp.Home);

        Guid flowRunId = await StartFlowRunAsync(daemon, client);
        FlowRunView paused = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "paused");

        Assert.Equal("work", paused.CurrentStep);
        Assert.Equal((PausedReason, FlowRunLevers.PerformAgain("work")), (paused.PauseReason, paused.Lever));
        Assert.Equal(2, advances.Count);
        Assert.Empty(step.Dispatches);
        AttentionEntry entry = Assert.Single(
            await daemon.Services.GetRequiredService<AttentionService>().ListAsync(Principal.LocalOwner, Project, None),
            e => e.FlowRunId == flowRunId);
        Assert.Equal(("work", PausedReason, FlowRunLevers.PerformAgain("work")), (entry.Step, entry.Reason, entry.Lever));

        await FlowRunDriver.ResumeAsync(client, Project, flowRunId, null);
        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");

        Assert.Equal("dispatched", ended.Outcome);
        Assert.Equal(3, advances.Count);
        Assert.Single(step.Dispatches);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task The_workers_own_second_pass_for_a_request_that_arrived_during_a_failed_advance_does_not_pause_the_flow_run_when_it_fails_too()
    {
        using var temp = new TemporaryHome();
        var step = new RunningSystemStep();
        var advances = new Counter();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // The check is far off, so only the worker's own passes advance the flow run here.
        await using RunningDaemon daemon = await StartDaemonAsync(
            temp,
            step,
            advancing: async (flowRunId, token) =>
            {
                if (advances.Next(flowRunId) is not { } advance)
                {
                    return;
                }

                if (advance == 1)
                {
                    entered.SetResult();
                    await released.Task.WaitAsync(token);
                }

                throw new InvalidOperationException(StoreTimedOut);
            },
            interval: TimeSpan.FromHours(1));
        using var client = new DaemonClient(temp.Home);
        Guid flowRunId = await StartFlowRunAsync(daemon, client);
        await entered.Task.WaitAsync(Patience);

        Task idle = daemon.Services.GetRequiredService<IFlowRunAdvancer>().RequestAdvance(Project, flowRunId);
        released.SetResult();
        await idle.WaitAsync(Patience);

        FlowRunView running = await FlowRunDriver.ShowAsync(client, Project, flowRunId);
        Assert.Equal(2, advances.Count);
        Assert.Equal("running", running.Status);
        Assert.Null(running.PauseReason);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_pause_that_cannot_be_recorded_is_tried_again_after_the_next_check_advances_the_flow_run_and_it_fails_again()
    {
        using var temp = new TemporaryHome();
        var step = new RunningSystemStep();
        var advances = new Counter();
        var pauses = new Counter();
        await using RunningDaemon daemon = await StartDaemonAsync(
            temp,
            step,
            advancing: (flowRunId, _) => advances.Next(flowRunId) <= 3
                ? throw new InvalidOperationException(StoreTimedOut)
                : Task.CompletedTask,
            pausing: (flowRunId, _) => pauses.Next(flowRunId) == 1
                ? throw new InvalidOperationException("The store timed out on the pause.")
                : Task.CompletedTask);
        using var client = new DaemonClient(temp.Home);

        Guid flowRunId = await StartFlowRunAsync(daemon, client);
        FlowRunView paused = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "paused");
        await Task.Delay(5 * Interval, None);

        Assert.Equal(PausedReason, paused.PauseReason);
        Assert.Equal(3, advances.Count);
        Assert.Equal(2, pauses.Count);
        Assert.Empty(step.Dispatches);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_flow_run_a_person_paused_while_its_advance_after_the_check_failed_records_nothing_and_is_not_advanced_again()
    {
        using var temp = new TemporaryHome();
        var step = new RunningSystemStep();
        var advances = new Counter();
        RunningDaemon? started = null;
        await using RunningDaemon daemon = await StartDaemonAsync(temp, step, advancing: async (flowRunId, token) =>
        {
            if (advances.Next(flowRunId) is not { } advance)
            {
                return;
            }

            if (advance == 2 && started is { } running)
            {
                await running.Services.GetRequiredService<FlowRunService>().PauseAsync(
                    Principal.LocalOwner, Project, flowRunId, "A person looks first.", "Resume once looked at.", token);
            }

            if (advance <= 2)
            {
                throw new InvalidOperationException(StoreTimedOut);
            }
        });
        started = daemon;
        using var client = new DaemonClient(temp.Home);

        Guid flowRunId = await StartFlowRunAsync(daemon, client);
        await FlowRunDriver.UntilAsync(() => advances.Count >= 2, "the check advances the flow run again");
        await daemon.Services.GetRequiredService<FlowRunWorkers>().ReturnedAsync(flowRunId, None).WaitAsync(Patience);
        await Task.Delay(5 * Interval, None);

        FlowRunView paused = await FlowRunDriver.ShowAsync(client, Project, flowRunId);
        Assert.Equal(2, advances.Count);
        Assert.Equal(("paused", "A person looks first."), (paused.Status, paused.PauseReason));

        await daemon.StopAsync(None);
    }

    [Theory]
    [InlineData("paused")]
    [InlineData("stopped")]
    public async Task A_flow_run_a_person_paused_or_stopped_after_its_advance_failed_is_read_once_more_and_not_advanced_again(string status)
    {
        using var temp = new TemporaryHome();
        var step = new RunningSystemStep();
        var advances = new Counter();
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using RunningDaemon daemon = await StartDaemonAsync(temp, step, advancing: async (flowRunId, token) =>
        {
            if (advances.Next(flowRunId) is not { } advance)
            {
                return;
            }

            if (advance == 1)
            {
                throw new InvalidOperationException(StoreTimedOut);
            }

            // Held until the person's pause or stop is saved, so the pass reads it.
            await released.Task.WaitAsync(token);
        });
        using var client = new DaemonClient(temp.Home);
        Guid flowRunId = await StartFlowRunAsync(daemon, client);
        // The check's pass is held before it reads the flow run, so the worker can't return until it is released.
        await FlowRunDriver.UntilAsync(() => advances.Count >= 2, "the check advances the flow run again");

        _ = status == "paused"
            ? await FlowRunDriver.PauseAsync(client, Project, flowRunId, "A person looks first.")
            : await FlowRunDriver.StopAsync(client, Project, flowRunId, "A person ends it.");
        released.SetResult();
        await daemon.Services.GetRequiredService<FlowRunWorkers>().ReturnedAsync(flowRunId, None).WaitAsync(Patience);
        int read = advances.Count;
        await Task.Delay(5 * Interval, None);

        Assert.Equal(read, advances.Count);
        Assert.InRange(read, 2, 3);
        Assert.Equal(status, (await FlowRunDriver.ShowAsync(client, Project, flowRunId)).Status);
        Assert.Empty(step.Dispatches);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_flow_run_whose_re_advance_finds_its_dispatch_running_asks_its_status_once_and_not_again_after_further_intervals()
    {
        using var temp = new TemporaryHome();
        var step = new RunningSystemStep();
        var advances = new Counter();
        await using RunningDaemon daemon = await StartDaemonAsync(temp, step, advancing: (flowRunId, _) => advances.Next(flowRunId) == 2
            ? throw new InvalidOperationException(StoreTimedOut)
            : Task.CompletedTask);
        using var client = new DaemonClient(temp.Home);
        Guid flowRunId = await StartFlowRunAsync(daemon, client);
        await FlowRunDriver.UntilAsync(() => step.Dispatches.Count == 1, "the step is dispatched");
        await daemon.Services.GetRequiredService<FlowRunWorkers>().ReturnedAsync(flowRunId, None).WaitAsync(Patience);

        await daemon.Services.GetRequiredService<IFlowRunAdvancer>().RequestAdvance(Project, flowRunId).WaitAsync(Patience);
        await FlowRunDriver.UntilAsync(() => step.Statuses.Count >= 1, "the check asks the dispatch's status");
        await Task.Delay(5 * Interval, None);

        Assert.Equal(step.Dispatches[0].DispatchId, Assert.Single(step.Statuses));
        Assert.Equal(3, advances.Count);
        Assert.Equal("running", (await FlowRunDriver.ShowAsync(client, Project, flowRunId)).Status);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_flow_run_left_unpaused_because_the_pause_after_its_refused_step_was_refused_too_is_advanced_again_by_the_check()
    {
        using var temp = new TemporaryHome();
        var dispatches = new Counter();
        var step = new RunningSystemStep
        {
            Answer = (_, _) => dispatches.Next() == 1
                ? throw new InvalidOperationException("The module is down.")
                : Task.FromResult<SystemStepAnswer>(RunningSystemStep.Done()),
            Status = RunningSystemStep.Answering(new SystemStepStatus.Unknown()),
        };
        var pauses = new Counter();
        // The step's failure pauses the flow run, which is refused; the pause after that refusal is refused too.
        await using RunningDaemon daemon = await StartDaemonAsync(temp, step, pausing: (flowRunId, _) => pauses.Next(flowRunId) <= 2
            ? throw new DomainException("The pause was refused.")
            : Task.CompletedTask);
        using var client = new DaemonClient(temp.Home);

        Guid flowRunId = await StartFlowRunAsync(daemon, client);
        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");

        Assert.Equal("dispatched", ended.Outcome);
        Assert.Equal(2, pauses.Count);
        Assert.Equal(2, step.Dispatches.Count);

        await daemon.StopAsync(None);
    }

    private static Task<RunningDaemon> StartDaemonAsync(
        TemporaryHome temp,
        RunningSystemStep step,
        Func<Guid, CancellationToken, Task>? advancing = null,
        Func<Guid, CancellationToken, Task>? pausing = null,
        TimeSpan? interval = null) =>
        Daemons.StartAsync(
            temp.Home,
            new DaemonOptions
            {
                SystemSteps = [step],
                FlowRunCheckInterval = interval ?? Interval,
                FlowRunAdvancing = advancing,
                FlowRunPausing = pausing,
            },
            None);

    /// <summary>Registers the project, publishes the flow naming the test step, adds a task, and starts a flow run of the flow on it.</summary>
    private static async Task<Guid> StartFlowRunAsync(RunningDaemon daemon, DaemonClient client)
    {
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await Publishing.FlowAsync(daemon, Project, Dispatching);
        ParcelView parcel = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "task", "Advanced again", null), None);
        return (await FlowRunDriver.StartAsync(client, Project, parcel.Id, Dispatching.Name)).Id;
    }

    /// <summary>A count shared between a test and the hooks it hands the daemon.</summary>
    private sealed class Counter
    {
        private readonly Lock gate = new();
        private int count;
        private Guid? counted;

        public int Count => Volatile.Read(ref count);

        /// <summary>Counts one more and gives the count, so the first call gives 1.</summary>
        public int Next() => Interlocked.Increment(ref count);

        /// <summary>
        /// Counts one more for the first flow run it is handed and gives the count, or gives null and counts nothing
        /// for any other. The test's own flow run is the first a hook sees; a later one is the software module's courier,
        /// which every pause in the project starts.
        /// </summary>
        public int? Next(Guid flowRunId)
        {
            bool first;
            lock (gate)
            {
                counted ??= flowRunId;
                first = counted == flowRunId;
            }

            return first
                ? Next()
                : null;
        }
    }
}
