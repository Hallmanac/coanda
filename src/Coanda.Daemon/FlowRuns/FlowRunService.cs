using System.Text.Json;
using Coanda.Core;
using Coanda.Core.Agents;
using Coanda.Core.Definitions;
using Coanda.Core.FlowRuns;
using Coanda.Core.FlowRuns.Events;
using Coanda.Core.Flows;
using Coanda.Core.Parcels;
using Coanda.Core.Parcels.Events;
using Coanda.Core.Projects;
using Coanda.Core.Registry;
using Coanda.Core.Types;
using Coanda.Daemon.Definitions;
using Coanda.Daemon.Modules;
using Coanda.Daemon.Parcels;
using Coanda.Daemon.Store;
using Coanda.Daemon.SystemSteps;
using Coanda.Daemon.Transport;
using Fisher;
using JasperFx;
using JasperFx.Events;
using JasperFx.Events.Documents;

namespace Coanda.Daemon.FlowRuns;

/// <summary>
/// The daemon's side of every flow run command and query: pass the registry for the method's own
/// entry, fetch for writing, ask <see cref="FlowRunDecider"/>, append, save. A new flow run takes the
/// flow that resolution returns for the project by name; an existing flow run keeps the version
/// whose hash it recorded.
/// </summary>
/// <remarks>
/// A parcel has at most one live flow run, and that holds when two starts race: a start appends
/// <see cref="ParcelFlowRunAttached"/> to the parcel stream in the same unit of work that starts the
/// flow run stream, through <c>FetchForWriting</c>, so the parcel stream's expected version guards it.
/// The loser of a race fails the version check, its flow run stream is never written, and it is
/// refused with the rule. A stage entry's start that loses its save reads the parcel again instead and
/// decides again: it starts nothing when the parcel has moved or migrated since the entry, is refused with
/// the rule when the parcel now holds another live flow run, and otherwise starts the flow run.
/// Ending and stopping append <see cref="ParcelFlowRunReleased"/> the same way,
/// and the end of a flow run whose flow declares a closing resolution appends the parcel's
/// <see cref="ParcelClosed"/> in that same save, running the gates the service is given, so the end,
/// the release, and the close are recorded together or not at all.
/// A resume hands the flow run to the <see cref="IFlowRunAdvancer"/>, when the service has one, so a
/// resumed flow run advances with no further command; a pause tells it to end the agent step the flow run is
/// running, and a stop to end the agent step or system step it is running, once the pause or stop is saved.
/// The service removes no worktree: a module that keeps one in the flow run's work path removes it on the
/// flow run's stopped delivery. Every write to an existing flow run, its end
/// and its stop among them, reads the flow run again when another write landed between its read and
/// its save, and decides again from what it read, so it refuses only with the rule that the flow run
/// as it now stands breaks. Beside the registry check, a principal resolved from a session token
/// (<see cref="Principal.Session"/>) records only on the flow run it is bound to, in that flow run's project,
/// while that flow run, as the write fetched it, still expects its launch, and starts no flow run. Nor does it
/// move, route, or end the flow run it is bound to: a step's entry, a group's members and join, a member's end
/// without an answer, a system step's dispatch, result, and outcome, a resume on an awaited event or derived parcels,
/// a yield, and a flow run's end are the daemon's own, and a session principal is refused each. Every other
/// principal, the runner's and the trigger loop's among them, passes those checks untouched.
/// Once events replicate, two more rules hold whoever asks, both read through the store: a start or a follow
/// on a claimed parcel is refused unless this node holds it (<see cref="ClaimDecider.RequireMayStart"/>), and
/// every write to a flow run another node started is refused naming that node, since its origin advances it
/// (<see cref="ImportedEvents"/>). The daemon's own stop of a flow run this node started on a parcel another
/// node's claim won is <see cref="YieldAsync"/>.
/// </remarks>
public sealed class FlowRunService(IDocumentStore store, TimeProvider clock, IFlowRunAdvancer? advancer = null, GateSet? gates = null)
{
    /// <summary>How many times a write reads the flow run and decides before a run of concurrent writes refuses it.</summary>
    private const int Attempts = 5;

    private readonly DefinitionResolver definitions = new(store);

    /// <summary>The gates a close at a flow run's end runs, the shipped set when the service is given none.</summary>
    private readonly GateSet gates = gates ?? GateSet.Shipped;

    public async Task<FlowRun> StartAsync(Principal principal, string project, Guid parcelId, string flowName, CancellationToken cancellationToken) =>
        await StartAsync(principal, project, parcelId, flowName, entryVersion: null, cancellationToken)
            ?? throw new InvalidOperationException("A start for no stage entry always starts a flow run or throws.");

    /// <summary>
    /// Starts the flow on the parcel for its entry into a stage at <paramref name="entryVersion"/> of its stream, or starts
    /// nothing and returns null when the parcel has moved or migrated since that entry, as the same write that would start the
    /// flow run reads it. The parcel stream's expected version guards the save, and a write that lands on the parcel's stream
    /// between that read and the save makes the start read the parcel again and decide again from what it reads: a move or a
    /// migration that landed makes it return null, since the move is an entry of its own, and any other write (a field set,
    /// for example) leaves it to start the flow run, unless the parcel now holds another live flow run, which the
    /// one-live-flow-run rule refuses. Only a run of <see cref="Attempts"/> concurrent writes refuses the start.
    /// </summary>
    public Task<FlowRun?> StartForEntryAsync(
        Principal principal, string project, Guid parcelId, string flowName, long entryVersion, CancellationToken cancellationToken) =>
        StartAsync(principal, project, parcelId, flowName, entryVersion, cancellationToken);

    private async Task<FlowRun?> StartAsync(
        Principal principal, string project, Guid parcelId, string flowName, long? entryVersion, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("flow-run.start", principal);
        RefuseSessionStart(principal);
        string tenant = Tenants.RequireProject(project);
        Definition published = await definitions.ResolveAsync(tenant, DefinitionKind.Flow, flowName, cancellationToken)
            ?? throw new DomainException($"'{flowName}' is not a published flow of project '{tenant}'; coa flow list names the ones that are.");
        Flow flow = Flow.FromJson(published.Content);

        // A start for a stage entry reads again when another write lands before its save, so a field set in that window
        // does not leave the stage without its flow run; a start for no entry is refused by that write, as it always was.
        return entryVersion is long entered
            ? await DecidingAgainAsync(
                token => StartOnceAsync(principal, tenant, parcelId, flow, published.VersionNumber, entered, token),
                ParcelChanged(parcelId),
                cancellationToken)
            : await SaveGuardedAsync(
                token => StartOnceAsync(principal, tenant, parcelId, flow, published.VersionNumber, entryVersion: null, token),
                ParcelChanged(parcelId),
                cancellationToken);
    }

