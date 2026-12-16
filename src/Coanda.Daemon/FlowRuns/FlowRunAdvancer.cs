using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Coanda.Core;
using Coanda.Core.Agents;
using Coanda.Core.Definitions;
using Coanda.Core.FlowRuns;
using Coanda.Core.Flows;
using Coanda.Core.Parcels;
using Coanda.Core.Projects;
using Coanda.Core.Registry;
using Coanda.Core.Types;
using Coanda.Daemon.SystemSteps;
using Coanda.Daemon.Definitions;
using Coanda.Daemon.Executors;
using Coanda.Daemon.Modules;
using Coanda.Daemon.Parcels;
using Coanda.Daemon.Projects;
using Coanda.Daemon.Transport;
using Coanda.Sdk;
using Fisher;
using JasperFx.Events;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Coanda.Daemon.FlowRuns;

/// <summary>
/// Advances live flow runs on the daemon's own workers: performs the current step through the
/// executor or dispatches its system step, records its result on the flow run, asks the interpreter for the next
/// move, and applies it, until the flow run ends, pauses, or stops. At most one worker advances a
/// flow run; a request for a flow run already being advanced is folded into that worker, which reads
/// the flow run once more before it finishes. Before any step, a flow run deeper in its chain than its
/// flow's follow allows pauses; before an agent step, a flow run whose recorded cost has reached its flow's
/// budget, or whose chain's recorded cost has reached the budget of the flow its root runs, pauses.
/// Both checks run on every pass, so a resume of such a pause pauses again rather than overriding it.
/// A resumed agent step spawns another agent, so it pauses once the flow run's spawns reach its
/// flow's spawn cap, whether the visit resumed had recorded an answer or paused without one.
/// A resume of a visit that recorded performs the step again as a new visit, so it pauses before
/// entering the step when every transition out of it has a visit cap below that visit; the
/// spawn-cap check runs first, so it answers when both bind.
/// </summary>
/// <remarks>
/// Every write is made as the flow run's own principal, of the Agent role, through a flow run service
/// of the runner's own: the service the daemon registers hands resumes to this runner, so the
/// runner cannot also take that one without a cycle. A daemon stop cancels the step in progress
/// and records no answer, result, or pause for it, leaving the flow run live and unpaused so the next
/// start carries it on. An agent step whose session the flow run already names keeps that session alive
/// across the stop, and the next start reattaches it and records its answer without launching the
/// agent again; one stopped before its session was recorded has the session stopped, and the next
/// start, finding no session to reattach, pauses the flow run rather than launch it again uncounted.
/// The next start first stops every session the executor holds that no running flow run waits on. A
/// cancellation counts as a daemon stop only when the daemon's own token is cancelled. A step
/// recorded before the stop but not yet routed is routed without being performed again. A
/// person's pause or stop, once saved, ends the agent step in progress at once, its session stopped
/// through the executor. A pause lets a system step in progress run on; a stop cancels it, ending any
/// command it runs, and the system step records nothing. The advancer removes no worktree: a module
/// that keeps one in a flow run's work path removes it on the flow run's ended or stopped delivery,
/// which the module feed holds until the flow run's worker has returned (<see cref="FlowRunWorkers"/>). Every agent step
/// that launched a session records what it spent: in its answer, in its pause, or, when neither
/// was recorded (a person paused or stopped the flow run, or its visit no longer expects the session),
/// in a record of its usage alone. An answer or a pause from a session the visit no longer expects,
/// because a resume came after its launch, does not pause the flow run: the resume's own pass performs
/// the step again. Each launch, once recorded and before its agent starts, is issued a session token
/// of its own (<see cref="SessionTokens"/>), handed to the executor in the spawn's
/// <see cref="SessionAccess"/>, and removed when the agent step ends, unless a daemon stop ended it:
/// the session then runs on, and the token it holds resolves again once the next start reattaches it.
/// A system step is dispatched under a dispatch id recorded on the flow run before the call, and
/// its answer, a result or a pause, is recorded as that dispatch's outcome. One that answers running
/// leaves the flow run running with no worker; its outcome is recorded later under the id
/// (<see cref="FlowRunService.RecordOutcomeAsync"/>), which hands the flow run back to be routed. The
/// next start asks the status of a dispatch with no outcome and no resume since, rather than
/// dispatching it blindly, and dispatches it again under the same id only when the step does not
/// know it. A person's pause leaves such a dispatch held, and the resume stops it before the step
/// is dispatched again under a new id; a person's stop of a flow run holding one with no call in
/// progress stops it, on the worker the stop starts, and records nothing for the step.
/// An advance that fails outside a daemon stop, by throwing or by leaving the flow run running and unpaused
/// because the pause it tried after a refused step was refused too, marks the flow run in memory. Once the
/// start has requested every live flow run, a check advances each marked flow run again every check interval
/// (<see cref="FlowRunAdvancerOptions.CheckInterval"/>). An advance that returns normally clears the mark; one
/// that fails after the check advanced the flow run again pauses it, with the failure as its reason, so it shows
/// in attention. The mark is not kept across a restart, since the start advances every live flow run anyway.
/// </remarks>
public sealed class FlowRunAdvancer : IFlowRunAdvancer, IHostedService, IDisposable
{
    /// <summary>The principal that reads the node's live flow runs when the daemon starts.</summary>
    public static readonly Principal ScanPrincipal = new("coanda-runner", Role.Agent);

    private readonly IDocumentStore store;
    private readonly NodeIdentity identity;
    private readonly FlowRunService flowRuns;
    private readonly ProjectService projects;
    private readonly ParcelService parcels;
    private readonly DefinitionService definitions;
    private readonly AgentOverlayService overlays;
    private readonly FlowSystemSteps systemSteps;
    private readonly IAgentExecutor executor;
    private readonly CredentialProfiles profiles;
    private readonly ModuleSkills skills;
    private readonly NodeHome home;
    private readonly SessionTokens sessionTokens;
    private readonly TimeProvider clock;
    private readonly TimeSpan agentStepLimit;
    private readonly TimeSpan checkInterval;
    private readonly Func<Guid, CancellationToken, Task>? advancing;
    private readonly Func<Guid, CancellationToken, Task>? reading;
    private readonly Func<Guid, CancellationToken, Task>? pausing;
    private readonly Func<Guid, CancellationToken, Task>? preparingLaunches;
    private readonly Func<Guid, CancellationToken, Task>? readingMembers;
    private readonly Func<Guid, string, CancellationToken, Task>? recordingAnswer;
    private readonly Func<Guid, CancellationToken, Task>? joining;
    private readonly ILogger<FlowRunAdvancer> logger;
    private readonly CancellationTokenSource stopping = new();
    private readonly Lock gate = new();
    private readonly Dictionary<Guid, Worker> workers = [];
    private readonly FlowRunWorkers flowRunWorkers;

    /// <summary>
    /// The flow runs whose session the start-up sweep left running for the flow run's first advance to reattach,
    /// and those whose last pass failed, which may have left the sessions it awaits running with no watch on them.
    /// Each is kept until a pass over the flow run has read it, so a pass that fails before then leaves it to the next,
    /// and that pass ends those sessions when it reads the flow run paused or stopped.
    /// </summary>
    private readonly HashSet<Guid> claimedAtStart = [];

    /// <summary>
    /// The launches this runner made whose agent step failed before it recorded an answer or a pause,
    /// so a reattach of one is not across a daemon restart.
    /// </summary>
    private readonly HashSet<Guid> launchedHere = [];

    /// <summary>The flow runs whose last advance on this node failed, which the check advances again.</summary>
    private readonly Dictionary<Guid, FailedAdvance> failed = [];

    private Task checking = Task.CompletedTask;

    private bool stopRequested;

    public FlowRunAdvancer(
        IDocumentStore store,
        ProjectService projects,
        ParcelService parcels,
        DefinitionService definitions,
        AgentOverlayService overlays,
        FlowSystemSteps systemSteps,
        IAgentExecutor executor,
        CredentialProfiles profiles,
        ModuleSkills skills,
        NodeHome home,
        SessionTokens sessionTokens,
        TimeProvider clock,
        FlowRunAdvancerOptions options,
        GateSet gates,
        FlowRunWorkers flowRunWorkers,
        NodeIdentity identity,
        ILogger<FlowRunAdvancer> logger)
    {
        this.store = store;
        this.identity = identity;
        // A flow run's end closes its parcel when its flow says so, running the gates the daemon runs.
        flowRuns = new FlowRunService(store, clock, advancer: null, gates);
        this.projects = projects;
        this.parcels = parcels;
        this.definitions = definitions;
        this.overlays = overlays;
        this.systemSteps = systemSteps;
        this.executor = executor;
        this.profiles = profiles;
        this.skills = skills;
        this.home = home;
        this.sessionTokens = sessionTokens;
        this.clock = clock;
        agentStepLimit = options.AgentStepLimit;
        checkInterval = options.CheckInterval;
        advancing = options.Advancing;
        reading = options.Reading;
        pausing = options.Pausing;
        preparingLaunches = options.PreparingLaunches;
        readingMembers = options.ReadingMembers;
        recordingAnswer = options.RecordingAnswer;
        joining = options.Joining;
        this.flowRunWorkers = flowRunWorkers;
        this.logger = logger;
    }

    /// <summary>The principal every write made while advancing a flow run carries: the Agent role, named for the flow run.</summary>
    public static Principal PrincipalFor(Guid flowRunId) => new($"flow-run:{flowRunId}", Role.Agent);

    public Task RequestAdvance(string project, Guid flowRunId)
    {
        lock (gate)
        {
            if (stopRequested)
            {
                return Task.CompletedTask;
            }

            if (workers.TryGetValue(flowRunId, out Worker? running))
            {
                running.Again = true;
                return running.Idle;
            }

            var worker = new Worker();
            workers.Add(flowRunId, worker);
            worker.Idle = Task.Run(() => WorkAsync(project, flowRunId, worker, stopping.Token));
            flowRunWorkers.Started(flowRunId, worker.Idle);
            return worker.Idle;
        }
    }

    public void EndAgentStep(Guid flowRunId)
    {
        lock (gate)
        {
            // Only the state changes here; the agent step's own continuations run on the pool, not on
            // the caller's thread, and the source is disposed only after it is no longer watched.
            if (workers.TryGetValue(flowRunId, out Worker? running))
            {
                EndAgentSteps(running);
            }
        }
    }

    public void Stopped(string project, Guid flowRunId)
    {
        lock (gate)
        {
            if (workers.TryGetValue(flowRunId, out Worker? running))
            {
                running.Stopping = true;
                EndAgentSteps(running);

                if (running.Acting is { } acting)
                {
                    _ = acting.CancelAsync();
                }
            }
        }

        // The worker reads the stopped flow run once it returns from its step, or a new one reads it now,
        // and either stops a dispatch it holds.
        _ = RequestAdvance(project, flowRunId);
    }

    public IDisposable Stopping(Guid flowRunId) => flowRunWorkers.Stopping(flowRunId);

    /// <summary>Ends every agent step <paramref name="worker"/> runs: the one in progress, or each member of a group visit running at the same time.</summary>
    private static void EndAgentSteps(Worker worker)
    {
        foreach (CancellationTokenSource inProgress in worker.AgentStepsInProgress)
        {
            _ = inProgress.CancelAsync();
        }
    }

    /// <summary>
    /// Requests an advance of every live flow run on the node; a paused one is read and left as it is.
    /// First it stops every session the executor lists that no running flow run is waiting on, so no
    /// agent a daemon stop left behind runs on with nobody to collect it. A flow run waits on a session
    /// when its current agent step visit launched since it was last resumed, has no answer, and names
    /// that session; its own advance reattaches it. A live flow run the import appended from another node's
    /// lines is that node's to advance, and is left alone (<see cref="ImportedEvents"/>).
    /// </summary>
    public async Task AdvanceLiveAsync(CancellationToken cancellationToken)
    {
        await SweepSessionTokensAsync(cancellationToken);
        IReadOnlyList<(string Project, Guid FlowRunId)> live = await StartedHereAsync(
            await flowRuns.ListLiveAsync(ScanPrincipal, cancellationToken),
            cancellationToken);
        await StopUnclaimedSessionsAsync(live, cancellationToken);
        foreach ((string project, Guid flowRunId) in live)
        {
            _ = RequestAdvance(project, flowRunId);
        }
    }

    /// <summary>The flow runs among <paramref name="live"/> whose start this node recorded, not one the import appended from a peer's lines.</summary>
    private async Task<IReadOnlyList<(string Project, Guid FlowRunId)>> StartedHereAsync(IReadOnlyList<(string Project, Guid FlowRunId)> live, CancellationToken cancellationToken)
    {
        List<(string Project, Guid FlowRunId)> here = [];
        foreach (IGrouping<string, (string Project, Guid FlowRunId)> project in live.GroupBy(l => l.Project, StringComparer.Ordinal))
        {
            await using IQuerySession session = store.QuerySession(project.Key);
            Dictionary<Guid, (string Project, Guid FlowRunId)> starts = [];
            foreach ((string Project, Guid FlowRunId) flowRun in project)
            {
                IReadOnlyList<IEvent> started = await session.Events.FetchStreamAsync(flowRun.FlowRunId, version: 1, token: cancellationToken);
                if (started.Count == 0)
                {
                    here.Add(flowRun);
                    continue;
                }

                starts[started[0].Id] = flowRun;
            }

            IReadOnlySet<Guid> imported = await ImportedEvents.AmongAsync(session, identity.NodeId, starts.Keys, cancellationToken);
            foreach ((Guid start, (string Project, Guid FlowRunId) flowRun) in starts)
            {
                if (imported.Contains(start))
                {
                    logger.LogInformation(
                        "Flow run {FlowRun} in project {Project} was started by another node and imported from its ledger, so this node does not advance it.",
                        Ids.Short(flowRun.FlowRunId), flowRun.Project);
                }
                else
                {
                    here.Add(flowRun);
                }
            }
        }

        return here;
    }