    /// <summary>
    /// Reads the parcel, decides the start, and saves it in one session, letting a failed version check escape so the
    /// caller decides whether to read again. Returns null, recording nothing, when <paramref name="entryVersion"/> is given
    /// and the parcel has moved or migrated since it.
    /// </summary>
    private async Task<FlowRun?> StartOnceAsync(
        Principal principal, string tenant, Guid parcelId, Flow flow, int flowVersion, long? entryVersion, CancellationToken cancellationToken)
    {
        await using IDocumentSession session = store.LightweightSession(tenant);
        var parcelStream = await session.Events.FetchForWriting<Parcel>(parcelId, cancellationToken);
        Parcel parcel = parcelStream.Aggregate ?? throw ParcelNotFound(parcelId, tenant);
        if (entryVersion is long entered)
        {
            IReadOnlyList<IEvent> events = await session.Events.FetchStreamAsync(parcelId, token: cancellationToken);
            if (events.Any(e => e.Version > entered && e.Data is ParcelMoved or ParcelMigrated))
            {
                return null;
            }
        }

        ClaimDecider.RequireMayStart(parcel.Id, await ParcelClaims.StandingAsync(store, session, parcel, cancellationToken));
        (FlowRunStarted decided, ParcelFlowRunAttached attached) =
            FlowRunDecider.Start(flow, flowVersion, parcel, principal.Id, clock.GetUtcNow());
        FlowRunStarted started = UnprefixedSoftwareSteps.Current(decided);
        parcelStream.AppendOne(attached);
        session.Events.StartStream<FlowRun>(started.FlowRunId, started);
        await session.SaveChangesAsync(cancellationToken);

        return FlowRun.Create(started);
    }

    /// <summary>
    /// Starts the flow resolution returns for the project by <paramref name="flowName"/> as the next
    /// link of <paramref name="parentFlowRunId"/>'s chain, on the parent's parcel. The flow's follow
    /// must match how the parent ended, and every rule of a start holds too.
    /// </summary>
    public async Task<FlowRun> FollowAsync(
        Principal principal, string project, Guid parentFlowRunId, string flowName, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("flow-run.start", principal);
        RefuseSessionStart(principal);
        string tenant = Tenants.RequireProject(project);
        Definition published = await definitions.ResolveAsync(tenant, DefinitionKind.Flow, flowName, cancellationToken)
            ?? throw new DomainException($"'{flowName}' is not a published flow of project '{tenant}'; coa flow list names the ones that are.");
        Flow flow = Flow.FromJson(published.Content);

        await using IDocumentSession session = store.LightweightSession(tenant);
        FlowRun parent = await session.LoadAsync<FlowRun>(parentFlowRunId, cancellationToken) ?? throw FlowRunNotFound(parentFlowRunId, tenant);
        var parcelStream = await session.Events.FetchForWriting<Parcel>(parent.ParcelId, cancellationToken);
        Parcel parcel = parcelStream.Aggregate ?? throw ParcelNotFound(parent.ParcelId, tenant);
        ClaimDecider.RequireMayStart(parcel.Id, await ParcelClaims.StandingAsync(store, session, parcel, cancellationToken));
        (FlowRunStarted decided, ParcelFlowRunAttached attached) =
            FlowRunDecider.Follow(flow, published.VersionNumber, parcel, parent, principal.Id, clock.GetUtcNow());
        FlowRunStarted started = UnprefixedSoftwareSteps.Current(decided);
        parcelStream.AppendOne(attached);
        session.Events.StartStream<FlowRun>(started.FlowRunId, started);
        await SaveGuardedAsync(session, ParcelChanged(parcel.Id), cancellationToken);

        return FlowRun.Create(started);
    }

    /// <summary>
    /// Records the flow run entering <paramref name="step"/>: as a step, or as a group when the flow makes it a group step.
    /// The daemon's own; a session principal, which would move its flow run to a step of its choosing, records none.
    /// </summary>
    public Task<FlowRun> StartStepAsync(Principal principal, string project, Guid flowRunId, string step, CancellationToken cancellationToken)
    {
        RefuseSession(principal, "moves its flow run to no step");
        return WriteAsync<object>(
            "flow-run.step", principal, project, flowRunId,
            (flow, flowRun) => flow.Step(step) is { IsGroup: true }
                ? FlowRunDecider.StartGroup(flow, flowRun, step, clock.GetUtcNow())
                : FlowRunDecider.StartStep(flow, flowRun, step, clock.GetUtcNow()),
            (flowRun, started) =>
            {
                switch (started)
                {
                    case GroupStepStarted group:
                        flowRun.Apply(group);
                        break;
                    case StepStarted entered:
                        flowRun.Apply(entered);
                        break;
                    default:
                        throw new InvalidOperationException($"A step is entered as a step or a group, not {started.GetType().Name}.");
                }
            },
            cancellationToken);
    }

    /// <summary>
    /// Records the current group visit entering every one of its members at once, refused, entering none, when the
    /// group breaks a rule or the flow's spawn cap cannot cover every member. The daemon's own; a session principal records none.
    /// </summary>
    public Task<FlowRun> EnterMembersAsync(Principal principal, string project, Guid flowRunId, CancellationToken cancellationToken)
    {
        RefuseSession(principal, "enters no group's members");
        return WriteAsync(
            "flow-run.members", principal, project, flowRunId,
            (flow, flowRun) => FlowRunDecider.EnterMembers(flow, flowRun, clock.GetUtcNow()),
            (flowRun, entered) => flowRun.Apply(entered),
            cancellationToken);
    }

    /// <summary>Records the joined result of the current group visit, once every member has answered. The daemon's own.</summary>
    public Task<FlowRun> JoinAsync(Principal principal, string project, Guid flowRunId, CancellationToken cancellationToken)
    {
        RefuseSession(principal, "joins no group's answers");
        return WriteAsync(
            "flow-run.join", principal, project, flowRunId,
            (flow, flowRun) => FlowRunDecider.Join(flow, flowRun, clock.GetUtcNow()),
            (flowRun, joined) => flowRun.Apply(joined),
            cancellationToken);
    }

    /// <summary>
    /// Records that the member <paramref name="step"/> of the open group visit ended without an answer, keeping
    /// what it spent and, when given with its session, the hashes of that session's files on its own visit. The
    /// daemon's own.
    /// </summary>
    public Task<FlowRun> UnansweredAsync(
        Principal principal,
        string project,
        Guid flowRunId,
        string step,
        string agent,
        string reason,
        Measurement? usage,
        Guid? session,
        string? promptHash,
        string? transcriptHash,
        CancellationToken cancellationToken)
    {
        RefuseSession(principal, "records no member's end without an answer");
        return WriteAsync(
            "flow-run.unanswered", principal, project, flowRunId,
            (flow, flowRun) => FlowRunDecider.Unanswered(flow, flowRun, step, agent, reason, clock.GetUtcNow(), usage, session, promptHash, transcriptHash),
            (flowRun, unanswered) => flowRun.Apply(unanswered),
            cancellationToken);
    }

    /// <summary>Counts one more spawn for the resumed agent step <paramref name="step"/>, on its current visit.</summary>
    public Task<FlowRun> RespawnAsync(Principal principal, string project, Guid flowRunId, string step, CancellationToken cancellationToken) =>
        WriteAsync(
            "flow-run.respawn", principal, project, flowRunId,
            (flow, flowRun) => FlowRunDecider.Respawn(flow, flowRun, step, clock.GetUtcNow()),
            (flowRun, respawned) => flowRun.Apply(respawned),
            cancellationToken,
            step);

    /// <summary>
    /// Records that the agent step <paramref name="step"/> launched its agent, with the agent's content
    /// hash and model spec and the skills it gave its session, on the spawn its visit last counted.
    /// </summary>
    public Task<FlowRun> SpawnedAsync(
        Principal principal,
        string project,
        Guid flowRunId,
        string step,
        string agentHash,
        ModelSpec model,
        IReadOnlyList<LaunchedSkill> skills,
        CancellationToken cancellationToken) =>
        WriteAsync(
            "flow-run.spawn", principal, project, flowRunId,
            (flow, flowRun) => FlowRunDecider.Spawn(flow, flowRun, step, agentHash, model, skills, clock.GetUtcNow()),
            (flowRun, spawned) => flowRun.Apply(spawned),
            cancellationToken,
            step);

    /// <summary>Records the session the executor returned for the agent step <paramref name="step"/>'s latest launch.</summary>
    public Task<FlowRun> SessionOpenedAsync(
        Principal principal, string project, Guid flowRunId, string step, Guid sessionId, CancellationToken cancellationToken) =>
        WriteAsync(
            "flow-run.session", principal, project, flowRunId,
            (flow, flowRun) => FlowRunDecider.OpenSession(flow, flowRun, step, sessionId, clock.GetUtcNow()),
            (flowRun, opened) => flowRun.Apply(opened),
            cancellationToken,
            step);

    /// <summary>
    /// Records the answer the session <paramref name="sessionId"/> gave, when the visit still expects
    /// that session, with the hashes of the session's prompt and transcript when the executor kept them.
    /// </summary>
    public Task<FlowRun> RecordAnswerAsync(
        Principal principal,
        string project,
        Guid flowRunId,
        string step,
        string agent,
        Guid sessionId,
        string agentHash,
        ModelSpec model,
        JsonElement answer,
        Measurement measurement,
        string? promptHash,
        string? transcriptHash,
        CancellationToken cancellationToken) =>
        WriteAsync(
            "flow-run.answer", principal, project, flowRunId,
            (flow, flowRun) => FlowRunDecider.Answer(
                flow, flowRun, step, agent, sessionId, agentHash, model, answer, measurement, clock.GetUtcNow(), promptHash, transcriptHash),
            (flowRun, answered) => flowRun.Apply(answered),
            cancellationToken,
            step);

    /// <summary>
    /// Records what the agent step <paramref name="step"/> spent in the session <paramref name="sessionId"/>
    /// when neither its answer nor its pause was recorded, so the flow run's cost counts it.
    /// </summary>
    public Task<FlowRun> RecordUsageAsync(
        Principal principal, string project, Guid flowRunId, string step, string agent, Guid sessionId, Measurement usage, CancellationToken cancellationToken) =>
        WriteAsync(
            "flow-run.usage", principal, project, flowRunId,
            (flow, flowRun) => FlowRunDecider.RecordUsage(flow, flowRun, step, agent, sessionId, usage, clock.GetUtcNow()),
            (flowRun, recorded) => flowRun.Apply(recorded),
            cancellationToken,
            step);

    /// <summary>
    /// Records the result <paramref name="systemStep"/> returned for the step <paramref name="step"/>; one of
    /// the five steps an earlier flow version names unprefixed is recorded by its prefixed name
    /// (<see cref="UnprefixedSoftwareSteps.CurrentName"/>), as the visit reads it. The daemon's own; a session principal
    /// records none, since a session is an agent step's and a result a system step's.
    /// </summary>
    public Task<FlowRun> RecordResultAsync(
        Principal principal, string project, Guid flowRunId, string step, string systemStep, JsonElement result, CancellationToken cancellationToken)
    {
        RefuseSession(principal, "records no system step's result, since a session is an agent step's");
        return WriteAsync(
            "flow-run.result", principal, project, flowRunId,
            (flow, flowRun) => FlowRunDecider.Complete(flow, flowRun, step, UnprefixedSoftwareSteps.CurrentName(systemStep), result, clock.GetUtcNow()),
            (flowRun, completed) => flowRun.Apply(completed),
            cancellationToken);
    }

    /// <summary>
    /// Records the id the system step <paramref name="step"/> is dispatched under, minted for this
    /// dispatch, before the step is called; the flow run it returns holds that id on its current visit. The daemon's own; a
    /// session principal records none, since a session is an agent step's and a dispatch a system step's.
    /// </summary>
    public Task<FlowRun> DispatchedAsync(Principal principal, string project, Guid flowRunId, string step, CancellationToken cancellationToken)
    {
        RefuseSession(principal, "records no system step's dispatch, since a session is an agent step's");
        return WriteAsync(
            "flow-run.dispatch", principal, project, flowRunId,
            (flow, flowRun) => FlowRunDecider.Dispatch(flow, flowRun, step, clock.GetUtcNow()),
            (flowRun, dispatched) => flowRun.Apply(dispatched),
            cancellationToken);
    }

    /// <summary>
    /// Records the outcome of the dispatch <paramref name="dispatchId"/> of the flow run's current
    /// system step: a result, which the flow run routes on, or a pause with its reason and lever. It
    /// is refused unless the flow run is running and the dispatch is its current visit's, holds no
    /// outcome yet, and has not been replaced by a resume. Once the outcome is saved the flow run is
    /// handed to the <see cref="IFlowRunAdvancer"/>, when the service has one, which routes on it as
    /// it would on the same answer given at the dispatch; the record does not wait for that. A Module
    /// principal records an outcome only in a project its module is switched on for, and only under a
    /// dispatch it holds (<see cref="FlowRunDecider.RequireHeldBy"/>).
    /// </summary>
    public Task<FlowRun> RecordOutcomeAsync(
        Principal principal, string project, Guid flowRunId, Guid dispatchId, SystemStepAnswer outcome, CancellationToken cancellationToken) =>
        outcome is SystemStepAnswer.Running
            ? throw RunningIsNoOutcome(dispatchId)
            : RecordOutcomeAsync(principal, project, flowRunId, dispatchId, _ => outcome, cancellationToken);

    /// <summary>
    /// Records the outcome of the dispatch <paramref name="dispatchId"/> under every rule of
    /// <see cref="RecordOutcomeAsync(Principal, string, Guid, Guid, SystemStepAnswer, CancellationToken)"/>,
    /// the outcome being what <paramref name="outcomeOf"/> makes of the flow step the dispatch's visit
    /// performs. It is asked only once the dispatch would take an outcome from the principal, with the
    /// step read from the same read of the flow run the outcome is recorded against; a refusal it throws
    /// records nothing.
    /// </summary>
    public async Task<FlowRun> RecordOutcomeAsync(
        Principal principal, string project, Guid flowRunId, Guid dispatchId, Func<FlowStep, SystemStepAnswer> outcomeOf, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("flow-run.outcome", principal);
        RefuseSession(principal, "records no dispatch's outcome, since a session is an agent step's and a dispatch a system step's");
        await ModuleScope.RequireSwitchedOnAsync(store, principal, Tenants.RequireProject(project), cancellationToken);
        FlowRun recorded = await WriteAsync<object>(
            "flow-run.outcome", principal, project, flowRunId,
            (flow, flowRun) =>
            {
                RequireModuleHold(principal, flowRun, dispatchId);
                FlowRunStepEntry current = FlowRunDecider.RequireOutcomeAccepted(flowRun, dispatchId);
                FlowStep step = flow.Step(current.Step)
                    ?? throw new DomainException($"Flow run {Ids.Short(flowRun.Id)} is at step '{current.Step}', which its flow '{flow.Name}' does not name.");
                return outcomeOf(step) switch
                {
                    SystemStepAnswer.Done done => FlowRunDecider.CompleteDispatch(flow, flowRun, dispatchId, done.Result, clock.GetUtcNow()),
                    SystemStepAnswer.Paused paused => FlowRunDecider.PauseDispatch(flow, flowRun, dispatchId, paused.Reason, paused.Lever, principal.Id, clock.GetUtcNow()),
                    _ => throw RunningIsNoOutcome(dispatchId),
                };
            },
            ApplyOutcome,
            cancellationToken);

        _ = advancer?.RequestAdvance(project.Trim(), recorded.Id);
        return recorded;
    }