    /// <summary>
    /// Removes the stored session tokens whose launch its flow run no longer expects: ones a daemon stop
    /// kept for a flow run that was paused, stopped, or ended before this start, or whose removal failed.
    /// A sweep that fails is logged and the start goes on, since such a token resolves to nothing anyway.
    /// </summary>
    private async Task SweepSessionTokensAsync(CancellationToken cancellationToken)
    {
        try
        {
            int removed = await sessionTokens.SweepAsync(cancellationToken);
            if (removed > 0)
            {
                logger.LogInformation("Removed {Count} session tokens whose launch no flow run expects any more.", removed);
            }
        }
        catch (Exception failure) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(failure, "Sweeping the session tokens no launch is expected for failed; the daemon starts without it.");
        }
    }

    /// <summary>
    /// Removes the session tokens issued for <paramref name="launch"/> once its agent step has ended,
    /// unless a daemon stop ended it: then the session is left running for the next start to
    /// reattach, and its process still holds the token. A removal that fails is logged, and the next
    /// start's sweep removes what is left, since by then the flow run no longer expects the launch.
    /// </summary>
    private async Task EndSessionTokensAsync(Guid launch, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        try
        {
            await sessionTokens.RevokeAsync(launch, cancellationToken);
        }
        catch (Exception failure)
        {
            logger.LogWarning(failure, "Removing the session tokens of launch {Launch} failed; the next start removes them.", Ids.Short(launch));
        }
    }

    /// <summary>
    /// Stops each session the executor lists that none of the <paramref name="live"/> flow runs is
    /// running and waiting on. A stop that fails is logged, and the start goes on: the session is
    /// one no flow run will collect, and failing the start over it would strand every flow run that can run.
    /// </summary>
    private async Task StopUnclaimedSessionsAsync(IReadOnlyList<(string Project, Guid FlowRunId)> live, CancellationToken cancellationToken)
    {
        var claimed = new HashSet<Guid>();
        foreach ((string project, Guid flowRunId) in live)
        {
            FlowRun? flowRun = await flowRuns.ShowAsync(PrincipalFor(flowRunId), project, flowRunId, cancellationToken);
            if (flowRun is { Status: FlowRunStatus.Running })
            {
                foreach (Guid session in AwaitingSessions(flowRun).Select(awaiting => awaiting.SessionId).OfType<Guid>())
                {
                    claimed.Add(session);
                    lock (gate)
                    {
                        claimedAtStart.Add(flowRunId);
                    }
                }
            }
        }

        IReadOnlyList<SessionHandle> held;
        try
        {
            held = await executor.ListAsync(cancellationToken);
        }
        catch (Exception failure) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(failure, "Listing the executor's sessions failed, so none was stopped at the start.");
            return;
        }

        foreach (SessionHandle unclaimed in held.Where(h => !claimed.Contains(h.Id)))
        {
            logger.LogInformation(
                "Stopping session {Session} of agent '{Agent}', which no running flow run is waiting on.", Ids.Short(unclaimed.Id), unclaimed.Agent);
            await StopSessionAsync(unclaimed);
        }
    }

    /// <summary>
    /// Begins the check that, every check interval until the daemon stops, requests an advance of each flow run
    /// whose last advance on this node failed. The start calls it once it has requested the advance of every live
    /// flow run.
    /// </summary>
    public void BeginAdvancingFailed()
    {
        lock (gate)
        {
            if (!stopRequested)
            {
                checking = Task.Run(() => AdvanceFailedLoopAsync(stopping.Token));
            }
        }
    }

    private async Task AdvanceFailedLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(checkInterval, clock);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                AdvanceFailedAgain();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The daemon is stopping, and its start advances every live flow run anyway.
        }
    }

    /// <summary>
    /// Requests an advance of each flow run whose last advance failed, marking it advanced again by the check
    /// first, so a failure of a pass that begins from now on pauses it. A flow run a worker is advancing is passed
    /// over: that worker's pass settles its mark, and a failure it ends in is advanced again at the next check.
    /// </summary>
    private void AdvanceFailedAgain()
    {
        List<(string Project, Guid FlowRunId)> due = [];
        lock (gate)
        {
            foreach ((Guid flowRunId, FailedAdvance mark) in failed.Where(f => !workers.ContainsKey(f.Key)))
            {
                mark.AdvancedAgain = true;
                due.Add((mark.Project, flowRunId));
            }
        }

        foreach ((string project, Guid flowRunId) in due)
        {
            logger.LogInformation("Advancing flow run {FlowRun} in project {Project} again, since its last advance failed.", Ids.Short(flowRunId), project);
            _ = RequestAdvance(project, flowRunId);
        }
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Cancels every step in progress and waits for the workers to give up, recording no answer, result, or pause for those steps.</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        Task[] running;
        lock (gate)
        {
            stopRequested = true;
            running = [.. workers.Values.Select(w => w.Idle), checking];
        }

        await stopping.CancelAsync();
        try
        {
            await Task.WhenAll(running).WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("The daemon stopped before {Count} flow run workers finished giving up their steps.", running.Length);
        }
    }

    public void Dispose() => stopping.Dispose();

    private async Task WorkAsync(string project, Guid flowRunId, Worker worker, CancellationToken cancellationToken)
    {
        while (true)
        {
            // Only a pass that begins after the check advanced the flow run again pauses it when it fails: the
            // worker's own pass for a request that arrived during a failed one follows that failure too closely
            // for a brief failure of the store to clear.
            bool afterCheck;
            lock (gate)
            {
                worker.LeftUnpaused = null;
                afterCheck = failed.TryGetValue(flowRunId, out FailedAdvance? mark) && mark.AdvancedAgain;
            }

            string? failure = null;
            try
            {
                await AdvanceAsync(project, flowRunId, cancellationToken);
            }
            catch (Exception) when (cancellationToken.IsCancellationRequested)
            {
                // A daemon stop records no answer, result, or pause for the step in progress, leaving the
                // flow run live for the next start to carry on: it reattaches an agent step whose session the flow run
                // names rather than performing it again, and routes a step recorded but not yet routed.
            }
            catch (Exception thrown)
            {
                logger.LogError(thrown, "Advancing flow run {FlowRun} in project {Project} failed.", Ids.Short(flowRunId), project);
                failure = thrown.Message;
            }

            if (!cancellationToken.IsCancellationRequested)
            {
                lock (gate)
                {
                    failure ??= worker.LeftUnpaused;
                }

                await SettleAdvanceAsync(project, flowRunId, failure, afterCheck, cancellationToken);
            }

            lock (gate)
            {
                if (!worker.Again || cancellationToken.IsCancellationRequested)
                {
                    workers.Remove(flowRunId);
                    flowRunWorkers.Returned(flowRunId);
                    return;
                }

                worker.Again = false;
            }
        }
    }

    /// <summary>
    /// Settles the mark of a flow run whose pass just ended outside a daemon stop. A pass that did not fail clears
    /// it. A failed pass marks the flow run for the check, unless the pass began after the check advanced the flow
    /// run again: that one pauses the flow run, and clears the mark once the pause is recorded or the flow run
    /// reads as no longer running. A failed pass also claims the flow run, since it may have failed before it
    /// watched a session the flow run awaits, so a person's pause or stop before the next pass is ended by that pass.
    /// </summary>
    private async Task SettleAdvanceAsync(string project, Guid flowRunId, string? failure, bool afterCheck, CancellationToken cancellationToken)
    {
        if (failure is not null)
        {
            lock (gate)
            {
                claimedAtStart.Add(flowRunId);
            }
        }

        bool settled = failure switch
        {
            null => true,
            _ when afterCheck => await PauseFailedAsync(project, flowRunId, failure, cancellationToken),
            _ => false,
        };

        lock (gate)
        {
            if (settled)
            {
                failed.Remove(flowRunId);
            }
            else if (failed.TryAdd(flowRunId, new FailedAdvance(project)))
            {
                logger.LogWarning(
                    "Flow run {FlowRun} in project {Project} is advanced again within {Interval}, since its advance failed.",
                    Ids.Short(flowRunId), project, checkInterval);
            }
        }
    }

    /// <summary>
    /// Pauses a flow run whose advance failed again after the check advanced it again, naming its current step
    /// and the failure, with the lever to perform that step again, then ends each session its open group visit's members
    /// still await, since no pass of a paused flow run reattaches them; a failure to end one is logged. True once the pause is recorded, or when the
    /// flow run reads as no longer running and nothing is recorded; false, logged, when the pause failed, so the
    /// next check advances it again and, when that fails too, tries the pause again. A flow run a person paused or
    /// stopped during the failed pass has its awaited sessions ended here, since a person's pause requests no pass
    /// that would read the claim the failure left (<see cref="EndLeftSessionsAsync"/>).
    /// </summary>
    private async Task<bool> PauseFailedAsync(string project, Guid flowRunId, string failure, CancellationToken cancellationToken)
    {
        Principal principal = PrincipalFor(flowRunId);
        try
        {
            FlowRun? now = await flowRuns.ShowAsync(principal, project, flowRunId, cancellationToken);
            if (now is not { Status: FlowRunStatus.Running })
            {
                logger.LogInformation("Flow run {FlowRun} is no longer running, so its failed advance records nothing: {Failure}", Ids.Short(flowRunId), failure);
                if (now is { Status: FlowRunStatus.Paused or FlowRunStatus.Stopped } left)
                {
                    await EndLeftSessionsAsync(principal, project, left, cancellationToken);
                }

                return true;
            }

            await PauseAsync(
                principal, project, flowRunId,
                $"Advancing the flow run at step '{now.CurrentStep}' failed, and failed again when it was advanced again: {failure}",
                FlowRunLevers.PerformAgain(now.CurrentStep),
                cancellationToken);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception pauseFailed)
        {
            logger.LogError(
                pauseFailed, "Flow run {FlowRun} in project {Project} could not be paused after its advance failed again, so it is advanced again: {Failure}",
                Ids.Short(flowRunId), project, failure);
            return false;
        }

        // No pass runs a paused flow run, so no watch would end the sessions its group members still hold.
        try
        {
            if (await flowRuns.ShowAsync(principal, project, flowRunId, cancellationToken) is { } paused)
            {
                foreach (FlowRunStepEntry member in paused.OpenMembers.Where(entry => entry is { AwaitsLaunchedSession: true, SessionId: not null }))
                {
                    await EndClaimedSessionAsync(principal, project, paused, member, cancellationToken);
                }
            }
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            // The daemon is stopping, and the pause is recorded; the next start stops the sessions of a flow run that is not running.
        }
        catch (Exception unended)
        {
            logger.LogError(unended, "Flow run {FlowRun} could not end the sessions its group members were left running in.", Ids.Short(flowRunId));
        }

        return true;
    }

    /// <summary>
    /// Ends each session <paramref name="flowRun"/>, paused or stopped, still awaits after a failed pass, recording what
    /// each spent, and lifts the claim the failure left so the pass a stop requests does not end them again. A failure
    /// to end one is logged and keeps the claim, so a later pass over the flow run tries again; a daemon stop leaves them
    /// to the next start, which stops the sessions of a flow run that is not running.
    /// </summary>
    private async Task EndLeftSessionsAsync(Principal principal, string project, FlowRun flowRun, CancellationToken cancellationToken)
    {
        try
        {
            await EndClaimedSessionAsync(principal, project, flowRun, cancellationToken);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception unended)
        {
            logger.LogError(unended, "Flow run {FlowRun} could not end the sessions a failed advance left it awaiting.", Ids.Short(flowRun.Id));
            return;
        }

        lock (gate)
        {
            claimedAtStart.Remove(flowRun.Id);
        }
    }

    /// <summary>
    /// Counts the pass in progress over the flow run as a failed advance, though it returns normally: a refused step
    /// whose pause was refused too left the flow run running with no worker and no pause.
    /// </summary>
    private void LeftUnpaused(Guid flowRunId, string failure)
    {
        lock (gate)
        {
            if (workers.TryGetValue(flowRunId, out Worker? worker))
            {
                worker.LeftUnpaused = failure;
            }
        }
    }

    private async Task AdvanceAsync(string project, Guid flowRunId, CancellationToken cancellationToken)
    {
        if (advancing is { } advance)
        {
            await advance(flowRunId, cancellationToken);
        }

        Principal principal = PrincipalFor(flowRunId);

        // A flow run the start-up sweep or a failed pass claimed keeps the claim until a pass has read it, so a
        // pass that fails before its first read leaves the claim to the pass that advances it again.
        bool claimed;
        lock (gate)
        {
            claimed = claimedAtStart.Contains(flowRunId);
        }

        bool moving = true;
        while (moving)
        {
            if (reading is { } read)
            {
                await read(flowRunId, cancellationToken);
            }

            FlowRun? flowRun = await flowRuns.ShowAsync(principal, project, flowRunId, cancellationToken);
            if (claimed)
            {
                // Paused or stopped by a person after the start-up sweep or a failed pass left its sessions
                // running, and before any watch was there for that pause or stop to end.
                if (flowRun is { Status: FlowRunStatus.Paused or FlowRunStatus.Stopped })
                {
                    await EndClaimedSessionAsync(principal, project, flowRun, cancellationToken);
                }

                lock (gate)
                {
                    claimedAtStart.Remove(flowRunId);
                }

                claimed = false;
            }

            if (flowRun is { Status: FlowRunStatus.Ended or FlowRunStatus.Stopped })
            {
                await StopHeldDispatchAsync(flowRun, cancellationToken);
                return;
            }

            if (flowRun is not { Status: FlowRunStatus.Running })
            {
                return;
            }

            try
            {
                moving = await StepAsync(principal, project, flowRun, cancellationToken);
            }
            catch (DomainException refused) when (!cancellationToken.IsCancellationRequested)
            {
                await PauseOnRefusalAsync(principal, project, flowRun, refused, cancellationToken);
                return;
            }
        }
    }

    /// <summary>Takes the flow run one step on; true when it entered another step and is still running.</summary>
    private async Task<bool> StepAsync(Principal principal, string project, FlowRun flowRun, CancellationToken cancellationToken)
    {
        Flow flow = await flowRuns.FlowOfAsync(principal, project, flowRun, cancellationToken);
        FlowRunStepEntry current = flowRun.Current
            ?? throw new DomainException($"Flow run {Ids.Short(flowRun.Id)} has entered no step, so there is nothing to perform.");
        FlowStep step = flow.Step(current.Step)
            ?? throw new DomainException($"Flow '{flow.Name}' has no step '{current.Step}', so flow run {Ids.Short(flowRun.Id)} cannot perform it.");

        if (flow.Follow is { } follow && flowRun.Depth > follow.DepthCap)
        {
            await PauseAsync(
                principal, project, flowRun.Id,
                $"Flow run {Ids.Short(flowRun.Id)} is at depth {flowRun.Depth} of its chain, past the depth cap of {follow.DepthCap} on the follow of flow '{flow.Name}'; a flow run deeper than its follow's depth cap performs no step.",
                FlowRunLevers.DepthCapReached(flow.Name),
                cancellationToken);
            return false;
        }

        // A resumed agent step spawns another agent, whether its visit recorded or not, once its
        // counted spawn is used: not when the visit paused before it launched, and not when this
        // resume's spawn is already counted (a restart performing the resumed visit again). An
        // agent step the interpreter entered within the cap is performed once, so it is not checked.
        bool spawnsAgain = current.SpawnsAgainOnResume;
        if (spawnsAgain && flowRun.Spawns >= flow.SpawnCap)
        {
            await PauseAsync(
                principal, project, flowRun.Id,
                $"Flow '{flow.Name}' reached its spawn cap of {flow.SpawnCap}; performing agent step '{step.Name}' again would spawn another agent.",
                FlowRunLevers.SpawnCapReached(flow.Name),
                cancellationToken);
            return false;
        }

        // A resume after this visit recorded (a pause the interpreter decided) performs the step
        // again as a new visit; a recording with no resume since is routed, never performed again.
        if (current.IsRecorded && current.ResumedAt is not null)
        {
            // A new visit no transition's visit cap allows would be performed only to pause on the
            // same cap, so it pauses before the step is entered, spawned, or acted.
            int visits = flowRun.Position.VisitsTo(step.Name);
            if (!Interpreter.CanFireAtNextVisit(step, visits))
            {
                await PauseAsync(
                    principal, project, flowRun.Id,
                    $"Step '{step.Name}' has a visit count of {visits}, and every transition out of it has a visit cap below {visits + 1}; performing it again could only pause on a visit cap.",
                    FlowRunLevers.VisitCapsSpent(step.Name),
                    cancellationToken);
                return false;
            }

            await RecordAsync(flowRun.Id, () => flowRuns.StartStepAsync(principal, project, flowRun.Id, step.Name, cancellationToken), cancellationToken);
            return true;
        }

        if (current is { Kind: StepKind.GroupStep, IsRecorded: false })
        {
            return step.IsGroup
                ? await GroupAsync(principal, project, flowRun, flow, step, current, cancellationToken)
                : throw new DomainException($"Flow run {Ids.Short(flowRun.Id)} entered step '{step.Name}' as a group, which its flow '{flow.Name}' does not make it.");
        }

        Recording? recorded = current.IsRecorded
            ? (current.Answer ?? current.Result) is JsonElement held ? new Recording(flowRun, held) : null
            : step.IsAgentStep
                ? current.AwaitsLaunchedSession
                    ? await ReattachAsync(principal, project, flowRun, step, current, cancellationToken)
                    : await LaunchAgentStepAsync(principal, project, flowRun, flow, step, spawnsAgain, member: null, cancellationToken)
                : await DispatchSystemStepAsync(principal, project, flowRun, flow, step, current, cancellationToken);

        // Routed against the flow run as the recording left it, so a spawn counted on this pass is in the position.
        return recorded is Recording recording
            && await RouteAsync(principal, project, recording.FlowRun, flow, step, recording.Value, cancellationToken);
    }

    /// <summary>
    /// Performs the visit to a group step that has not joined: its members run at the same time, each an agent step
    /// visit of its own with session files in a folder of its own (<see cref="SessionFolder.OfMember"/>), and once every
    /// one has answered the group records the joined result and routes on it; true when the flow run entered another
    /// step and is still running. Before any member launches, the interpreter decides whether the group's rules and the
    /// flow's spawn cap allow every member the pass would launch (<see cref="Interpreter.GroupPause"/>), and then the
    /// pass stops what sessions the resumed members left running, reads the budget once, and resolves each launching
    /// member's agent, refusing one that holds the edit tool, so the group pauses launching none rather than some. The
    /// budget still unspent is shared equally among every member the pass runs, the reattached ones included, since
    /// their spend is not recorded until they end, and each member it launches carries its share, rounded down to the
    /// cent (<see cref="MemberCeiling"/>); a share that rounds down to nothing pauses the flow run on its budget. A
    /// member already answered is never run again, one a daemon stop left running is reattached, and one that ends without an answer is recorded as such while its siblings run on to their own
    /// ends, after which the group pauses naming each member with no answer. A member that pauses the flow run, a
    /// person's pause or stop, and a member whose recording is refused each end every sibling still running, each
    /// recording what it spent on its own visit; a member that fails any other way, or a failed read of the flow run's
    /// status between members, leaves its siblings to run to their own ends before the pass fails. A pause or failure
    /// before any member runs ends the sessions of the members it would have reattached the same way. Every recording
    /// the members make goes through the flow run's one worker, one at a time (<see cref="RecordAsync"/>). A resume of
    /// a pause before every member answered runs only the members with no answer on the same visit. A resume once
    /// every member answered and before the join was recorded joins the recorded answers again under the flow the flow
    /// run started under, recording the join and routing on it with no member run; only when that join refuses does it
    /// enter the group again as a new visit.
    /// </summary>
    private async Task<bool> GroupAsync(
        Principal principal, string project, FlowRun flowRun, Flow flow, FlowStep group, FlowRunStepEntry visit, CancellationToken cancellationToken)
    {
        IReadOnlyList<FlowRunStepEntry> entered = flowRun.OpenMembers;
        if (entered.Count > 0 && entered.All(member => member.IsRecorded) && visit.ResumedAt is not null)
        {
            // The join is a function of the recorded answers and the flow, so a resume before it was recorded (a pause
            // between the last answer and the join, or a failed recording of the join) joins them now, running no member.
            if (Interpreter.Join(flow, group, AnswersOf(entered)).Result is JsonElement rejoined)
            {
                return await JoinAsync(principal, project, flowRun, flow, group, rejoined, cancellationToken);
            }

            int visits = flowRun.Position.VisitsTo(group.Name);
            if (!Interpreter.CanFireAtNextVisit(group, visits))
            {
                await PauseAsync(
                    principal, project, flowRun.Id,
                    $"Step '{group.Name}' has a visit count of {visits}, and every transition out of it has a visit cap below {visits + 1}; performing it again could only pause on a visit cap.",
                    FlowRunLevers.VisitCapsSpent(group.Name),
                    cancellationToken);
                return false;
            }

            await RecordAsync(flowRun.Id, () => flowRuns.StartStepAsync(principal, project, flowRun.Id, group.Name, cancellationToken), cancellationToken);
            return true;
        }

        int launching = entered.Count == 0
            ? group.Members?.Count ?? 0
            : entered.Count(member => member.SpawnsAgainOnResume);
        if (Interpreter.GroupPause(flow, flowRun.Position, launching) is { } held)
        {
            await PauseAsync(
                principal, project, flowRun.Id, held,
                flow.GroupRefusal(group.Name) is null ? FlowRunLevers.SpawnCapReached(flow.Name) : FlowRunLevers.GroupBroken(group.Name),
                cancellationToken);
            await EndUnreattachedAsync(principal, project, flowRun, cancellationToken);
            return false;
        }

        if (entered.Count == 0)
        {
            flowRun = await RecordAsync(flowRun.Id, () => flowRuns.EnterMembersAsync(principal, project, flowRun.Id, cancellationToken), cancellationToken);
        }

        // The group visit's place among the flow run's visits that are no member's, which names its members' folders.
        int visitNumber = flowRun.Steps.Count(entry => entry.Group is null);
        List<MemberRun> running = [];
        foreach ((string name, int position) in (group.Members ?? []).Select((name, index) => (name, index + 1)))
        {
            FlowRunStepEntry member = flowRun.OpenMember(name)
                ?? throw new DomainException($"Group step '{group.Name}' of flow run {Ids.Short(flowRun.Id)} entered no member '{name}' on its open visit.");
            if (member.IsRecorded || member.UnansweredAt is not null)
            {
                continue;
            }

            FlowStep step = flow.Step(name)
                ?? throw new DomainException($"Flow '{flow.Name}' has no step '{name}', so flow run {Ids.Short(flowRun.Id)} cannot perform member '{name}' of group step '{group.Name}'.");
            running.Add(new MemberRun(step, member, SessionFolder.OfMember(visitNumber, position, name)));
        }

        MemberRun[] launches = [.. running.Where(run => !run.Member.AwaitsLaunchedSession)];
        if (launches.Length > 0)
        {
            FlowRun? prepared;
            try
            {
                prepared = await PrepareLaunchesAsync(principal, project, flowRun, flow, launches, running.Count, visitNumber, cancellationToken);
            }
            catch (DomainException) when (!cancellationToken.IsCancellationRequested)
            {
                // A refusal pauses the flow run (PauseOnRefusalAsync), and no member is run, so no watch would end the
                // sessions reattached members hold. Any other failure leaves the flow run running for the next pass to
                // reattach them, claimed again so a person's pause or stop before that pass ends them (SettleAdvanceAsync);
                // the pause after it fails again ends them too (PauseFailedAsync).
                try
                {
                    await EndUnreattachedAsync(principal, project, flowRun, cancellationToken);
                }
                catch (Exception unended) when (!cancellationToken.IsCancellationRequested)
                {
                    logger.LogError(unended, "Flow run {FlowRun} could not end the sessions its group members were left running in.", Ids.Short(flowRun.Id));
                }

                throw;
            }

            if (prepared is null)
            {
                await EndUnreattachedAsync(principal, project, flowRun, cancellationToken);
                return false;
            }

            flowRun = prepared;
        }

        if (!await RunMembersAsync(principal, project, flowRun, flow, running, cancellationToken))
        {
            return false;
        }

        flowRun = await flowRuns.ShowAsync(principal, project, flowRun.Id, cancellationToken)
            ?? throw new DomainException($"No flow run {Ids.Short(flowRun.Id)} in project '{project}'.");
        if (flowRun.Status != FlowRunStatus.Running)
        {
            return false;
        }

        IReadOnlyList<FlowRunStepEntry> members = flowRun.OpenMembers;
        FlowRunStepEntry[] unanswered = [.. members.Where(member => !member.IsRecorded)];
        if (unanswered.Length > 0)
        {
            string each = string.Join("; ", unanswered.Select(member => $"'{member.Step}' ({member.UnansweredReason ?? "no answer was recorded"})"));
            await PauseAsync(
                principal, project, flowRun.Id,
                $"Group step '{group.Name}' has no answer from {(unanswered.Length == 1 ? "member" : "members")} {each}.",
                FlowRunLevers.MembersAgain(group.Name, unanswered.Select(member => member.Step)),
                cancellationToken);
            return false;
        }

        GroupJoin join = Interpreter.Join(flow, group, AnswersOf(members));
        if (join.Result is not JsonElement result)
        {
            await PauseAsync(
                principal, project, flowRun.Id,
                join.Refusal ?? $"Group step '{group.Name}' could not join its members' answers.",
                FlowRunLevers.PerformAgain(group.Name),
                cancellationToken);
            return false;
        }

        return await JoinAsync(principal, project, flowRun, flow, group, result, cancellationToken);
    }

    /// <summary>The answers <paramref name="members"/> recorded, by member name, as the join reads them.</summary>
    private static Dictionary<string, JsonElement> AnswersOf(IReadOnlyList<FlowRunStepEntry> members) =>
        members.ToDictionary(member => member.Step, member => member.Answer.GetValueOrDefault(), StringComparer.Ordinal);

    /// <summary>Records <paramref name="result"/> as the group visit's joined result and routes on it; true when the flow run entered another step and is still running.</summary>
    private async Task<bool> JoinAsync(
        Principal principal, string project, FlowRun flowRun, Flow flow, FlowStep group, JsonElement result, CancellationToken cancellationToken)
    {
        if (joining is { } join)
        {
            await join(flowRun.Id, cancellationToken);
        }

        FlowRun joined = await RecordAsync(flowRun.Id, () => flowRuns.JoinAsync(principal, project, flowRun.Id, cancellationToken), cancellationToken);
        return await RouteAsync(principal, project, joined, flow, group, result, cancellationToken);
    }

    /// <summary>
    /// Ends the sessions a daemon stop left the members of <paramref name="flowRun"/>'s open group visit running in,
    /// when its pass paused or failed before running any member, so none of them was reattached and no watch is there
    /// to end them; each records what it spent on its own visit (<see cref="EndClaimedSessionAsync(Principal, string, FlowRun, CancellationToken)"/>).
    /// The flow run is read again first, so each session is ended as the pause left its visit.
    /// </summary>
    private async Task EndUnreattachedAsync(Principal principal, string project, FlowRun flowRun, CancellationToken cancellationToken)
    {
        if (!AwaitingSessions(flowRun).Any())
        {
            return;
        }

        if (await flowRuns.ShowAsync(principal, project, flowRun.Id, cancellationToken) is { } now)
        {
            await EndClaimedSessionAsync(principal, project, now, cancellationToken);
        }
    }

    /// <summary>One member a group visit's pass runs: its step, its visit, its session folder, and, once the pass has prepared its launch, the agent it launches and the cost ceiling it carries.</summary>
    private sealed record MemberRun(FlowStep Step, FlowRunStepEntry Member, SessionFolder Folder)
    {
        public MemberLaunch? Launch { get; set; }
    }

    /// <summary>What a member's launch carries that its group visit's pass worked out for every member at once: its agent as resolved, its session folder, and its cost ceiling.</summary>
    private sealed record MemberLaunch(Definition Published, SessionFolder Folder, decimal Ceiling);

    /// <summary>
    /// The cost ceiling each of <paramref name="members"/> members launched together carries: the budget still unspent,
    /// <paramref name="remainder"/>, divided equally among them and rounded down to the cent, so the ceilings together
    /// never pass it and each is less than its exact share by under one cent.
    /// </summary>
    public static decimal MemberCeiling(decimal remainder, int members)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(members);
        return Math.Floor(remainder / members * 100m) / 100m;
    }

    /// <summary>
    /// Readies every member a group visit's pass launches before any of them is launched, pausing the flow run and
    /// returning null when one cannot be: each session a resumed member left running is stopped, one after another,
    /// with what it spent recorded on its own visit; the budget is read once, after those records, and its
    /// remainder shared among the <paramref name="sharing"/> members the pass runs, reattached and launched together
    /// (<see cref="MemberCeiling"/>), pausing the flow run on its budget when a share rounds down to nothing; each member's agent is resolved, and a member whose agent does not
    /// resolve or holds the edit tool pauses the flow run as a lone launch would; and the session-source copies every
    /// earlier visit left under <c>.coanda/</c> are cleared (<see cref="SessionFiles.ClearForGroupVisit"/>). Returns
    /// the flow run as those records left it.
    /// </summary>
    private async Task<FlowRun?> PrepareLaunchesAsync(
        Principal principal, string project, FlowRun flowRun, Flow flow, IReadOnlyList<MemberRun> launches, int sharing, int visitNumber, CancellationToken cancellationToken)
    {
        if (preparingLaunches is { } preparing)
        {
            await preparing(flowRun.Id, cancellationToken);
        }

        foreach (MemberRun launch in launches)
        {
            if (await StopLeftSessionAsync(principal, project, flowRun, launch.Step, cancellationToken) is not { } stopped)
            {
                return null;
            }

            flowRun = stopped;
        }

        Budget budget = await BudgetAsync(principal, project, flowRun, flow, cancellationToken);
        if (budget.Spent is { } spent)
        {
            await PauseAsync(principal, project, flowRun.Id, spent, FlowRunLevers.BudgetReached(), cancellationToken);
            return null;
        }

        // A reattached member's spend is recorded only when it ends, so its share stays out of the launches' ones.
        decimal ceiling = MemberCeiling(budget.Ceiling, sharing);
        if (ceiling <= 0m)
        {
            await PauseAsync(
                principal, project, flowRun.Id,
                $"Flow run {Ids.Short(flowRun.Id)} has {Dollars(budget.Ceiling)} of its budget left, which shared among the {sharing} members of group step '{flowRun.CurrentStep}' it runs leaves each less than one cent to spend; no member was launched.",
                FlowRunLevers.BudgetReached(),
                cancellationToken);
            return null;
        }

        foreach (MemberRun launch in launches)
        {
            if (await ResolveLaunchedAgentAsync(principal, project, flowRun, launch.Step, launch.Member.Group, cancellationToken) is not { } published)
            {
                return null;
            }

            launch.Launch = new MemberLaunch(published, launch.Folder, ceiling);
        }

        string workingDirectory = home.FlowRunWorkPath(project, flowRun.Id);
        try
        {
            SessionFiles.ClearForGroupVisit(workingDirectory, visitNumber);
        }
        catch (Exception unwritable) when (unwritable is IOException or UnauthorizedAccessException)
        {
            await PauseAsync(
                principal, project, flowRun.Id,
                $"Group step '{flowRun.CurrentStep}' could not clear the session files earlier steps left in {workingDirectory}: {unwritable.Message}",
                FlowRunLevers.PerformAgain(flowRun.CurrentStep),
                cancellationToken);
            return null;
        }

        return flowRun;
    }

    /// <summary>
    /// Runs <paramref name="running"/> at the same time, each launched or reattached, and waits for every one of them
    /// to end, whatever order they end in. Once one ends with the flow run no longer running (it paused the flow run, or
    /// a person paused or stopped it), or with a refusal, the rest are ended as a person's pause would end them, each
    /// recording what it spent on its own visit, and none that has yet to start its agent step starts it. A member that
    /// fails any other way (a store failure recording its answer, say), or a failed read of the flow run's status after a
    /// member ends, ends no sibling: each runs to its own end and records its own answer. After all have ended, a daemon
    /// stop is thrown as the cancellation it is, and a member's failure is thrown as the first one seen, so the flow run
    /// is paused on its rule as a lone step's would be, or advanced again by the check. True when every member ended
    /// without failing.
    /// </summary>
    private async Task<bool> RunMembersAsync(
        Principal principal, string project, FlowRun flowRun, Flow flow, IReadOnlyList<MemberRun> running, CancellationToken cancellationToken)
    {
        List<Task> left = [.. running.Select(run => RunMemberAsync(principal, project, flowRun, flow, run, cancellationToken))];
        Exception? failure = null;
        bool ending = false;
        try
        {
            while (left.Count > 0)
            {
                Task ended = await Task.WhenAny(left);
                left.Remove(ended);
                bool refused = false;
                try
                {
                    await ended;
                }
                catch (DomainException refusal)
                {
                    failure ??= refusal;
                    refused = true;
                }
                catch (Exception failed)
                {
                    failure ??= failed;
                }

                // A daemon stop ends every member through its own token, leaving each session for the next start.
                if (ending || left.Count == 0 || cancellationToken.IsCancellationRequested)
                {
                    continue;
                }

                // A refusal pauses the flow run once the pass ends (PauseOnRefusalAsync), so its siblings are ended now.
                // Any other failure, a failed status read among them, leaves them to run to their own ends and record
                // their own answers: ending them would leave each with no answer and its spend repeated on the resume.
                bool end = refused;
                if (!end)
                {
                    try
                    {
                        if (readingMembers is { } read)
                        {
                            await read(flowRun.Id, cancellationToken);
                        }

                        end = await flowRuns.ShowAsync(principal, project, flowRun.Id, cancellationToken) is not { Status: FlowRunStatus.Running };
                    }
                    catch (Exception unread)
                    {
                        failure ??= unread;
                    }
                }

                if (end)
                {
                    ending = true;
                    EndMembers(flowRun.Id);
                }
            }
        }
        finally
        {
            EndedMembers(flowRun.Id);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (failure is not null)
        {
            ExceptionDispatchInfo.Throw(failure);
        }

        return true;
    }

    /// <summary>Runs one member of a group visit: reattaches the session a daemon stop left it running, or launches it as its pass prepared.</summary>
    private async Task RunMemberAsync(Principal principal, string project, FlowRun flowRun, Flow flow, MemberRun run, CancellationToken cancellationToken)
    {
        // Off the worker's own thread at once, so every member's launch begins before any member has answered.
        await Task.Yield();
        _ = run.Launch is { } launch
            ? await LaunchAgentStepAsync(principal, project, flowRun, flow, run.Step, run.Member.SpawnsAgainOnResume, launch, cancellationToken)
            : await ReattachAsync(principal, project, flowRun, run.Step, run.Member, cancellationToken);
    }

    /// <summary>
    /// The visit of <paramref name="step"/> an agent step is performed on: the current visit when it is that step's,
    /// or that step's visit among the open group visit's members; null when neither is.
    /// </summary>
    private static FlowRunStepEntry? VisitOf(FlowRun flowRun, string step) =>
        flowRun.Current is { } current && string.Equals(current.Step, step, StringComparison.Ordinal)
            ? current
            : flowRun.OpenMember(step);

    /// <summary>
    /// Stops the session a resumed visit still names, before the agent step launches another in the
    /// same working directory: one whose stop failed when the visit paused, say. The flow run names that
    /// session until the new launch is recorded, and the resume means nobody will collect it, so it
    /// is ended here rather than left running. A visit launched since its last resume never reaches
    /// this, since it is reattached instead. A session the executor no longer holds (one a pause or
    /// an answer already stopped) is passed over. What the stop reports the session spent is
    /// recorded against the step, its agent, and that session, so the budget check before the new
    /// launch counts it; a record the flow run refuses is logged. Returns the flow run as that record left
    /// it, or null when the stop failed and the flow run was paused instead, so no second agent runs
    /// beside one that would not stop.
    /// </summary>
    private async Task<FlowRun?> StopLeftSessionAsync(
        Principal principal, string project, FlowRun flowRun, FlowStep step, CancellationToken cancellationToken)
    {
        if (VisitOf(flowRun, step.Name) is not { Kind: StepKind.AgentStep, SessionId: Guid held } entry)
        {
            return flowRun;
        }

        var spend = new AgentStepSpend();
        try
        {
            Reattachment? found = await executor.ReattachAsync(new SessionHandle(held, entry.Performer), access: null, cancellationToken);
            if (found is ReattachedSession live)
            {
                using var grace = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                grace.CancelAfter(AgentStep.StopGrace);
                spend.Add(await executor.StopAsync(live.Handle, grace.Token));
            }
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception failure)
        {
            await PauseAsync(
                principal, project, flowRun.Id,
                $"Step '{step.Name}' could not stop session {Ids.Short(held)} that agent '{entry.Performer}' was left running in, so no other was launched: {failure.Message}",
                FlowRunLevers.PerformAgain(step.Name),
                cancellationToken);
            return null;
        }

        if (spend.Reported is not { } usage)
        {
            return flowRun;
        }

        try
        {
            return await RecordAsync(flowRun.Id, () => flowRuns.RecordUsageAsync(principal, project, flowRun.Id, entry.Step, entry.Performer, held, usage, cancellationToken), cancellationToken);
        }
        catch (DomainException refused) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(refused, "Flow run {FlowRun} could not record what the agent step of step '{Step}' spent.", Ids.Short(flowRun.Id), entry.Step);
            return flowRun;
        }
    }

    /// <summary>
    /// What the step's sources of a named flow, a type, the origin, a session, or the derived parcels
    /// read, each only when the step declares one, all from the step's own project: the parcel's flow
    /// runs, with this flow run as the advancer holds it; whether each named type resolves, and the
    /// project's parcels when one does; the parcel and flow run the parcel's derived-from relation names;
    /// for each session source, the kept files of the agent step the parcel's fields name, as this node
    /// holds them, unless the step is a group's member and they name a sibling on its own flow run; and each
    /// parcel the derived source lists, within its limit, as this node holds it.
    /// </summary>
    private async Task<SourceReads> ReadSourcesAsync(
        Principal principal, string project, Parcel parcel, FlowRun flowRun, Flow flow, FlowStep step, CancellationToken cancellationToken)
    {
        IReadOnlyList<FlowRun> onParcel = step.Sources.Any(source => source.Flow is not null)
            ? [.. (await flowRuns.ListAsync(principal, project, parcel.Id, cancellationToken)).Select(listed => listed.Id == flowRun.Id ? flowRun : listed)]
            : [];

        var resolved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string type in step.Sources.Select(source => source.Type).OfType<string>())
        {
            if (!resolved.Contains(type) && await parcels.ResolveTypeAsync(principal, project, type, cancellationToken) is not null)
            {
                resolved.Add(type);
            }
        }

        IReadOnlyList<Parcel> listedParcels = resolved.Count > 0
            ? await parcels.ListAsync(principal, project, cancellationToken)
            : [];

        ParcelRelation? origin = step.Sources.Any(source => source.Origin is true)
            ? ContextAssembler.OriginOf(parcel)
            : null;
        Parcel? originParcel = origin is null
            ? null
            : await parcels.ShowAsync(principal, project, origin.RelatedParcelId, cancellationToken);
        FlowRun? originFlowRun = origin?.FlowRunId is { } causedBy
            ? await flowRuns.ShowAsync(principal, project, causedBy, cancellationToken)
            : null;

        // A member's session source never gives a sibling's kept session on its own flow run.
        MemberSiblings? member = flow.GroupOf(step.Name) is { } group
            ? new MemberSiblings(flowRun.Id, group.Name, [.. (group.Members ?? []).Where(name => !string.Equals(name, step.Name, StringComparison.Ordinal))])
            : null;
        Dictionary<int, KeptSessionRead> sessions = [];
        foreach ((FlowSource source, int position) in step.Sources.Select((source, index) => (source, index + 1)))
        {
            if (source.Session is { } session)
            {
                sessions[position] = await KeptSessionFiles.ReadAsync(
                    session, parcel, project, home, (id, token) => flowRuns.ShowAsync(principal, project, id, token), member, cancellationToken);
            }
        }

        Dictionary<Guid, Parcel> derived = [];
        if (step.Sources.FirstOrDefault(source => source.Derived is true) is { } derivedSource)
        {
            foreach (Guid id in ContextAssembler.DerivedListed(flowRun.Steps, derivedSource.Limit ?? FlowSource.DefaultLimit).Listed)
            {
                if (await parcels.ShowAsync(principal, project, id, cancellationToken) is { } child)
                {
                    derived[id] = child;
                }
            }
        }

        return new SourceReads(onParcel, listedParcels, resolved, originParcel, originFlowRun) { Sessions = sessions, DerivedParcels = derived };
    }

    /// <summary>
    /// Stops the sessions the start-up sweep left running for a flow run that a person paused or stopped
    /// before the flow run's first advance read it, or whose group visit's pass paused or failed before it
    /// reattached them, so no reattach's watch was there for that pause or stop to end, and records what
    /// each session reported spending. A session the executor no
    /// longer holds is not stopped, though usage it kept from before its retry is still recorded.
    /// </summary>
    private async Task EndClaimedSessionAsync(Principal principal, string project, FlowRun flowRun, CancellationToken cancellationToken)
    {
        foreach (FlowRunStepEntry entry in AwaitingSessions(flowRun))
        {
            await EndClaimedSessionAsync(principal, project, flowRun, entry, cancellationToken);
        }
    }

    /// <summary>
    /// The visits of <paramref name="flowRun"/> that launched since they were last resumed and hold a session with no
    /// answer: its current visit, or the members of its open group visit.
    /// </summary>
    private static IEnumerable<FlowRunStepEntry> AwaitingSessions(FlowRun flowRun) =>
        flowRun.OpenMembers.Prepend(flowRun.Current).OfType<FlowRunStepEntry>().Where(entry => entry is { AwaitsLaunchedSession: true, SessionId: not null });

    private async Task EndClaimedSessionAsync(Principal principal, string project, FlowRun flowRun, FlowRunStepEntry entry, CancellationToken cancellationToken)
    {
        if (entry.SessionId is not Guid id)
        {
            return;
        }

        // The pause or stop ended this launch, so its tokens go, as they would at its agent step's end.
        if (entry.LaunchId is Guid launch)
        {
            await EndSessionTokensAsync(launch, cancellationToken);
        }

        Reattachment? found = await executor.ReattachAsync(new SessionHandle(id, entry.Performer), access: null, cancellationToken);
        var spend = new AgentStepSpend();
        switch (found)
        {
            case ReattachedSession { Attempt: > 1 } retrying:
                spend.Add(retrying.Earlier);
                break;
            case LostSession lost:
                spend.Add(lost.Earlier);
                break;
        }

        if (found is ReattachedSession live)
        {
            logger.LogInformation(
                "Stopping session {Session} of agent '{Agent}', whose flow run {FlowRun} paused or stopped before it was reattached.",
                Ids.Short(id), entry.Performer, Ids.Short(flowRun.Id));
            using var grace = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            grace.CancelAfter(AgentStep.StopGrace);
            spend.Add(await executor.StopAsync(live.Handle, grace.Token));
        }

        if (spend.Reported is not { } usage)
        {
            return;
        }

        try
        {
            await RecordAsync(flowRun.Id, () => flowRuns.RecordUsageAsync(principal, project, flowRun.Id, entry.Step, entry.Performer, id, usage, cancellationToken), cancellationToken);
        }
        catch (DomainException refused) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(refused, "Flow run {FlowRun} could not record what the agent step of step '{Step}' spent.", Ids.Short(flowRun.Id), entry.Step);
        }
    }

    /// <summary>What a step recorded, with the flow run as that recording left it.</summary>
    private readonly record struct Recording(FlowRun FlowRun, JsonElement Value);

    /// <summary>
    /// Runs the step's agent step and records its answer, or pauses; null when the flow run paused. When
    /// <paramref name="spawnsAgain"/>, a resume performs again a visit that launched and paused
    /// without an answer, so one more spawn is counted on that visit once the budget checks have
    /// passed. The launch itself is recorded just before the agent runs, with the agent's hash and
    /// model spec, so a pause after the count and before the launch (an agent that does not resolve,
    /// a credential profile the project names that the node does not hold, a skill the agent names
    /// that no module switched on for the project ships or that two of them do, a parcel that does
    /// not load) leaves that spawn unused, and the next resume uses it rather than counting another. The
    /// session the spawn returns is recorded before its first collect. A member of a group visit is launched with what
    /// its pass prepared for every member at once (<paramref name="member"/>): any session it left was stopped, the
    /// budget read and shared, and its agent resolved and checked, before any member launched; its session files go
    /// into its own folder.
    /// </summary>
    private async Task<Recording?> LaunchAgentStepAsync(
        Principal principal, string project, FlowRun flowRun, Flow flow, FlowStep step, bool spawnsAgain, MemberLaunch? member, CancellationToken cancellationToken)
    {
        decimal ceiling;
        Definition published;
        if (member is null)
        {
            if (await StopLeftSessionAsync(principal, project, flowRun, step, cancellationToken) is not { } stopped)
            {
                return null;
            }

            flowRun = stopped;

            Budget budget = await BudgetAsync(principal, project, flowRun, flow, cancellationToken);
            if (budget.Spent is { } spent)
            {
                await PauseAsync(principal, project, flowRun.Id, spent, FlowRunLevers.BudgetReached(), cancellationToken);
                return null;
            }

            ceiling = budget.Ceiling;
        }
        else
        {
            ceiling = member.Ceiling;
        }

        if (spawnsAgain)
        {
            flowRun = await RecordAsync(flowRun.Id, () => flowRuns.RespawnAsync(principal, project, flowRun.Id, step.Name, cancellationToken), cancellationToken);
        }

        string? group = VisitOf(flowRun, step.Name)?.Group;
        if (member is null)
        {
            if (await ResolveLaunchedAgentAsync(principal, project, flowRun, step, group, cancellationToken) is not { } resolved)
            {
                return null;
            }

            published = resolved;
        }
        else
        {
            published = member.Published;
        }

        string agentName = step.Agent ?? string.Empty;
        AgentDefinition agent = AgentDefinition.FromJson(published.Content);
        SessionFolder folder = member?.Folder ?? SessionFolder.Root;

        // The node-local overlay changes the model and effort this launch runs with, and the launch records that model
        // spec beside the published agent's unchanged hash. One set against another vendor is never dropped silently.
        if (await overlays.OverlayOfAsync(principal, project, agentName, cancellationToken) is { } overlay)
        {
            if (!string.Equals(overlay.Vendor, agent.Model.Vendor, StringComparison.Ordinal))
            {
                await PauseAsync(
                    principal, project, flowRun.Id,
                    $"Step '{step.Name}' was not launched: this node's overlay of agent '{agentName}' was set against the vendor '{overlay.Vendor}', and the published agent it launches now (version {published.ContentHash}) names the vendor '{agent.Model.Vendor}'.",
                    FlowRunLevers.OverlayVendorChanged(step.Name, AgentOverlayService.Commands(project, agentName)),
                    cancellationToken);
                return null;
            }

            agent = agent with { Model = overlay.Spec };
        }

        string? named = await projects.ProfileOfAsync(principal, project, cancellationToken);
        CredentialProfile? profile = named is null
            ? null
            : profiles.Find(agent.Model.Vendor, named);
        if (named is not null && profile is null)
        {
            await PauseAsync(
                principal, project, flowRun.Id,
                $"Project '{project}' names the credential profile '{named}', which the node configuration loaded at start holds no entry for under the vendor '{agent.Model.Vendor}' of agent '{agent.Name}'.",
                FlowRunLevers.PerformAgain(step.Name),
                cancellationToken);
            return null;
        }

        IReadOnlyList<SessionSkill> given = [];
        if (agent.Skills.Count > 0)
        {
            Project? owner = await projects.ShowAsync(principal, project, cancellationToken);
            if (skills.Resolve(agent.Name, agent.Skills, project, owner?.Modules ?? [], out string? unresolved) is not { } resolved)
            {
                await PauseAsync(
                    principal, project, flowRun.Id,
                    $"Step '{step.Name}' cannot give its session the skills its agent names: {unresolved}",
                    FlowRunLevers.PerformAgain(step.Name),
                    cancellationToken);
                return null;
            }

            given = resolved;
        }

        List<LaunchedSkill> launchedSkills = [];
        foreach (SessionSkill skill in given)
        {
            try
            {
                launchedSkills.Add(new LaunchedSkill(
                    skill.Name,
                    skill.Module,
                    skill.Version ?? throw new InvalidOperationException($"The skill '{skill.Name}' of module '{skill.Module}' was resolved without its module's version."),
                    FolderHash.Of(skill.Source)));
            }
            catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException)
            {
                await PauseAsync(
                    principal, project, flowRun.Id,
                    $"Step '{step.Name}' cannot record the skill '{skill.Name}' of module '{skill.Module}' its session is given, because the skill's folder could not be read to hash it: {unreadable.Message}",
                    FlowRunLevers.PerformAgain(step.Name),
                    cancellationToken);
                return null;
            }
        }

        Parcel parcel = await parcels.ShowAsync(principal, project, flowRun.ParcelId, cancellationToken)
            ?? throw new DomainException($"No parcel {Ids.Short(flowRun.ParcelId)} in project '{project}'.");
        ParcelType type = await parcels.TypeVersionAsync(principal, project, parcel.TypeHash, cancellationToken)
            ?? throw new DomainException($"Parcel {Ids.Short(parcel.Id)} names a version of type '{parcel.TypeName}' that project '{project}' does not hold.");
        SourceReads reads = await ReadSourcesAsync(principal, project, parcel, flowRun, flow, step, cancellationToken) with { Folder = folder };
        AssembledContext assembled = ContextAssembler.AssembleCapped(parcel, step, flowRun.Steps, reads);
        if (assembled.IsCut)
        {
            logger.LogWarning(
                "The context of step '{Step}' on flow run {FlowRun} in project {Project} passed its cap of {Cap} characters, so it was cut, leaving out {Lines} of its lines and {Characters} of its characters.",
                step.Name, Ids.Short(flowRun.Id), project, ContextAssembler.Cap, assembled.LinesLeftOut, assembled.CharactersLeftOut);
        }

        string context = assembled.Text;
        string workingDirectory = home.FlowRunWorkPath(project, flowRun.Id);
        try
        {
            SessionFiles.WriteInputs(workingDirectory, folder, parcel, type, context);
            SessionFiles.WriteSessionSources(workingDirectory, folder, reads.Sessions);
        }
        catch (Exception unwritable) when (unwritable is IOException or UnauthorizedAccessException)
        {
            await PauseAsync(
                principal, project, flowRun.Id,
                $"Step '{step.Name}' could not write its session's files into {workingDirectory}: {unwritable.Message}",
                FlowRunLevers.PerformAgain(step.Name),
                cancellationToken);
            return null;
        }

        var request = new AgentStepRequest(
            agent,
            context,
            workingDirectory,
            new SpawnCaps(ceiling, agentStepLimit),
            step.AnswerSchema ?? string.Empty,
            profile)
        {
            Skills = given,
            LaunchedSkills = launchedSkills,
            Folder = folder,
        };

        // Watched before the launch is recorded, so a person's pause or stop saved after that record
        // ends the agent step even before its spawn returns, and one saved before it refuses the record.
        using var ended = new CancellationTokenSource();
        Watch(flowRun.Id, ended);
        Guid? launch = null;
        try
        {
            FlowRun spawned = await RecordAsync(flowRun.Id, () => flowRuns.SpawnedAsync(
                principal, project, flowRun.Id, step.Name, published.ContentHash, agent.Model, launchedSkills, cancellationToken), cancellationToken);
            launch = VisitOf(spawned, step.Name)?.LaunchId
                ?? throw new InvalidOperationException($"The launch of step '{step.Name}' on flow run {Ids.Short(flowRun.Id)} was recorded without a launch id.");
            Launching(launch.Value, here: true);

            // Issued once the launch is recorded and before the agent starts, since the session's
            // environment is fixed when its process starts; it resolves only while this launch runs.
            string token = await sessionTokens.MintAsync(new SessionBinding(project.Trim(), flowRun.Id, launch.Value), cancellationToken);
            request = request with { Access = new SessionAccess(token, home.Path, project.Trim()) };
            var launched = new Launched(step.Name, agentName, published.ContentHash, agent.Model, ceiling) { Group = group };

            // The session's id is recorded before its first collect, so a daemon stop after that
            // leaves the session alive (the agent step does not stop it) and the flow run names it; the
            // next start reattaches it rather than launching again.
            Recording? recorded = await RunAgentStepAsync(
                principal, project, flowRun.Id, step, launched, agentStepLimit,
                (spend, bounded) => AgentStep.RunAsync(
                    executor,
                    request,
                    async (session, opening) =>
                    {
                        launched.Session = session;
                        await RecordAsync(flowRun.Id, () => flowRuns.SessionOpenedAsync(principal, project, flowRun.Id, step.Name, session.Id, opening), opening);
                        launched.Recorded = true;
                    },
                    spend,
                    cancellationToken,
                    bounded),
                ended.Token,
                cancellationToken);

            // Recorded as answered or paused; a failure before either keeps the launch remembered.
            Launching(launch.Value, here: false);
            return recorded;
        }
        finally
        {
            if (launch is Guid issued)
            {
                await EndSessionTokensAsync(issued, cancellationToken);
            }

            Unwatch(flowRun.Id, ended);
        }
    }

    /// <summary>
    /// The agent a launch of <paramref name="step"/> runs, as resolution returns it for the project now, or null once the
    /// flow run has paused because it returns none, or because the step is a member of <paramref name="group"/> and the
    /// version resolved holds the edit tool: a member's agent holds no edit tool, though it may hold shell.
    /// </summary>
    private async Task<Definition?> ResolveLaunchedAgentAsync(
        Principal principal, string project, FlowRun flowRun, FlowStep step, string? group, CancellationToken cancellationToken)
    {
        string agentName = step.Agent ?? string.Empty;
        Definition? published = await definitions.ResolveAgentAsync(principal, project, agentName, cancellationToken);
        if (published is null)
        {
            string? switchedOff = await definitions.SwitchedOffAgentModuleAsync(principal, project, agentName, cancellationToken);
            (string reason, string lever) = switchedOff is { } module
                ? ($"Step '{step.Name}' names the agent '{agentName}', which resolution does not return as a published agent for project '{project}'; module '{module}' ships it, and that module is not switched on for the project.",
                    FlowRunLevers.ModuleSwitchedOff(project, module, step.Name))
                : ($"Step '{step.Name}' names the agent '{agentName}', which resolution does not return as a published agent for project '{project}'.",
                    FlowRunLevers.PerformAgain(step.Name));
            await PauseAsync(principal, project, flowRun.Id, reason, lever, cancellationToken);
            return null;
        }

        AgentDefinition agent = AgentDefinition.FromJson(published.Content);
        if (group is not null && agent.HoldsTool(ToolCatalog.Edit))
        {
            await PauseAsync(
                principal, project, flowRun.Id,
                $"Member '{step.Name}' of group step '{group}' would launch agent '{agent.Name}' (version {published.ContentHash}), which holds the edit tool; a group member's agent holds no edit tool, so it was not launched.",
                FlowRunLevers.EditToolHeld(step.Name, agent.Name),
                cancellationToken);
            return null;
        }

        return published;
    }

    /// <summary>
    /// Performs an agent step visit a daemon restart found launched, unanswered, and not resumed since:
    /// its agent is not launched again on the spawn it already used. When the executor still holds
    /// the session the visit names, it is reattached, and its answer is collected, validated against
    /// the answer schema of the agent whose content hash the launch recorded, retried once on the same
    /// session if it is invalid, and recorded with the agent hash and model spec the launch recorded,
    /// however the agent was published since; the retry is made only while every skill the launch recorded
    /// on the visit still has its recorded content hash in the folder the session's resume would copy,
    /// and pauses for the step to be performed again otherwise. When that hash resolves to no agent definition, the
    /// session is stopped and the flow run pauses naming the hash. A session the restart found already
    /// on its retry is not retried again, and its answer is recorded with what the whole session spent. Its wall-clock limit runs from the launch, though a
    /// session that finished while no daemon ran is still collected once the limit is past, and a
    /// person's pause or stop saved before the reattach was watched ends it before its first collect.
    /// Nothing is recorded for the reattach itself. The process that ran across the restart keeps the
    /// token an earlier daemon issued, which resolves again because its binding is stored; the
    /// reattach also hands the session a token this daemon issues for the recorded launch, so a
    /// retry's process reaches this daemon as the launch's own principal. Both are removed once the
    /// agent step ends, unless a daemon stop ended it.
    /// When the visit names no session, or the executor no longer holds it, the flow run pauses instead,
    /// and its resume performs the step again with one more spawn counted. A session lost on its
    /// retry pauses carrying what its turns before the retry spent, which nothing recorded at the
    /// daemon stop. A session the visit names
    /// that could not be reattached for another reason (its launch recorded no agent hash and model
    /// spec, or the reattach failed) is stopped before that pause, so it does not run on unobserved.
    /// Null when it recorded no answer.
    /// </summary>
    private async Task<Recording?> ReattachAsync(
        Principal principal, string project, FlowRun flowRun, FlowStep step, FlowRunStepEntry current, CancellationToken cancellationToken)
    {
        Guid? launch = current.LaunchId;

        // A launch this runner made reaches here only after its agent step failed to record its answer
        // or its pause, with no daemon restart since. It is forgotten here, and remembered again
        // should this reattach fail the same way.
        bool restarted;
        lock (gate)
        {
            restarted = launch is not Guid made || !launchedHere.Remove(made);
        }

        string lostWhen = restarted ? "across a daemon restart" : "before its answer was recorded";
        string unobserved = restarted ? "observed" : "recorded";

        try
        {
            // Issued for the recorded launch, so it resolves only while the flow run still expects that
            // launch; the token the launch was spawned with is still stored and resolves beside it.
            SessionAccess? access = launch is Guid issuedFor
                ? new SessionAccess(
                    await sessionTokens.MintAsync(new SessionBinding(project.Trim(), flowRun.Id, issuedFor), cancellationToken), home.Path, project.Trim())
                : null;
            Reattachment? found = null;
            bool settled = false;
            try
            {
                if (current is { SessionId: Guid id, AgentHash: not null, Model: not null })
                {
                    found = await executor.ReattachAsync(new SessionHandle(id, current.Performer), access, cancellationToken);
                    settled = true;
                }
            }
            catch (Exception) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception failure)
            {
                logger.LogWarning(failure, "Reattaching the session of step '{Step}' on flow run {FlowRun} failed.", step.Name, Ids.Short(flowRun.Id));
            }

            if (found is LostSession lostOnRetry && current is { AgentHash: string lostHash, Model: ModelSpec lostModel })
            {
                var lostLaunch = new Launched(step.Name, current.Performer, lostHash, lostModel, ceiling: null) { Session = lostOnRetry.Handle, Recorded = true, Group = current.Group };
                await PauseAgentStepAsync(
                    principal, project, flowRun.Id, lostLaunch,
                    $"Step '{step.Name}' lost the session agent '{current.Performer}' was launched in across a daemon restart (session {Ids.Short(lostOnRetry.Handle.Id)}, which ended on its retry without an answer), so the usage of its retry was not observed; the usage of its turns before the retry is recorded.",
                    FlowRunLevers.PerformAgain(step.Name),
                    lostOnRetry.Earlier,
                    cancellationToken);
                return null;
            }

            if (found is not ReattachedSession live
                || current is not { SpawnedAt: DateTimeOffset spawnedAt, AgentHash: string agentHash, Model: ModelSpec model })
            {
                // A session the executor did not say it no longer holds may still be running.
                if (!settled && current.SessionId is Guid left)
                {
                    await StopSessionAsync(new SessionHandle(left, current.Performer));
                }

                string which = current switch
                {
                    { SessionId: Guid held, AgentHash: not null, Model: not null } => settled
                        ? $"session {Ids.Short(held)}, which the executor no longer holds"
                        : $"session {Ids.Short(held)}, which could not be reattached",
                    { SessionId: Guid held } => $"session {Ids.Short(held)}, whose launch recorded no agent hash and model spec to record its answer with",
                    _ => "a session the daemon stopped before it was recorded",
                };
                string lost = $"Step '{step.Name}' lost the session agent '{current.Performer}' was launched in {lostWhen} ({which}), so its usage was not {unobserved}.";
                if (current.Group is null)
                {
                    await PauseAsync(principal, project, flowRun.Id, lost, FlowRunLevers.PerformAgain(step.Name), cancellationToken);
                }
                else
                {
                    // A member that lost its session ends without an answer, and the members after it still run.
                    await RecordAsync(flowRun.Id, () => flowRuns.UnansweredAsync(
                        principal, project, flowRun.Id, step.Name, current.Performer, lost, usage: null, session: null, promptHash: null, transcriptHash: null, cancellationToken), cancellationToken);
                }

                return null;
            }

            var launched = new Launched(step.Name, current.Performer, agentHash, model, ceiling: null) { Session = live.Handle, Recorded = true, Group = current.Group };

            // The answer is checked against the agent the session was spawned with, however the agent
            // was published since: the one whose content hash the launch recorded.
            Definition? spawnedWith = await definitions.ResolveAgentByHashAsync(principal, project, agentHash, cancellationToken);
            if (spawnedWith is null)
            {
                var spend = new AgentStepSpend();
                if (live.Attempt > 1)
                {
                    spend.Add(live.Earlier);
                }

                spend.Add(await StopSessionAsync(live.Handle));
                await PauseAgentStepAsync(
                    principal, project, flowRun.Id, launched,
                    $"Step '{step.Name}' reattached the session agent '{current.Performer}' was launched in {lostWhen} (session {Ids.Short(live.Handle.Id)}), but the agent hash {agentHash} its launch recorded resolves to no agent definition, so its answer could not be checked against the agent's answer schema and the session was stopped.{CostUnreported(spend, ceiling: null)}",
                    FlowRunLevers.PerformAgain(step.Name),
                    spend.Reported,
                    cancellationToken);
                return null;
            }

            AgentDefinition agent = AgentDefinition.FromJson(spawnedWith.Content);
            using var ended = new CancellationTokenSource();
            Watch(flowRun.Id, ended);

            // A session that finished while no daemon ran is collected however long ago it launched;
            // only the wall-clock limit is left out of what bounds that collect.
            using var finishedCollect = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ended.Token);
            try
            {
                // A launch has a write after the watch that a pause refuses; a reattach has none, so a
                // pause or stop saved between this advance's read and the watch is read for here.
                FlowRun? now = await flowRuns.ShowAsync(principal, project, flowRun.Id, cancellationToken);
                if (now is not { Status: FlowRunStatus.Running } || VisitOf(now, step.Name) is not { AwaitsLaunchedSession: true, SessionId: Guid awaited } || awaited != live.Handle.Id)
                {
                    await ended.CancelAsync();
                }

                return await RunAgentStepAsync(
                    principal, project, flowRun.Id, step, launched, agentStepLimit - (clock.GetUtcNow() - spawnedAt),
                    (spend, bounded) => AgentStep.ReattachAsync(executor, live, agent, current.Skills, spend, cancellationToken, finishedCollect.Token, bounded),
                    ended.Token,
                    cancellationToken);
            }
            finally
            {
                Unwatch(flowRun.Id, ended);
            }
        }
        catch (Exception) when (!restarted && launch is Guid kept && !cancellationToken.IsCancellationRequested)
        {
            Launching(kept, here: true);
            throw;
        }
        finally
        {
            if (launch is Guid issued)
            {
                await EndSessionTokensAsync(issued, cancellationToken);
            }
        }
    }

    /// <summary>
    /// Runs the launched agent step through <paramref name="runAgentStep"/>, bounded by the daemon stop, the
    /// wall-clock limit, of which <paramref name="limitLeft"/> is left, and <paramref name="ended"/>,
    /// which a person's pause or stop cancels, and records its answer, or pauses; null when it
    /// recorded no answer. What the agent step spent is recorded however it ends, except at a daemon stop.
    /// </summary>
    private async Task<Recording?> RunAgentStepAsync(
        Principal principal,
        string project,
        Guid flowRunId,
        FlowStep step,
        Launched launched,
        TimeSpan limitLeft,
        Func<AgentStepSpend, CancellationToken, Task<AgentStepOutcome>> runAgentStep,
        CancellationToken ended,
        CancellationToken cancellationToken)
    {
        using var limit = new CancellationTokenSource(limitLeft > TimeSpan.Zero ? limitLeft : Timeout.InfiniteTimeSpan, clock);
        if (limitLeft <= TimeSpan.Zero)
        {
            await limit.CancelAsync();
        }

        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token, ended);
        var spend = new AgentStepSpend();
        AgentStepOutcome outcome;
        try
        {
            outcome = await runAgentStep(spend, bounded.Token);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception failure) when (ended.IsCancellationRequested)
        {
            // A person paused or stopped the flow run, so the agent step stopped its session; nothing is
            // recorded on the visit, but what the session spent is.
            logger.LogInformation(
                "The agent step of step '{Step}' on flow run {FlowRun} ended because a person paused or stopped the flow run: {Failure}",
                step.Name, Ids.Short(flowRunId), failure.Message);
            await KeepUsageAsync(principal, project, flowRunId, launched, spend.Reported, cancellationToken);
            return null;
        }
        catch (Exception failure) when (limit.IsCancellationRequested)
        {
            // The agent step wraps the cancellation when stopping the session failed too; the limit is still the cause.
            string stopped = failure switch
            {
                OperationCanceledException => "so its session was stopped",
                AggregateException => $"and stopping its session failed: {failure.Message}",
                _ => $"and it failed as it was cancelled: {failure.Message}",
            };
            await PauseAgentStepAsync(
                principal, project, flowRunId, launched,
                $"Step '{step.Name}' ran past the wall-clock limit of {Durations.Describe(agentStepLimit)} for one agent step, {stopped}.{CostUnreported(spend, launched.Ceiling)}",
                FlowRunLevers.PerformAgain(step.Name),
                spend.Reported,
                cancellationToken);
            return null;
        }
        catch (Exception failure)
        {
            await PauseAgentStepAsync(
                principal, project, flowRunId, launched,
                $"Step '{step.Name}' got no answer from agent '{launched.Agent}': {failure.Message}{CostUnreported(spend, launched.Ceiling)}",
                FlowRunLevers.PerformAgain(step.Name),
                spend.Reported,
                cancellationToken);
            return null;
        }

        // The session is stopped once: before the pause whose reason says it was stopped, and after
        // the recording for every other outcome.
        bool sessionStopped = false;
        try
        {
            switch (outcome)
            {
                case AgentStepOutcome.Answered answered:
                    JsonElement answer = Parse(answered.Answer);
                    if (recordingAnswer is { } recording)
                    {
                        await recording(flowRunId, step.Name, cancellationToken);
                    }

                    FlowRun recorded;
                    try
                    {
                        recorded = await RecordAsync(flowRunId, () => flowRuns.RecordAnswerAsync(
                            principal,
                            project,
                            flowRunId,
                            step.Name,
                            launched.Agent,
                            answered.Session.Id,
                            launched.AgentHash,
                            launched.Model,
                            answer,
                            answered.Usage,
                            answered.Hashes?.Prompt,
                            answered.Hashes?.Transcript,
                            cancellationToken), cancellationToken);
                    }
                    catch (DomainException refused) when (!cancellationToken.IsCancellationRequested)
                    {
                        await SettleRefusedAsync(principal, project, flowRunId, launched, answered.Usage, refused, cancellationToken);
                        return null;
                    }

                    return new Recording(recorded, answer);
                case AgentStepOutcome.Paused paused:
                    await PauseAgentStepAsync(principal, project, flowRunId, launched, paused.Reason, paused.Lever, paused.Usage, paused.Hashes, cancellationToken);
                    return null;
                case AgentStepOutcome.SkillsChanged changed:
                    sessionStopped = true;
                    await StopSessionAsync(changed.Session);
                    await PauseAgentStepAsync(
                        principal, project, flowRunId, launched,
                        $"Step '{step.Name}' did not resume the session agent '{launched.Agent}' was launched in (session {Ids.Short(changed.Session.Id)}) to retry its missing or invalid answer, "
                            + $"because {string.Join("; and ", changed.Changes)}; the session was stopped, and performing the step again gives a new session each skill's current content.",
                        FlowRunLevers.PerformAgain(step.Name),
                        changed.Usage,
                        changed.Hashes,
                        cancellationToken);
                    return null;
                default:
                    throw new InvalidOperationException($"An agent step ended in an outcome the runner does not know: {outcome.GetType().Name}.");
            }
        }
        finally
        {
            if (!sessionStopped)
            {
                await StopSessionAsync(outcome.Session);
            }
        }
    }

    /// <summary>
    /// What a pause reason adds when the session reported usage for its attempt in progress without
    /// its cost: that no cost is recorded for that attempt, and, when this daemon launched it, the
    /// cost ceiling it ran under, which bounds what it may have spent. Nothing when every reported
    /// attempt carried its cost.
    /// </summary>
    private static string CostUnreported(AgentStepSpend spend, decimal? ceiling) => (spend.CostUnreported, ceiling) switch
    {
        (false, _) => string.Empty,
        (true, decimal known) => $" The session did not report the cost of its attempt in progress, so none is recorded for it; the spawn ran under a cost ceiling of {Dollars(known)}.",
        (true, null) => " The session did not report the cost of its attempt in progress, so none is recorded for it.",
    };

    /// <summary>
    /// The agent step a flow run's step launched: its step and agent, the agent hash and model spec its
    /// answer is recorded with, the cost ceiling its spawn carried when this daemon launched it, the
    /// session its spawn returned once it has, and whether the flow run recorded that session, which is
    /// when the visit expects it.
    /// </summary>
    private sealed class Launched(string step, string agent, string agentHash, ModelSpec model, decimal? ceiling)
    {
        public string Step { get; } = step;

        public string Agent { get; } = agent;

        public string AgentHash { get; } = agentHash;

        public ModelSpec Model { get; } = model;

        public decimal? Ceiling { get; } = ceiling;

        public SessionHandle? Session { get; set; }

        public bool Recorded { get; set; }

        /// <summary>The group step whose visit the launched step is a member of, or null when it is no member.</summary>
        public string? Group { get; init; }
    }

    /// <summary>
    /// Pauses the flow run for an agent step that gave no answer, recording the <paramref name="usage"/> it
    /// reported. An agent step whose session the flow run recorded pauses only while the visit still expects
    /// that session; when the pause is refused, what it spent is settled as a refused answer's is.
    /// </summary>
    private Task PauseAgentStepAsync(
        Principal principal,
        string project,
        Guid flowRunId,
        Launched launched,
        string reason,
        string lever,
        Measurement? usage,
        CancellationToken cancellationToken) =>
        PauseAgentStepAsync(principal, project, flowRunId, launched, reason, lever, usage, hashes: null, cancellationToken);

    /// <summary>
    /// Pauses the flow run for an agent step as the overload without <paramref name="hashes"/> does,
    /// recording the hashes of the session's prompt and transcript that an agent step that paused
    /// after its retry collected. They are recorded only with the session the flow run recorded.
    /// </summary>
    private async Task PauseAgentStepAsync(
        Principal principal,
        string project,
        Guid flowRunId,
        Launched launched,
        string reason,
        string lever,
        Measurement? usage,
        SessionFileHashes? hashes,
        CancellationToken cancellationToken)
    {
        Guid? session = launched is { Recorded: true, Session: { } held } ? held.Id : null;
        SessionFileHashes? recorded = session is null ? null : hashes;
        try
        {
            // A member that ends without an answer pauses nothing: it keeps what it spent on its own visit, and the
            // members after it still run before its group pauses.
            _ = launched.Group is null
                ? await RecordAsync(flowRunId, () => flowRuns.PauseAsync(principal, project, flowRunId, reason, lever, usage, session, recorded?.Prompt, recorded?.Transcript, cancellationToken), cancellationToken)
                : await RecordAsync(flowRunId, () => flowRuns.UnansweredAsync(
                    principal, project, flowRunId, launched.Step, launched.Agent, reason, usage, session, recorded?.Prompt, recorded?.Transcript, cancellationToken), cancellationToken);
        }
        catch (DomainException refused) when (!cancellationToken.IsCancellationRequested)
        {
            await SettleRefusedAsync(principal, project, flowRunId, launched, usage, refused, cancellationToken);
        }
    }

    /// <summary>
    /// An agent step whose answer or pause the flow run's rules refused. When the flow run is no longer running
    /// (a person paused or stopped it while the agent worked), or its visit no longer expects the
    /// session (a resume came after the launch, and its own pass performs the step again), only what
    /// the agent step spent is recorded. Otherwise the flow run pauses quoting the rule, carrying that
    /// usage, so a running flow run is never left with no worker and no pause.
    /// </summary>
    private async Task SettleRefusedAsync(
        Principal principal,
        string project,
        Guid flowRunId,
        Launched launched,
        Measurement? usage,
        DomainException refused,
        CancellationToken cancellationToken)
    {
        FlowRun? now = await flowRuns.ShowAsync(principal, project, flowRunId, cancellationToken);
        if (now is { Status: FlowRunStatus.Running } && !NoLongerExpected(now, launched))
        {
            try
            {
                await RecordAsync(flowRunId, () => flowRuns.PauseAsync(
                    principal, project, flowRunId,
                    $"Flow run could not go on from step '{now.CurrentStep}': {refused.Message}",
                    FlowRunLevers.PerformAgain(now.CurrentStep),
                    usage,
                    session: null,
                    cancellationToken), cancellationToken);
                return;
            }
            catch (DomainException pauseRefused)
            {
                logger.LogError(pauseRefused, "Flow run {FlowRun} could neither record its agent step nor pause: {Rule}", Ids.Short(flowRunId), refused.Message);
                LeftUnpaused(flowRunId, refused.Message);
            }
        }
        else
        {
            logger.LogInformation("The agent step of step '{Step}' on flow run {FlowRun} records only what it spent: {Rule}", launched.Step, Ids.Short(flowRunId), refused.Message);
        }

        await KeepUsageAsync(principal, project, flowRunId, launched, usage, cancellationToken);
    }

    /// <summary>Whether the flow run's current visit to the launched step has moved past the launched session.</summary>
    private static bool NoLongerExpected(FlowRun flowRun, Launched launched) =>
        launched.Session is { } session
        && VisitOf(flowRun, launched.Step) is { Kind: StepKind.AgentStep } current
        && (current.ResumedAt is not null || current.SessionId is Guid held && held != session.Id);

    /// <summary>
    /// Records what an agent step spent when neither its answer nor its pause was recorded. There is
    /// nothing to record when the agent step reported nothing; a refusal is logged, since the flow run is
    /// as it should be and only the usage is lost.
    /// </summary>
    private async Task KeepUsageAsync(
        Principal principal, string project, Guid flowRunId, Launched launched, Measurement? usage, CancellationToken cancellationToken)
    {
        if (usage is null || launched.Session is not { } session)
        {
            return;
        }

        try
        {
            await RecordAsync(flowRunId, () => flowRuns.RecordUsageAsync(principal, project, flowRunId, launched.Step, launched.Agent, session.Id, usage, cancellationToken), cancellationToken);
        }
        catch (DomainException refused) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(refused, "Flow run {FlowRun} could not record what the agent step of step '{Step}' spent.", Ids.Short(flowRunId), launched.Step);
        }
    }

    /// <summary>
    /// Remembers a launch this runner made while its agent step may yet fail before recording its
    /// answer or its pause, or forgets it once one of them is recorded.
    /// </summary>
    private void Launching(Guid launch, bool here)
    {
        lock (gate)
        {
            _ = here ? launchedHere.Add(launch) : launchedHere.Remove(launch);
        }
    }

    /// <summary>
    /// Lets a person's pause or stop of the flow run end the agent step <paramref name="ended"/> bounds, beside any other
    /// member of the same group visit in progress; at once when the worker is already ending the members it runs.
    /// </summary>
    private void Watch(Guid flowRunId, CancellationTokenSource ended)
    {
        lock (gate)
        {
            if (workers.TryGetValue(flowRunId, out Worker? worker))
            {
                worker.AgentStepsInProgress.Add(ended);
                if (worker.EndingMembers)
                {
                    ended.Cancel();
                }
            }
        }
    }

    private void Unwatch(Guid flowRunId, CancellationTokenSource ended)
    {
        lock (gate)
        {
            if (workers.TryGetValue(flowRunId, out Worker? worker))
            {
                worker.AgentStepsInProgress.Remove(ended);
            }
        }
    }

    /// <summary>
    /// Ends every member of the group visit the flow run's worker runs: those in progress now, and any that starts its
    /// agent step before <see cref="EndedMembers"/> is called, as a person's pause or stop would.
    /// </summary>
    private void EndMembers(Guid flowRunId)
    {
        lock (gate)
        {
            if (workers.TryGetValue(flowRunId, out Worker? worker))
            {
                worker.EndingMembers = true;
                EndAgentSteps(worker);
            }
        }
    }

    /// <summary>Lets a member's agent step start again without being ended at once, once its group visit's pass is over.</summary>
    private void EndedMembers(Guid flowRunId)
    {
        lock (gate)
        {
            if (workers.TryGetValue(flowRunId, out Worker? worker))
            {
                worker.EndingMembers = false;
            }
        }
    }

    /// <summary>
    /// Makes one recording on the flow run through <paramref name="write"/> once every recording the flow run's worker
    /// began before it has been made, so the members of a group visit running at the same time record their spawns,
    /// sessions, answers, usage, and pauses one at a time, each against the flow run as the one before it left it.
    /// <paramref name="cancellationToken"/> ends the wait for its turn; the write honours the token it was built with.
    /// </summary>
    private async Task<T> RecordAsync<T>(Guid flowRunId, Func<Task<T>> write, CancellationToken cancellationToken)
    {
        RecordingTurns? turns;
        lock (gate)
        {
            turns = workers.GetValueOrDefault(flowRunId)?.Recordings;
        }

        return turns is null
            ? await write()
            : await turns.TakeAsync(write, cancellationToken);
    }

    /// <summary>Lets a person's stop of the flow run cancel the system step <paramref name="stopped"/> bounds, at once when the stop is already saved.</summary>
    private void WatchSystemStep(Guid flowRunId, CancellationTokenSource stopped)
    {
        lock (gate)
        {
            if (workers.TryGetValue(flowRunId, out Worker? worker))
            {
                worker.Acting = stopped;
                if (worker.Stopping)
                {
                    stopped.Cancel();
                }
            }
        }
    }

    private void UnwatchSystemStep(Guid flowRunId, CancellationTokenSource stopped)
    {
        lock (gate)
        {
            if (workers.TryGetValue(flowRunId, out Worker? worker) && ReferenceEquals(worker.Acting, stopped))
            {
                worker.Acting = null;
            }
        }
    }

    /// <summary>
    /// What is left of the budgets an agent step is performed under. <see cref="Spent"/> is the reason an
    /// agent step may not be performed because a budget is spent, or null when none is;
    /// <see cref="Ceiling"/> is the cost ceiling its spawn carries otherwise.
    /// </summary>
    private readonly record struct Budget(string? Spent, decimal Ceiling);

    /// <summary>
    /// The budgets an agent step is performed under: the flow run's own recorded cost against its flow's
    /// budget, then, for a flow run with a parent, the recorded cost of every flow run of its chain against
    /// the budget of the flow its root flow run follows. Either reached is the reason no agent step is
    /// performed; otherwise the ceiling is the smaller of the two remainders. The chain is summed by
    /// reading its flow runs, which all run on this flow run's parcel.
    /// </summary>
    private async Task<Budget> BudgetAsync(
        Principal principal, string project, FlowRun flowRun, Flow flow, CancellationToken cancellationToken)
    {
        if (flowRun.Cost >= flow.Budget)
        {
            return new Budget(
                $"Flow run {Ids.Short(flowRun.Id)} has recorded a cost of {Dollars(flowRun.Cost)}, which reaches the budget of {Dollars(flow.Budget)} of flow '{flow.Name}'; a flow run performs no agent step once its recorded cost reaches its flow's budget.",
                0m);
        }

        decimal flowRunRemainder = flow.Budget - flowRun.Cost;

        // A flow run with no parent is its own chain, already held to its own flow's budget above.
        if (flowRun.ParentFlowRunId is null)
        {
            return new Budget(null, flowRunRemainder);
        }

        IReadOnlyList<FlowRun> chain = await flowRuns.ChainOfAsync(principal, project, flowRun, cancellationToken);
        FlowRun root = chain.FirstOrDefault(f => f.Id == flowRun.RootFlowRunId)
            ?? throw new DomainException($"Flow run {Ids.Short(flowRun.Id)} names flow run {Ids.Short(flowRun.RootFlowRunId)} as the root of its chain, which its parcel does not hold.");
        Flow rootFlow = await flowRuns.FlowOfAsync(principal, project, root, cancellationToken);
        decimal chainCost = chain.Sum(f => f.Cost);
        return chainCost >= rootFlow.Budget
            ? new Budget(
                $"The chain of flow run {Ids.Short(flowRun.Id)}, rooted at flow run {Ids.Short(root.Id)}, has recorded a cost of {Dollars(chainCost)} across its flow runs, which reaches the budget of {Dollars(rootFlow.Budget)} of flow '{rootFlow.Name}' that its root flow run follows; a chain performs no agent step once its recorded cost reaches that budget.",
                0m)
            : new Budget(null, Math.Min(flowRunRemainder, rootFlow.Budget - chainCost));
    }

    private static string Dollars(decimal amount) => string.Create(CultureInfo.InvariantCulture, $"${amount:0.00##}");

    /// <summary>
    /// The system step's part of a step: dispatches it under a dispatch id recorded on the flow run
    /// before the call, and records its answer as that dispatch's outcome, a result to route on or a
    /// pause; null when nothing is to be routed. A visit holding a dispatch with no outcome and no
    /// resume since (a daemon restart found it, or it answered running) is asked its status instead:
    /// running leaves it for the outcome command, done and paused are recorded as a dispatch's answer
    /// would be, and unknown dispatches it again under the same id. A visit holding a dispatch a
    /// resume replaced has that dispatch stopped before it is dispatched under a new id.
    /// </summary>
    private async Task<Recording?> DispatchSystemStepAsync(
        Principal principal, string project, FlowRun flowRun, Flow flow, FlowStep step, FlowRunStepEntry current, CancellationToken cancellationToken)
    {
        SystemStepAnswer? answer = null;
        Guid dispatchId;
        if (current is { AwaitsDispatch: true, DispatchId: Guid awaited })
        {
            dispatchId = awaited;
            Called<SystemStepStatus> asked = await CallWatchedAsync(
                flowRun.Id, step, token => systemSteps.StatusAsync(project, step, current.Performer, awaited, token), cancellationToken);
            switch (asked)
            {
                case { Stopped: true }:
                    return null;
                case { Failure: { } failure }:
                    await PauseAsync(
                        principal, project, flowRun.Id,
                        $"Step '{step.Name}' could not ask the system step '{current.Performer}' where dispatch {Ids.Short(awaited)} stands: {failure.Message}",
                        FlowRunLevers.PerformAgain(step.Name),
                        cancellationToken);
                    return null;
                case { Value: SystemStepStatus.Running }:
                    logger.LogInformation(
                        "Dispatch {Dispatch} of step '{Step}' on flow run {FlowRun} is still running; its outcome is recorded under its id.",
                        Ids.Short(awaited), step.Name, Ids.Short(flowRun.Id));
                    return null;
                case { Value: SystemStepStatus.Done done }:
                    answer = new SystemStepAnswer.Done(done.Result);
                    break;
                case { Value: SystemStepStatus.Paused paused }:
                    answer = new SystemStepAnswer.Paused(paused.Reason, paused.Lever);
                    break;
                case { Value: SystemStepStatus.Unknown }:
                    // The step does not know the dispatch, so it is dispatched again under the same id.
                    break;
                default:
                    throw new InvalidOperationException($"A system step answered a status the runner does not know: {asked.Value?.GetType().Name}.");
            }
        }
        else
        {
            if (current is { HoldsDispatch: true, DispatchId: Guid replaced }
                && !await StopReplacedDispatchAsync(principal, project, flowRun.Id, step, current.Performer, replaced, cancellationToken))
            {
                return null;
            }

            flowRun = await RecordAsync(flowRun.Id, () => flowRuns.DispatchedAsync(principal, project, flowRun.Id, step.Name, cancellationToken), cancellationToken);
            dispatchId = flowRun.Current?.DispatchId
                ?? throw new DomainException($"Flow run {Ids.Short(flowRun.Id)} recorded no dispatch id for step '{step.Name}'.");
        }

        if (answer is null)
        {
            var request = new SystemStepDispatch(
                principal, project, flowRun.Id, flowRun.ParcelId, flow, step,
                Resumed: current.ResumedAt is not null,
                Visit: flowRun.Position.VisitsTo(step.Name),
                DispatchId: dispatchId,
                WorkPath: home.FlowRunWorkPath(project, flowRun.Id),
                Answer: current.ResumeAnswer,
                Spawns: flowRun.Position.Spawns);
            Called<SystemStepAnswer> dispatched = await CallWatchedAsync(
                flowRun.Id, step, token => systemSteps.DispatchAsync(request, token), cancellationToken);
            switch (dispatched)
            {
                case { Stopped: true }:
                    // The stop ended the call, which does not end the dispatch: the step may have
                    // answered running as the stop arrived, or started work the call's token does not
                    // bound. The stopped flow run's advance tells the step to stop the dispatch it holds.
                    return null;
                case { Failure: { } failure }:
                    await PauseAsync(
                        principal, project, flowRun.Id,
                        $"Step '{step.Name}' could not complete the system step '{step.SystemStep}': {failure.Message}",
                        FlowRunLevers.PerformAgain(step.Name),
                        cancellationToken);
                    return null;
                default:
                    answer = dispatched.Value;
                    break;
            }
        }

        switch (answer)
        {
            case SystemStepAnswer.Done done:
                FlowRun? recorded = await RecordDispatchOutcomeAsync(principal, project, flowRun.Id, dispatchId, done, cancellationToken);
                return recorded is null ? null : new Recording(recorded, done.Result);
            case SystemStepAnswer.Paused paused:
                await RecordDispatchOutcomeAsync(principal, project, flowRun.Id, dispatchId, paused, cancellationToken);
                return null;
            case SystemStepAnswer.Running:
                logger.LogInformation(
                    "Step '{Step}' on flow run {FlowRun} answered running under dispatch {Dispatch}; its outcome is recorded under that id.",
                    step.Name, Ids.Short(flowRun.Id), Ids.Short(dispatchId));
                return null;
            default:
                throw new InvalidOperationException($"A system step answered in a way the runner does not know: {answer?.GetType().Name}.");
        }
    }

    /// <summary>
    /// Records a dispatch's answer as its outcome and returns the flow run as it left it. When the
    /// outcome command recorded an outcome under the same dispatch first (a step that recorded its
    /// outcome while the daemon asked its status, say), the answer is not recorded again and null is
    /// returned: the command's own advance, folded into this worker, routes what it recorded. When a
    /// person paused and resumed the flow run while the call ran, the resume replaced the dispatch, so
    /// its answer is not recorded and null is returned: the resume's advance, folded into this worker,
    /// dispatches the step again under a new id. Any other refusal is thrown, as a refused recording
    /// always is.
    /// </summary>
    private async Task<FlowRun?> RecordDispatchOutcomeAsync(
        Principal principal, string project, Guid flowRunId, Guid dispatchId, SystemStepAnswer outcome, CancellationToken cancellationToken)
    {
        try
        {
            return await RecordAsync(flowRunId, () => flowRuns.RecordOutcomeAsync(principal, project, flowRunId, dispatchId, outcome, cancellationToken), cancellationToken);
        }
        catch (DomainException) when (!cancellationToken.IsCancellationRequested)
        {
            FlowRun? now = await flowRuns.ShowAsync(principal, project, flowRunId, cancellationToken);
            switch (now)
            {
                case { Current: { DispatchId: Guid held } entry } when held == dispatchId && (entry.IsRecorded || entry.DispatchOutcomeAt is not null):
                    logger.LogInformation(
                        "Dispatch {Dispatch} of step '{Step}' on flow run {FlowRun} already holds its outcome, so its answer is not recorded again.",
                        Ids.Short(dispatchId), entry.Step, Ids.Short(flowRunId));
                    return null;
                case { Status: FlowRunStatus.Running, Current: { DispatchId: Guid held, ResumedSinceDispatch: true } entry } when held == dispatchId && entry.HoldsDispatch:
                    logger.LogInformation(
                        "Dispatch {Dispatch} of step '{Step}' on flow run {FlowRun} was replaced by a resume while it ran, so its answer is not recorded and the step is dispatched again.",
                        Ids.Short(dispatchId), entry.Step, Ids.Short(flowRunId));
                    return null;
                default:
                    throw;
            }
        }
    }

    /// <summary>
    /// What a call on a system step came to: its <see cref="Value"/>, the <see cref="Failure"/> it
    /// threw, or <see cref="Stopped"/> when a person's stop of the flow run ended it, so it records nothing.
    /// </summary>
    private readonly record struct Called<T>(T? Value, Exception? Failure, bool Stopped);

    /// <summary>Makes a call on the system step of <paramref name="step"/> that a person's stop, saved before the call starts or while it runs, cancels.</summary>
    private async Task<Called<T>> CallWatchedAsync<T>(
        Guid flowRunId, FlowStep step, Func<CancellationToken, ValueTask<T>> call, CancellationToken cancellationToken)
    {
        using var stopped = new CancellationTokenSource();
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stopped.Token);
        WatchSystemStep(flowRunId, stopped);
        try
        {
            T value = await call(bounded.Token);
            if (!stopped.IsCancellationRequested)
            {
                return new Called<T>(value, null, Stopped: false);
            }

            // Stopped as the call finished: what it found is not recorded on a stopped flow run.
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception failure) when (stopped.IsCancellationRequested)
        {
            logger.LogInformation(
                "The system step '{SystemStep}' of step '{Step}' on flow run {FlowRun} ended because a person stopped the flow run; it records nothing: {Failure}",
                step.SystemStep, step.Name, Ids.Short(flowRunId), failure.Message);
        }
        catch (Exception failure)
        {
            return new Called<T>(default, failure, Stopped: false);
        }
        finally
        {
            UnwatchSystemStep(flowRunId, stopped);
        }

        return new Called<T>(default, null, Stopped: true);
    }

    /// <summary>
    /// Stops the dispatch <paramref name="replaced"/> that a resume replaces, which holds no outcome,
    /// before the step is dispatched again under a new id, so the step does not run twice. True when
    /// the step stopped it; a stop that fails pauses the flow run rather than dispatch the step beside
    /// a dispatch that would not stop, and its resume asks the stop again.
    /// </summary>
    private async Task<bool> StopReplacedDispatchAsync(
        Principal principal, string project, Guid flowRunId, FlowStep step, string systemStep, Guid replaced, CancellationToken cancellationToken)
    {
        try
        {
            await systemSteps.StopAsync(systemStep, replaced, cancellationToken);
            return true;
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception failure)
        {
            await PauseAsync(
                principal, project, flowRunId,
                $"Step '{step.Name}' could not stop dispatch {Ids.Short(replaced)} of the system step '{systemStep}', which the resume replaces, so it was not dispatched again: {failure.Message}",
                FlowRunLevers.PerformAgain(step.Name),
                cancellationToken);
            return false;
        }
    }

    /// <summary>
    /// Tells the system step of a stopped flow run's current visit to stop the dispatch it holds with
    /// no outcome and no call in progress (it answered running, or a person paused the flow run while
    /// it ran, or the stop ended its dispatch call), before the worker returns and so before the module
    /// feed delivers the stop; it records nothing for the step. A dispatch this worker already told to stop, on an earlier pass
    /// over the stopped flow run, is passed over. A stop that fails is logged, since the flow run's stop
    /// is already recorded.
    /// </summary>
    private async Task StopHeldDispatchAsync(FlowRun flowRun, CancellationToken cancellationToken)
    {
        if (flowRun is not { Status: FlowRunStatus.Stopped, Current: { HoldsDispatch: true, DispatchId: Guid held } entry })
        {
            return;
        }

        lock (gate)
        {
            if (workers.TryGetValue(flowRun.Id, out Worker? worker))
            {
                if (worker.StoppedDispatch == held)
                {
                    return;
                }

                worker.StoppedDispatch = held;
            }
        }

        try
        {
            await systemSteps.StopAsync(entry.Performer, held, cancellationToken);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception failure)
        {
            logger.LogError(
                failure, "Stopping dispatch {Dispatch} of the system step '{SystemStep}' on stopped flow run {FlowRun} failed.",
                Ids.Short(held), entry.Performer, Ids.Short(flowRun.Id));
        }
    }

    /// <summary>Applies the interpreter's next move for the recorded answer or result; true when the flow run entered another step.</summary>
    private async Task<bool> RouteAsync(
        Principal principal, string project, FlowRun flowRun, Flow flow, FlowStep step, JsonElement recorded, CancellationToken cancellationToken)
    {
        using JsonDocument document = JsonSerializer.SerializeToDocument(recorded);
        FlowRunMove move = Interpreter.Decide(flow, flowRun.Position, document);
        switch (move)
        {
            case FlowRunMove.GoTo goTo:
                await RecordAsync(flowRun.Id, () => flowRuns.StartStepAsync(principal, project, flowRun.Id, goTo.Step, cancellationToken), cancellationToken);
                return true;
            case FlowRunMove.End end:
                await RecordAsync(flowRun.Id, () => flowRuns.EndAsync(principal, project, flowRun.Id, end.Outcome, end.Closes, cancellationToken), cancellationToken);
                return false;
            case FlowRunMove.Pause pause:
                await PauseAsync(principal, project, flowRun.Id, pause.Reason, FlowRunLevers.PerformAgain(step.Name), cancellationToken);
                return false;
            default:
                throw new InvalidOperationException($"The interpreter returned a move the runner does not know: {move.GetType().Name}.");
        }
    }

    private async Task PauseAsync(Principal principal, string project, Guid flowRunId, string reason, string lever, CancellationToken cancellationToken)
    {
        if (pausing is { } pause)
        {
            await pause(flowRunId, cancellationToken);
        }

        await RecordAsync(flowRunId, () => flowRuns.PauseAsync(principal, project, flowRunId, reason, lever, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// A recording the flow run's rules refused. When the flow run is no longer running (stopped while
    /// its step was performed, say) nothing more is recorded; otherwise it pauses quoting the rule,
    /// so a running flow run is never left with no worker and no pause.
    /// </summary>
    private async Task PauseOnRefusalAsync(Principal principal, string project, FlowRun flowRun, DomainException refused, CancellationToken cancellationToken)
    {
        FlowRun? now = await flowRuns.ShowAsync(principal, project, flowRun.Id, cancellationToken);
        if (now is not { Status: FlowRunStatus.Running })
        {
            logger.LogInformation("Flow run {FlowRun} is no longer running, so its step records nothing: {Rule}", Ids.Short(flowRun.Id), refused.Message);
            return;
        }

        try
        {
            await PauseAsync(
                principal, project, flowRun.Id,
                $"Flow run could not go on from step '{now.CurrentStep}': {refused.Message}",
                FlowRunLevers.PerformAgain(now.CurrentStep),
                cancellationToken);
        }
        catch (DomainException pauseRefused)
        {
            logger.LogError(pauseRefused, "Flow run {FlowRun} could neither record its step nor pause: {Rule}", Ids.Short(flowRun.Id), refused.Message);
            LeftUnpaused(flowRun.Id, refused.Message);
        }
    }

    /// <summary>
    /// Ends an agent step's session once its outcome is in hand, since a resume performs the step
    /// again with a new spawn. Like the agent step's own stop after a failure, it takes a bounded
    /// token of its own rather than the worker's, so a daemon stop does not leave the session open.
    /// Returns what the stop reports for the attempt in progress, or null when it reports none or fails.
    /// </summary>
    private async Task<StopReport?> StopSessionAsync(SessionHandle session)
    {
        try
        {
            using var bounded = new CancellationTokenSource(AgentStep.StopGrace);
            return await executor.StopAsync(session, bounded.Token);
        }
        catch (Exception failure)
        {
            logger.LogWarning(failure, "Stopping session {Session} for agent '{Agent}' failed.", session.Id, session.Agent);
            return null;
        }
    }

    private static JsonElement Parse(string answer)
    {
        using JsonDocument document = JsonDocument.Parse(answer);
        return document.RootElement.Clone();
    }

    private sealed class Worker
    {
        /// <summary>Completes when this worker stops advancing the flow run.</summary>
        public Task Idle { get; set; } = Task.CompletedTask;

        /// <summary>Another request arrived while this worker ran, so it reads the flow run once more before it finishes.</summary>
        public bool Again { get; set; }

        /// <summary>
        /// Cancelled by a person's pause or stop to end the agent steps this worker runs: the one in progress, or each
        /// member of a group visit running at the same time; empty while it runs none.
        /// </summary>
        public HashSet<CancellationTokenSource> AgentStepsInProgress { get; } = [];

        /// <summary>
        /// The worker is ending the members of the group visit it runs, because a member paused the flow run, a person
        /// paused or stopped it, or a member failed, so a member that starts its agent step from now on is ended at once.
        /// </summary>
        public bool EndingMembers { get; set; }

        /// <summary>The turns the worker's recordings on the flow run take, one at a time.</summary>
        public RecordingTurns Recordings { get; } = new();

        /// <summary>Cancelled by a person's stop to end the call on a system step this worker makes; null while it makes none.</summary>
        public CancellationTokenSource? Acting { get; set; }

        /// <summary>A person's stop of the flow run was saved, so a system step this worker starts from now on is cancelled at once.</summary>
        public bool Stopping { get; set; }

        /// <summary>
        /// The dispatch of the stopped flow run this worker already told its step to stop, so a later
        /// pass over the flow run does not tell it again; null while it has told none. It lives as long
        /// as the worker does.
        /// </summary>
        public Guid? StoppedDispatch { get; set; }

        /// <summary>
        /// The refusal that left the flow run running and unpaused on this pass, because its pause was refused too,
        /// which counts the pass as a failed advance; null while none did.
        /// </summary>
        public string? LeftUnpaused { get; set; }
    }

    /// <summary>
    /// The order a worker's recordings on its flow run are made in: each one waits for every one taken before it to
    /// finish, whether it succeeded or failed, so two members of a group visit never write the flow run at once. A
    /// recording whose wait is cancelled makes no write, and the recording taken after it still waits for every one
    /// taken before it.
    /// </summary>
    private sealed class RecordingTurns
    {
        private readonly Lock gate = new();
        private Task last = Task.CompletedTask;

        public async Task<T> TakeAsync<T>(Func<Task<T>> write, CancellationToken cancellationToken)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Task before;
            lock (gate)
            {
                before = last;
                last = done.Task;
            }

            try
            {
                await before.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                // The turn passes on only once the recording ahead of it has finished, so none runs beside it.
                _ = before.ContinueWith(_ => done.SetResult(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                throw;
            }

            try
            {
                return await write();
            }
            finally
            {
                done.SetResult();
            }
        }
    }

    /// <summary>A flow run whose last advance failed: its project, and whether the check has advanced it again since its first failure.</summary>
    private sealed class FailedAdvance(string project)
    {
        public string Project { get; } = project;

        public bool AdvancedAgain { get; set; }
    }
}