    private static DomainException RunningIsNoOutcome(Guid dispatchId) =>
        new($"Dispatch {Ids.Short(dispatchId)} is recorded with its outcome, a result or a pause; running is no outcome.");

    private static void ApplyOutcome(FlowRun flowRun, object outcome)
    {
        switch (outcome)
        {
            case SystemStepCompleted completed:
                flowRun.Apply(completed);
                break;
            case FlowRunPaused paused:
                flowRun.Apply(paused);
                break;
            default:
                throw new InvalidOperationException($"A dispatch's outcome is a result or a pause, not {outcome.GetType().Name}.");
        }
    }

    /// <summary>Pauses a running flow run and, once the pause is saved, ends the agent step it was running.</summary>
    public async Task<FlowRun> PauseAsync(Principal principal, string project, Guid flowRunId, string reason, string lever, CancellationToken cancellationToken)
    {
        FlowRun paused = await PauseAsync(principal, project, flowRunId, reason, lever, usage: null, session: null, cancellationToken);
        advancer?.EndAgentStep(paused.Id);
        return paused;
    }

    /// <summary>
    /// Pauses a flow run, recording the <paramref name="usage"/> an agent step that paused without an
    /// answer reported. When the agent step's <paramref name="session"/> is given, the visit must
    /// still expect it.
    /// </summary>
    public Task<FlowRun> PauseAsync(
        Principal principal,
        string project,
        Guid flowRunId,
        string reason,
        string lever,
        Measurement? usage,
        Guid? session,
        CancellationToken cancellationToken) =>
        PauseAsync(principal, project, flowRunId, reason, lever, usage, session, promptHash: null, transcriptHash: null, cancellationToken);

    /// <summary>
    /// Pauses a flow run as <see cref="PauseAsync(Principal, string, Guid, string, string, Measurement?, Guid?, CancellationToken)"/>
    /// does, recording the hashes of the session's prompt and transcript, which an agent step that
    /// paused after its retry gives.
    /// </summary>
    public Task<FlowRun> PauseAsync(
        Principal principal,
        string project,
        Guid flowRunId,
        string reason,
        string lever,
        Measurement? usage,
        Guid? session,
        string? promptHash,
        string? transcriptHash,
        CancellationToken cancellationToken) =>
        WriteAsync(
            "flow-run.pause", principal, project, flowRunId,
            (flow, flowRun) => FlowRunDecider.Pause(flow, flowRun, reason, lever, principal.Id, clock.GetUtcNow(), usage, session, promptHash, transcriptHash),
            (flowRun, paused) => flowRun.Apply(paused),
            cancellationToken);

    public async Task<FlowRun> ResumeAsync(
        Principal principal, string project, Guid flowRunId, string? note, string? answer, CancellationToken cancellationToken)
    {
        FlowRun resumed = await WriteAsync(
            "flow-run.resume", principal, project, flowRunId,
            (flow, flowRun) => FlowRunDecider.Resume(flow, flowRun, note, answer, principal.Id, clock.GetUtcNow()),
            (flowRun, recorded) => flowRun.Apply(recorded),
            cancellationToken);

        // The advance runs on the daemon's own workers; the resume does not wait for it.
        _ = advancer?.RequestAdvance(project.Trim(), resumed.Id);
        return resumed;
    }

    /// <summary>
    /// The id of the parcel's live flow run when it awaits, as the store now holds it, the external event of
    /// <paramref name="kind"/> at <paramref name="sequence"/> in this node's record (<see cref="AwaitedEvent"/>) and this
    /// node started it, so only this node may resume it; otherwise null. The trigger loop reads this before it weighs
    /// the parcel's claims, and <see cref="ResumeOnEventAsync"/> decides again inside its write.
    /// </summary>
    public async Task<Guid?> AwaitingEventAsync(
        Principal principal, string project, Guid parcelId, string kind, long sequence, string resumedBy, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("flow-run.show", principal);
        string tenant = Tenants.RequireProject(project);
        SessionScope.RequireBoundProject(principal, tenant);
        await ModuleScope.RequireSwitchedOnAsync(store, principal, tenant, cancellationToken);

        await using IQuerySession session = store.QuerySession(tenant);
        if (await session.LoadAsync<Parcel>(parcelId, cancellationToken) is not { LiveFlowRunId: Guid live }
            || await session.LoadAsync<FlowRun>(live, cancellationToken) is not { } flowRun
            || await ImportedEvents.StartedElsewhereAsync(store, session, flowRun.Id, cancellationToken) is not null)
        {
            return null;
        }

        Flow flow = await RequireStartedUnderFlowAsync(tenant, flowRun, cancellationToken);
        IReadOnlyList<IEvent> stream = await session.Events.FetchStreamAsync(flowRun.Id, token: cancellationToken);
        return AwaitedEvent.Matches(flow, flowRun, stream, kind, sequence, resumedBy)
            ? flowRun.Id
            : null;
    }

    /// <summary>
    /// The trigger loop's resume of a flow run its own wait-for-external-event step paused, for the external event
    /// <paramref name="eventId"/> of <paramref name="kind"/> at <paramref name="sequence"/> in this node's record. Whether
    /// the event is the one the step waits for (<see cref="AwaitedEvent"/>) is decided inside the write, against the flow
    /// run's stream as the write fetched it, and again on every concurrent write, so a pause the step did not answer is
    /// never resumed. The resume is recorded with <paramref name="principal"/>'s id, which names the event, as its
    /// resumer and a note naming the event and its kind, and gives no answer; on that visit the step answers done.
    /// Null, writing nothing, when the event is not the one the flow run awaits. It is open only to the daemon's own
    /// Agent-role entry, which no route or command reaches, and like every write refused on a flow run another node started.
    /// </summary>
    public async Task<FlowRun?> ResumeOnEventAsync(
        Principal principal, string project, Guid flowRunId, Guid eventId, string kind, long sequence, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("flow-run.resume-on-event", principal);
        RefuseSession(principal, "resumes no flow run, its own included");
        string tenant = Tenants.RequireProject(project);
        RequireBoundFlowRun(principal, tenant, flowRunId);

        FlowRun? resumed = await DecidingAgainAsync<FlowRun?>(
            async token =>
            {
                await using IDocumentSession session = store.LightweightSession(tenant);
                var flowRunStream = await session.Events.FetchForWriting<FlowRun>(flowRunId, token);
                FlowRun flowRun = flowRunStream.Aggregate ?? throw FlowRunNotFound(flowRunId, tenant);
                SessionScope.RequireBoundLaunch(principal, flowRun);
                await RequireStartedHereAsync(session, flowRun, token);
                Flow flow = await RequireStartedUnderFlowAsync(tenant, flowRun, token);

                // Read after the fetch for writing: an event past the version it fetched fails the save, which decides again.
                IReadOnlyList<IEvent> stream = await session.Events.FetchStreamAsync(flowRunId, token: token);
                if (!AwaitedEvent.Matches(flow, flowRun, stream, kind, sequence, principal.Id))
                {
                    return null;
                }

                string note = $"External event {eventId} of kind '{kind}' is the event step '{flowRun.Current?.Step}' waits for.";
                FlowRunResumed recorded = FlowRunDecider.Resume(flow, flowRun, note, null, principal.Id, clock.GetUtcNow());
                flowRunStream.AppendOne(recorded);
                await session.SaveChangesAsync(token);

                flowRun.Apply(recorded);
                return flowRun;
            },
            $"Flow run {Ids.Short(flowRunId)} kept changing while its resume for external event {Ids.Short(eventId)} was being recorded, so nothing was.",
            cancellationToken);

        if (resumed is not null)
        {
            _ = advancer?.RequestAdvance(tenant, resumed.Id);
        }

        return resumed;
    }

    /// <summary>
    /// The parcel and the waiting dispatch of the flow run <paramref name="flowRunId"/> when, as the store now holds it, its
    /// own wait-for-derived-parcels step's wait pause holds it (<see cref="DerivedParcelsWait.WaitingDispatch"/>), every one
    /// of its children is closed in this node's record, <paramref name="closed"/>, when given, is one of them, and this node
    /// started it, so only this node may resume it; otherwise null. The trigger loop reads this before it weighs the
    /// parcel's claims, and <see cref="ResumeOnDerivedParcelsAsync"/> decides again inside its write.
    /// </summary>
    public async Task<(Guid ParcelId, Guid DispatchId)?> AwaitingDerivedParcelsAsync(
        Principal principal, string project, Guid flowRunId, Guid? closed, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("flow-run.show", principal);
        string tenant = Tenants.RequireProject(project);
        SessionScope.RequireBoundProject(principal, tenant);
        await ModuleScope.RequireSwitchedOnAsync(store, principal, tenant, cancellationToken);

        await using IQuerySession session = store.QuerySession(tenant);
        if (await session.LoadAsync<FlowRun>(flowRunId, cancellationToken) is not { Status: FlowRunStatus.Paused } flowRun
            || await ImportedEvents.StartedElsewhereAsync(store, session, flowRun.Id, cancellationToken) is not null)
        {
            return null;
        }

        IReadOnlyList<Guid> children = DerivedParcelsWait.Children(flowRun);
        if (closed is Guid parcel && !children.Contains(parcel))
        {
            return null;
        }

        Flow flow = await RequireStartedUnderFlowAsync(tenant, flowRun, cancellationToken);
        IReadOnlyList<IEvent> stream = await session.Events.FetchStreamAsync(flowRun.Id, token: cancellationToken);
        return DerivedParcelsWait.WaitingDispatch(flow, flowRun, stream) is Guid dispatchId
            && await AllClosedAsync(session, children, cancellationToken)
                ? (flowRun.ParcelId, dispatchId)
                : null;
    }

    /// <summary>
    /// The trigger loop's resume of a flow run its own wait-for-derived-parcels step paused, once every child has closed.
    /// Whether the step's wait pause still holds the flow run, under the dispatch <paramref name="principal"/>'s id names
    /// (<see cref="DerivedParcelsWait.ResumerFor"/>), with no resume naming that resumer yet, is decided inside the write,
    /// against the flow run's stream as the write fetched it, and again on every concurrent write, and so is whether every
    /// child is closed in this node's record. The resume is recorded with <paramref name="principal"/>'s id as its
    /// resumer and a note saying every child closed, and gives no answer; on that visit the step answers done. Null,
    /// writing nothing, when the wait no longer holds the flow run or a child is open. It is open only to the daemon's own
    /// Agent-role entry, which no route or command reaches, and like every write refused on a flow run another node started.
    /// </summary>
    public async Task<FlowRun?> ResumeOnDerivedParcelsAsync(
        Principal principal, string project, Guid flowRunId, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("flow-run.resume-on-derived-parcels", principal);
        RefuseSession(principal, "resumes no flow run, its own included");
        string tenant = Tenants.RequireProject(project);
        RequireBoundFlowRun(principal, tenant, flowRunId);

        FlowRun? resumed = await DecidingAgainAsync<FlowRun?>(
            async token =>
            {
                await using IDocumentSession session = store.LightweightSession(tenant);
                var flowRunStream = await session.Events.FetchForWriting<FlowRun>(flowRunId, token);
                FlowRun flowRun = flowRunStream.Aggregate ?? throw FlowRunNotFound(flowRunId, tenant);
                SessionScope.RequireBoundLaunch(principal, flowRun);
                await RequireStartedHereAsync(session, flowRun, token);
                Flow flow = await RequireStartedUnderFlowAsync(tenant, flowRun, token);

                // Read after the fetch for writing: an event past the version it fetched fails the save, which decides again.
                IReadOnlyList<IEvent> stream = await session.Events.FetchStreamAsync(flowRunId, token: token);
                if (DerivedParcelsWait.WaitingDispatch(flow, flowRun, stream) is not Guid dispatchId
                    || !string.Equals(DerivedParcelsWait.ResumerFor(dispatchId).Id, principal.Id, StringComparison.Ordinal)
                    || !await AllClosedAsync(session, DerivedParcelsWait.Children(flowRun), token))
                {
                    return null;
                }

                string note = $"Every parcel this flow run derived is closed, which step '{flowRun.Current?.Step}' waits for.";
                FlowRunResumed recorded = FlowRunDecider.Resume(flow, flowRun, note, null, principal.Id, clock.GetUtcNow());
                flowRunStream.AppendOne(recorded);
                await session.SaveChangesAsync(token);

                flowRun.Apply(recorded);
                return flowRun;
            },
            $"Flow run {Ids.Short(flowRunId)} kept changing while its resume for its closed derived parcels was being recorded, so nothing was.",
            cancellationToken);

        if (resumed is not null)
        {
            _ = advancer?.RequestAdvance(tenant, resumed.Id);
        }

        return resumed;
    }

    private static async Task<bool> AllClosedAsync(IQuerySession session, IReadOnlyList<Guid> children, CancellationToken cancellationToken)
    {
        List<Parcel?> held = [];
        foreach (Guid child in children)
        {
            held.Add(await session.LoadAsync<Parcel>(child, cancellationToken));
        }

        return DerivedParcelsWait.AllClosed(held);
    }

    /// <summary>
    /// Ends a running flow run with <paramref name="outcome"/>, releases its parcel, and closes the
    /// parcel when the flow run may: with <paramref name="closes"/>, the resolution the transition it
    /// ended through names, or with its flow's declared closing resolution when that is null. The
    /// end, the release, and the close are saved together or not at all. The daemon's own; a session
    /// principal, which would end its flow run with an outcome of its choosing, ends none.
    /// </summary>
    public Task<FlowRun> EndAsync(
        Principal principal, string project, Guid flowRunId, string outcome, string? closes, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("flow-run.end", principal);
        RefuseSession(principal, "ends no flow run, its own included");
        string tenant = Tenants.RequireProject(project);
        RequireBoundFlowRun(principal, tenant, flowRunId);

        return DecidingAgainAsync(
            async token =>
            {
                await using IDocumentSession session = store.LightweightSession(tenant);
                var flowRunStream = await session.Events.FetchForWriting<FlowRun>(flowRunId, token);
                FlowRun flowRun = flowRunStream.Aggregate ?? throw FlowRunNotFound(flowRunId, tenant);
                SessionScope.RequireBoundLaunch(principal, flowRun);
                await RequireStartedHereAsync(session, flowRun, token);
                Flow flow = await RequireStartedUnderFlowAsync(tenant, flowRun, token);
                DateTimeOffset now = clock.GetUtcNow();
                (FlowRunEnded ended, ParcelFlowRunReleased released) = FlowRunDecider.End(flow, flowRun, outcome, closes, principal.Id, now);
                flowRunStream.AppendOne(ended);
                IEventStream<Parcel> parcelStream = await AppendReleaseAsync(session, flowRun, released, token);
                Parcel parcel = parcelStream.Aggregate ?? throw ParcelNotFound(flowRun.ParcelId, tenant);

                // An end that closes its parcel, by its transition's resolution or its flow's, closes
                // it in the same save as the end and the release, decided against the parcel as the
                // release leaves it; a refusal saves none of them.
                if ((closes ?? flow.Closes) is not null)
                {
                    ParcelType type = await definitions.ResolveParcelTypeByHashAsync(tenant, parcel.TypeHash, token)
                        ?? throw new DomainException(
                            $"The '{parcel.TypeName}' type version {parcel.TypeHash} that parcel {Ids.Short(parcel.Id)} keeps is no longer held, so flow run {Ids.Short(flowRun.Id)} cannot close it at its end.");
                    ParcelClosed? closed = FlowRunDecider.CloseOnEnd(
                        flow, flowRun, closes, type, gates, parcel, FlowRunAdvancer.PrincipalFor(flowRun.Id).Id, now);
                    if (closed is not null)
                    {
                        parcelStream.AppendOne(closed);
                    }
                }

                await session.SaveChangesAsync(token);
                flowRun.Apply(ended);
                return flowRun;
            },
            FlowRunOrParcelChanged(flowRunId),
            cancellationToken);
    }

    /// <summary>
    /// Stops a live flow run and, once the stop is saved, ends the agent step or system step it was running and
    /// has a dispatch it holds stopped. The stop is marked as being saved until the advancer has been told
    /// of it, so the module feed holds its delivery until then. It needs no flow, so a flow run whose flow
    /// is no longer held can still be stopped.
    /// </summary>
    public Task<FlowRun> StopAsync(Principal principal, string project, Guid flowRunId, string reason, CancellationToken cancellationToken) =>
        StoppingAsync("flow-run.stop", principal, project, flowRunId, (_, _, _) => Task.FromResult(reason), cancellationToken);

    /// <summary>
    /// The daemon's stop of a live flow run this node started on a parcel another node's claim wins, as a stop
    /// is, with a reason naming the winning node. It is refused while no other node's claim wins the parcel, and
    /// to a session principal, whose Agent role the entry is open to, since a session stops no flow run.
    /// </summary>
    public Task<FlowRun> YieldAsync(Principal principal, string project, Guid flowRunId, CancellationToken cancellationToken)
    {
        RefuseSession(principal, "stops no flow run, its own included");
        return StoppingAsync(
            "flow-run.yield", principal, project, flowRunId,
            async (session, flowRun, token) =>
            {
                Parcel parcel = await session.LoadAsync<Parcel>(flowRun.ParcelId, token) ?? throw ParcelNotFound(flowRun.ParcelId, session.TenantId);
                return await ParcelClaims.StandingAsync(store, session, parcel, token) is ClaimStanding.Lost lost
                    ? $"Node {lost.Winner}'s claim on parcel {Ids.Short(parcel.Id)} wins, its ledger line having the lowest hash, so this node stops the flow run it started there."
                    : throw new DomainException(
                        $"Flow run {Ids.Short(flowRun.Id)} is stopped for a lost claim only when another node's claim wins parcel {Ids.Short(parcel.Id)}, and none does.");
            },
            cancellationToken);
    }

    private async Task<FlowRun> StoppingAsync(
        string entry,
        Principal principal,
        string project,
        Guid flowRunId,
        Func<IDocumentSession, FlowRun, CancellationToken, Task<string>> reasonFor,
        CancellationToken cancellationToken)
    {
        CommandRegistry.Require(entry, principal);
        string tenant = Tenants.RequireProject(project);
        RequireBoundFlowRun(principal, tenant, flowRunId);

        using IDisposable? marked = advancer?.Stopping(flowRunId);
        FlowRun stopped = await DecidingAgainAsync(
            async token =>
            {
                await using IDocumentSession session = store.LightweightSession(tenant);
                var flowRunStream = await session.Events.FetchForWriting<FlowRun>(flowRunId, token);
                FlowRun flowRun = flowRunStream.Aggregate ?? throw FlowRunNotFound(flowRunId, tenant);
                SessionScope.RequireBoundLaunch(principal, flowRun);
                await RequireStartedHereAsync(session, flowRun, token);
                string reason = await reasonFor(session, flowRun, token);
                (FlowRunStopped recorded, ParcelFlowRunReleased released) = FlowRunDecider.Stop(flowRun, reason, principal.Id, clock.GetUtcNow());
                flowRunStream.AppendOne(recorded);
                await ReleaseAsync(session, flowRun, released, token);

                flowRun.Apply(recorded);
                return flowRun;
            },
            FlowRunOrParcelChanged(flowRunId),
            cancellationToken);

        advancer?.Stopped(tenant, stopped.Id);
        return stopped;
    }

    /// <summary>The project's flow runs, or one parcel's when <paramref name="parcelId"/> is given, oldest first.</summary>
    public Task<IReadOnlyList<FlowRun>> ListAsync(Principal principal, string project, Guid? parcelId, CancellationToken cancellationToken) =>
        ListAsync(principal, project, parcelId, null, null, cancellationToken);

    /// <summary>
    /// The project's flow runs, oldest first, narrowed to those meeting every filter given: on the parcel
    /// <paramref name="parcelId"/>, started under the flow whose hash is <paramref name="flowHash"/>, and
    /// holding a step visit whose agent hash, the one it last launched or answered from, is
    /// <paramref name="agentHash"/>. Hashes compare ordinally, so a hash differing only in case matches
    /// nothing, and a visit holding no agent hash matches no agent hash. A hash given empty or blank is
    /// refused rather than read as not given.
    /// </summary>
    public async Task<IReadOnlyList<FlowRun>> ListAsync(
        Principal principal, string project, Guid? parcelId, string? flowHash, string? agentHash, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("flow-run.list", principal);
        string tenant = Tenants.RequireProject(project);
        SessionScope.RequireBoundProject(principal, tenant);
        await ModuleScope.RequireSwitchedOnAsync(store, principal, tenant, cancellationToken);
        RequireHashGivenWithValue("flow", flowHash);
        RequireHashGivenWithValue("agent", agentHash);

        await using IQuerySession session = store.QuerySession(tenant);
        IReadOnlyList<FlowRun> flowRuns = parcelId is Guid parcel
            ? await session.Query<FlowRun>().Where(f => f.ParcelId == parcel).ToListAsync(cancellationToken)
            : await session.Query<FlowRun>().ToListAsync(cancellationToken);
        return [.. flowRuns
            .Where(f => flowHash is null || string.Equals(f.FlowHash, flowHash, StringComparison.Ordinal))
            .Where(f => agentHash is null || f.Steps.Any(s => string.Equals(s.AgentHash, agentHash, StringComparison.Ordinal)))
            .OrderBy(f => f.StartedAt)
            .ThenBy(f => f.Id)];
    }

    /// <summary>The refusal of a <paramref name="kind"/> hash filter given with an empty or blank value.</summary>
    public static string BlankHashFilter(string kind) =>
        $"A {kind} hash to list flow runs by cannot be empty or blank; leave it out to list flow runs under any {kind} hash.";

    private static void RequireHashGivenWithValue(string kind, string? hash)
    {
        if (hash is not null && string.IsNullOrWhiteSpace(hash))
        {
            throw new DomainException(BlankHashFilter(kind));
        }
    }

    public async Task<FlowRun?> ShowAsync(Principal principal, string project, Guid flowRunId, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("flow-run.show", principal);
        string tenant = Tenants.RequireProject(project);
        SessionScope.RequireBoundProject(principal, tenant);
        await ModuleScope.RequireSwitchedOnAsync(store, principal, tenant, cancellationToken);

        await using IQuerySession session = store.QuerySession(tenant);
        return await session.LoadAsync<FlowRun>(flowRunId, cancellationToken);
    }

    /// <summary>
    /// The flow run as it stood at <paramref name="version"/> of its stream, folded from its events up to and
    /// including that version, or null when the project holds no such flow run.
    /// </summary>
    public async Task<FlowRun?> ShowAtAsync(Principal principal, string project, Guid flowRunId, long version, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("flow-run.show", principal);
        string tenant = Tenants.RequireProject(project);
        SessionScope.RequireBoundProject(principal, tenant);
        await ModuleScope.RequireSwitchedOnAsync(store, principal, tenant, cancellationToken);

        await using IQuerySession session = store.QuerySession(tenant);
        return await session.Events.AggregateStreamAsync<FlowRun>(flowRunId, version, token: cancellationToken);
    }

    /// <summary>
    /// Every flow run of <paramref name="member"/>'s chain, the root and the member included, oldest
    /// first. A chain runs on one parcel, so it is read from that parcel's flow runs.
    /// </summary>
    public async Task<IReadOnlyList<FlowRun>> ChainOfAsync(Principal principal, string project, FlowRun member, CancellationToken cancellationToken)
    {
        IReadOnlyList<FlowRun> onParcel = await ListAsync(principal, project, member.ParcelId, cancellationToken);
        return [.. onParcel.Where(f => f.RootFlowRunId == member.RootFlowRunId)];
    }

    /// <summary>The flow version the flow run started under, which is the one it keeps.</summary>
    public async Task<Flow> FlowOfAsync(Principal principal, string project, FlowRun flowRun, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("flow-run.show", principal);
        string tenant = Tenants.RequireProject(project);
        SessionScope.RequireBoundProject(principal, tenant);
        await ModuleScope.RequireSwitchedOnAsync(store, principal, tenant, cancellationToken);
        return await RequireStartedUnderFlowAsync(tenant, flowRun, cancellationToken);
    }

    /// <summary>
    /// Every live flow run on the node, as the project and the flow run id: the flow run each parcel
    /// names as its live one. A principal with no session (the owner, or the runner's scan principal)
    /// gets those of every project; a session principal gets those of the project its session is bound
    /// to alone; a Module principal gets those of the projects its module is switched on for.
    /// </summary>
    public async Task<IReadOnlyList<(string Project, Guid FlowRunId)>> ListLiveAsync(Principal principal, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("flow-run.list", principal);

        await using IQuerySession session = store.QuerySession(Tenants.Node);
        IReadOnlyList<Parcel> parcels = await session.Query<Parcel>().AnyTenant().ToListAsync(cancellationToken);
        IReadOnlyList<Project> projects = principal.Role == Role.Module
            ? await session.Query<Project>().AnyTenant().ToListAsync(cancellationToken)
            : [];
        return [.. parcels
            .Where(p => p.LiveFlowRunId is not null)
            .Where(p => SessionScope.MayActIn(principal, p.Project))
            .Where(p => ModuleScope.IsSwitchedOn(principal, projects.FirstOrDefault(r => string.Equals(r.Name, p.Project, StringComparison.Ordinal))))
            .Select(p => (p.Project, p.LiveFlowRunId.GetValueOrDefault()))];
    }

    /// <summary>
    /// Reads the flow run, decides, appends, and saves. <paramref name="step"/> is the step a write that records on an
    /// agent step visit names (a spawn, a session, an answer, or usage); a session principal's write naming one is
    /// accepted only for the visit its own launch is recorded on, so a group member never records on a sibling's.
    /// </summary>
    private async Task<FlowRun> WriteAsync<TEvent>(
        string entry,
        Principal principal,
        string project,
        Guid flowRunId,
        Func<Flow, FlowRun, TEvent> decide,
        Action<FlowRun, TEvent> apply,
        CancellationToken cancellationToken,
        string? step = null)
        where TEvent : notnull
    {
        CommandRegistry.Require(entry, principal);
        string tenant = Tenants.RequireProject(project);
        RequireBoundFlowRun(principal, tenant, flowRunId);

        return await DecidingAgainAsync(
            async token =>
            {
                await using IDocumentSession session = store.LightweightSession(tenant);
                var stream = await session.Events.FetchForWriting<FlowRun>(flowRunId, token);
                FlowRun flowRun = stream.Aggregate ?? throw FlowRunNotFound(flowRunId, tenant);
                SessionScope.RequireBoundLaunch(principal, flowRun);
                RequireBoundStep(principal, flowRun, step);
                await RequireStartedHereAsync(session, flowRun, token);
                Flow flow = await RequireStartedUnderFlowAsync(tenant, flowRun, token);
                TEvent recorded = UnprefixedSoftwareSteps.Current(decide(flow, flowRun));
                stream.AppendOne(recorded);
                await session.SaveChangesAsync(token);

                apply(flowRun, recorded);
                return flowRun;
            },
            $"Flow run {Ids.Short(flowRunId)} kept changing while this was being recorded, so nothing was. Read the flow run again and retry.",
            cancellationToken);
    }

    /// <summary>
    /// A session principal never starts a flow run, by a start or a follow, since a flow run it starts is
    /// never the one it is bound to. Every other principal, the trigger loop's among them, passes.
    /// </summary>
    private static void RefuseSessionStart(Principal principal)
    {
        if (principal.Session is { } bound)
        {
            throw new DomainException($"{SessionScope.BoundRule(bound)}; a flow run it starts is never its own, so it starts none.");
        }
    }

    /// <summary>
    /// A session principal writes only to the flow run it is bound to, in that flow run's project; checked
    /// before the flow run is read. Every other principal passes.
    /// </summary>
    private static void RequireBoundFlowRun(Principal principal, string tenant, Guid flowRunId)
    {
        if (principal.Session is { } bound
            && (!string.Equals(bound.Project, tenant, StringComparison.Ordinal) || bound.FlowRunId != flowRunId))
        {
            throw new DomainException($"{SessionScope.BoundRule(bound)}; flow run {Ids.Short(flowRunId)} in project '{tenant}' is not that flow run.");
        }
    }

    /// <summary>
    /// A session principal's write naming the step <paramref name="step"/> is accepted only when its own launch is
    /// recorded on that step's visit, the current one or a member of the open group visit; every other principal,
    /// and a write naming no step, passes.
    /// </summary>
    private static void RequireBoundStep(Principal principal, FlowRun flowRun, string? step)
    {
        if (principal.Session is not { } bound || step is null)
        {
            return;
        }

        string? own = flowRun.VisitOfLaunch(bound.LaunchId)?.Step;
        if (!string.Equals(own, step, StringComparison.Ordinal))
        {
            throw new DomainException(
                $"{SessionScope.BoundRule(bound)}; its launch is recorded on the visit of step '{own}', so it records nothing on step '{step}'.");
        }
    }

    /// <summary>A write only the daemon itself makes, which a session principal is refused.</summary>
    private static void RefuseSession(Principal principal, string what)
    {
        if (principal.Session is { } bound)
        {
            throw new DomainException($"{SessionScope.BoundRule(bound)}; it {what}.");
        }
    }

    /// <summary>
    /// A node writes only to the flow runs it started: one whose start another node recorded is that node's to
    /// advance, resume, pause, stop, or end, whoever asks here.
    /// </summary>
    private async Task RequireStartedHereAsync(IQuerySession session, FlowRun flowRun, CancellationToken cancellationToken)
    {
        if (await ImportedEvents.StartedElsewhereAsync(store, session, flowRun.Id, cancellationToken) is Guid origin)
        {
            throw new DomainException(
                $"Flow run {Ids.Short(flowRun.Id)} was started by node {origin}; a node writes only to the flow runs it started, so this one is that node's to resume, pause, stop, end, or record on.");
        }
    }

    /// <summary>
    /// A Module principal writes under a dispatch only when its module holds it, as the flow run this
    /// write fetched stands. Every other principal passes.
    /// </summary>
    private static void RequireModuleHold(Principal principal, FlowRun flowRun, Guid dispatchId)
    {
        if (principal.Role == Role.Module)
        {
            FlowRunDecider.RequireHeldBy(flowRun, dispatchId, principal.Module ?? string.Empty);
        }
    }

    /// <summary>
    /// Reads, decides, and saves through <paramref name="attempt"/>, and when another write landed on
    /// what it read before its save, does it all again from a fresh read: the decision is made again
    /// against the flow run as it now stands, so the write is refused only by a rule that flow run breaks.
    /// Only a run of <see cref="Attempts"/> concurrent writes refuses it with <paramref name="refusal"/>.
    /// </summary>
    private static async Task<T> DecidingAgainAsync<T>(
        Func<CancellationToken, Task<T>> attempt, string refusal, CancellationToken cancellationToken)
    {
        for (int tried = 1; ; tried++)
        {
            try
            {
                return await attempt(cancellationToken);
            }
            catch (ConcurrencyException) when (tried < Attempts)
            {
                // Another write landed between this read and its save; read again and decide again.
            }
            catch (ConcurrencyException)
            {
                throw new DomainException(refusal);
            }
        }
    }

    private static async Task ReleaseAsync(IDocumentSession session, FlowRun flowRun, ParcelFlowRunReleased released, CancellationToken cancellationToken)
    {
        await AppendReleaseAsync(session, flowRun, released, cancellationToken);
        await session.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Appends the release to the parcel's stream, guarded by its version, when the parcel names the
    /// flow run as its live one, and returns the parcel's stream, its aggregate as the release leaves it, unsaved.
    /// </summary>
    private static async Task<IEventStream<Parcel>> AppendReleaseAsync(
        IDocumentSession session, FlowRun flowRun, ParcelFlowRunReleased released, CancellationToken cancellationToken)
    {
        var parcelStream = await session.Events.FetchForWriting<Parcel>(flowRun.ParcelId, cancellationToken);
        Parcel parcel = parcelStream.Aggregate ?? throw ParcelNotFound(flowRun.ParcelId, session.TenantId);

        // A parcel names only its live flow run; releasing one it does not name would clear another's hold.
        if (parcel.LiveFlowRunId == flowRun.Id)
        {
            parcelStream.AppendOne(released);
            parcel.Apply(released);
        }

        return parcelStream;
    }

    /// <summary>Saves, turning a failed version check into a refusal that says what moved.</summary>
    private static async Task SaveGuardedAsync(IDocumentSession session, string refusal, CancellationToken cancellationToken)
    {
        try
        {
            await session.SaveChangesAsync(cancellationToken);
        }
        catch (ConcurrencyException)
        {
            throw new DomainException(refusal);
        }
    }

    /// <summary>
    /// Reads, decides, and saves once through <paramref name="attempt"/>, turning a failed version check into
    /// <paramref name="refusal"/> rather than reading again.
    /// </summary>
    private static async Task<T> SaveGuardedAsync<T>(
        Func<CancellationToken, Task<T>> attempt, string refusal, CancellationToken cancellationToken)
    {
        try
        {
            return await attempt(cancellationToken);
        }
        catch (ConcurrencyException)
        {
            throw new DomainException(refusal);
        }
    }

    private static string FlowRunOrParcelChanged(Guid flowRunId) =>
        $"Flow run {Ids.Short(flowRunId)} or its parcel kept changing while this was being recorded, so nothing was. Read them again and retry.";

    private static string ParcelChanged(Guid parcelId) =>
        $"A parcel has at most one live flow run; parcel {Ids.Short(parcelId)} or its flow run changed while this was being recorded, so nothing was. Read them again and retry.";

    /// <summary>A flow run keeps the flow version it started under; a newer version applies to new flow runs only.</summary>
    private async Task<Flow> RequireStartedUnderFlowAsync(string project, FlowRun flowRun, CancellationToken cancellationToken)
    {
        Definition? found = await definitions.ResolveByHashAsync(project, DefinitionKind.Flow, flowRun.FlowHash, cancellationToken);
        return found is null
            ? throw new DomainException($"The '{flowRun.FlowName}' flow version {flowRun.FlowHash} that flow run {Ids.Short(flowRun.Id)} started under is no longer held.")
            : Flow.FromJson(found.Content);
    }

    private static DomainException ParcelNotFound(Guid parcelId, string project) =>
        new($"No parcel {Ids.Short(parcelId)} in project '{project}'.");

    private static DomainException FlowRunNotFound(Guid flowRunId, string project) =>
        new($"No flow run {Ids.Short(flowRunId)} in project '{project}'.");
}
