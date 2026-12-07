using System.Text.Json;
using Coanda.Core.Agents;
using Coanda.Core.Definitions;
using Coanda.Core.FlowRuns.Events;
using Coanda.Core.Flows;
using Coanda.Core.Parcels;
using Coanda.Core.Parcels.Events;
using Coanda.Core.Registry;
using Coanda.Core.Types;

namespace Coanda.Core.FlowRuns;

/// <summary>
/// The rules of a flow run's record, as pure decisions: given the flow, the flow run (or the parcel, to
/// start one), and an intent, either the events that record it or a <see cref="DomainException"/>
/// quoting the rule. A flow run is live while it runs or is paused, and a parcel has at most one live
/// flow run; starting, ending, and stopping therefore also decide the parcel event that records it.
/// </summary>
public static class FlowRunDecider
{
    public static (FlowRunStarted Started, ParcelFlowRunAttached Attached) Start(
        Flow flow, int flowVersion, Parcel parcel, string startedBy, DateTimeOffset now)
    {
        if (parcel.IsClosed)
        {
            throw new DomainException($"Parcel {Ids.Short(parcel.Id)} is closed ({parcel.Resolution}); a flow run starts only on an open parcel.");
        }

        if (!flow.Accepts.Any(type => DefinitionResolution.SameName(type, parcel.TypeName)))
        {
            throw new DomainException(
                $"Flow '{flow.Name}' accepts parcels of type {string.Join(", ", flow.Accepts)}, not '{parcel.TypeName}'.");
        }

        if (parcel.LiveFlowRunId is Guid live)
        {
            throw new DomainException(
                $"A parcel has at most one live flow run; parcel {Ids.Short(parcel.Id)} already has flow run {Ids.Short(live)}, which must end or be stopped first.");
        }

        FlowStep first = flow.First
            ?? throw new DomainException($"Flow '{flow.Name}' has no steps, so a flow run has nowhere to start.");
        Guid flowRunId = Ids.New();
        var started = new FlowRunStarted(
            flowRunId, parcel.Id, flow.Name, flowVersion, flow.Hash, startedBy, first.Name, KindOf(first), PerformerOf(first), now,
            FirstStepMembers: first.IsGroup ? [.. first.Members ?? []] : null);
        return (started, new ParcelFlowRunAttached(parcel.Id, flowRunId, now));
    }

    /// <summary>
    /// Starts the next link of a chain: a flow run of a flow whose follow matches the ended
    /// <paramref name="parent"/>, on the parent's parcel, recording the parent, the chain's root,
    /// and a depth one greater than the parent's. Every rule of <see cref="Start"/> holds too.
    /// </summary>
    public static (FlowRunStarted Started, ParcelFlowRunAttached Attached) Follow(
        Flow flow, int flowVersion, Parcel parcel, FlowRun parent, string startedBy, DateTimeOffset now)
    {
        FlowFollow follow = flow.Follow
            ?? throw new DomainException($"Flow '{flow.Name}' declares no follow, so no flow run's end starts it.");

        if (parent.Status != FlowRunStatus.Ended)
        {
            throw new DomainException(
                $"Flow run {Ids.Short(parent.Id)} {Describe(parent.Status)}; a follow starts only from a flow run that reached its end.");
        }

        if (parent.ParcelId != parcel.Id)
        {
            throw new DomainException(
                $"Flow run {Ids.Short(parent.Id)} ran on parcel {Ids.Short(parent.ParcelId)}; a follow runs on the parcel of the flow run it follows, not {Ids.Short(parcel.Id)}.");
        }

        bool outcomeMatches = string.Equals(parent.Outcome, follow.Outcome, StringComparison.Ordinal);
        bool flowMatches = follow.Flow is null || DefinitionResolution.SameName(parent.FlowName, follow.Flow);
        if (!outcomeMatches || !flowMatches)
        {
            throw new DomainException(
                $"Flow '{flow.Name}' follows the outcome '{follow.Outcome}'{(follow.Flow is null ? string.Empty : $" of flow '{follow.Flow}'")}; flow run {Ids.Short(parent.Id)} of flow '{parent.FlowName}' ended with '{parent.Outcome}'.");
        }

        (FlowRunStarted started, ParcelFlowRunAttached attached) = Start(flow, flowVersion, parcel, startedBy, now);
        return (started with { ParentFlowRunId = parent.Id, RootFlowRunId = parent.RootFlowRunId, Depth = parent.Depth + 1 }, attached);
    }

    public static StepStarted StartStep(Flow flow, FlowRun flowRun, string step, DateTimeOffset now)
    {
        RequireFlow(flow, flowRun);
        RequireRunning(flowRun, "start a step");

        FlowStep entered = flow.Step(step)
            ?? throw new DomainException($"Flow '{flow.Name}' has no step '{step}'; a flow run enters only a step its flow has.");
        return entered.IsGroup
            ? throw new DomainException($"Step '{entered.Name}' of flow '{flow.Name}' is a group step; a flow run enters it as a group, not as a step.")
            : new StepStarted(flowRun.Id, entered.Name, KindOf(entered), PerformerOf(entered), now);
    }

    /// <summary>
    /// Records the flow run entering the group step <paramref name="step"/>: one more visit to the group and no
    /// spawn. Its members are entered apart (<see cref="EnterMembers"/>), once the group's rules and the spawn cap
    /// allow every one of them.
    /// </summary>
    public static GroupStepStarted StartGroup(Flow flow, FlowRun flowRun, string step, DateTimeOffset now)
    {
        RequireFlow(flow, flowRun);
        RequireRunning(flowRun, "start a step");

        FlowStep entered = flow.Step(step)
            ?? throw new DomainException($"Flow '{flow.Name}' has no step '{step}'; a flow run enters only a step its flow has.");
        return entered is { IsGroup: true }
            ? new GroupStepStarted(flowRun.Id, entered.Name, [.. entered.Members ?? []], now)
            : throw new DomainException($"Step '{entered.Name}' of flow '{flow.Name}' is not a group step; a flow run enters it as a step, not as a group.");
    }

    /// <summary>
    /// Records the current group visit entering every one of its members at once, each an agent step visit of its
    /// own: refused unless the flow run stands at a group step whose visit has recorded nothing and entered no member,
    /// and unless the interpreter finds the group keeps its rules and the spawn cap covers every member
    /// (<see cref="Interpreter.GroupPause"/>), so a group visit enters all of its members or none.
    /// </summary>
    public static GroupMembersEntered EnterMembers(Flow flow, FlowRun flowRun, DateTimeOffset now)
    {
        RequireFlow(flow, flowRun);
        RequireRunning(flowRun, "enter a group's members");
        FlowRunStepEntry current = flowRun.Current
            ?? throw new DomainException($"Flow run {Ids.Short(flowRun.Id)} has entered no step, so it has no group whose members to enter.");

        if (current.Kind != StepKind.GroupStep)
        {
            throw new DomainException($"Step '{current.Step}' is {KindWords(current.Kind)}; only a group step's visit enters members.");
        }

        if (current.IsRecorded || flowRun.OpenMembers.Count > 0)
        {
            throw new DomainException(
                $"Group step '{current.Step}' has already entered its members on this visit; the flow run enters the group again before it enters them again.");
        }

        FlowStep group = StepOf(flow, current.Step);
        int members = group.Members?.Count ?? 0;
        if (Interpreter.GroupPause(flow, flowRun.Position, members) is { } pause)
        {
            throw new DomainException(pause);
        }

        return new GroupMembersEntered(
            flowRun.Id, group.Name, [.. (group.Members ?? []).Select(member => new GroupMember(member, StepOf(flow, member).Agent ?? string.Empty))], now);
    }

    /// <summary>
    /// Records the joined result of the current group visit once every member it entered has answered: the
    /// interpreter's join of their answers (<see cref="Interpreter.Join"/>), refused with its reason when a
    /// member's answer joins nothing.
    /// </summary>
    public static GroupJoined Join(Flow flow, FlowRun flowRun, DateTimeOffset now)
    {
        RequireFlow(flow, flowRun);
        RequireRunning(flowRun, "join a group's answers");
        FlowRunStepEntry current = flowRun.Current
            ?? throw new DomainException($"Flow run {Ids.Short(flowRun.Id)} has entered no step, so it has no group to join.");

        if (current.Kind != StepKind.GroupStep)
        {
            throw new DomainException($"Step '{current.Step}' is {KindWords(current.Kind)}; only a group step joins its members' answers.");
        }

        if (current.IsRecorded)
        {
            throw new DomainException($"Group step '{current.Step}' already holds its joined result for this visit.");
        }

        FlowStep group = StepOf(flow, current.Step);
        IReadOnlyList<FlowRunStepEntry> members = flowRun.OpenMembers;
        FlowRunStepEntry? waiting = members.FirstOrDefault(member => member.Answer is null);
        if (members.Count == 0 || waiting is not null)
        {
            string what = waiting is null ? "has entered no member" : $"has no answer from member '{waiting.Step}'";
            throw new DomainException($"Group step '{current.Step}' {what} on this visit, so it has nothing to join yet.");
        }

        GroupJoin joined = Interpreter.Join(
            flow, group, members.ToDictionary(member => member.Step, member => member.Answer.GetValueOrDefault(), StringComparer.Ordinal));
        return joined.Result is JsonElement result
            ? new GroupJoined(flowRun.Id, group.Name, result, now)
            : throw new DomainException(joined.Refusal ?? $"Group step '{group.Name}' could not join its members' answers.");
    }

    /// <summary>
    /// Records that the member <paramref name="step"/> of the open group visit ended without an answer, for
    /// <paramref name="reason"/>, keeping on its own visit the <paramref name="usage"/> it reported and, when it gave
    /// no valid answer after its retry, the hashes of its session's prompt and transcript, given together and only
    /// with the <paramref name="session"/> the visit still expects. The members after it still run.
    /// </summary>
    public static AgentStepUnanswered Unanswered(
        Flow flow,
        FlowRun flowRun,
        string step,
        string agent,
        string reason,
        DateTimeOffset now,
        Measurement? usage = null,
        Guid? session = null,
        string? promptHash = null,
        string? transcriptHash = null)
    {
        RequireFlow(flow, flowRun);
        RequireRunning(flowRun, "record a member ending without an answer");
        FlowRunStepEntry member = RequireCurrent(flowRun, step, "a member's end without an answer");

        if (member.Group is not string group)
        {
            throw new DomainException($"Step '{member.Step}' is no group's member; an agent step that ends without an answer pauses its flow run.");
        }

        if (!string.Equals(member.Performer, agent, StringComparison.Ordinal))
        {
            throw new DomainException($"Step '{member.Step}' names the agent '{member.Performer}'; an end from '{agent}' is not its end.");
        }

        if (member.UnansweredAt is not null)
        {
            throw new DomainException($"Member '{member.Step}' already ended without an answer on its latest launch; a resume performs it again.");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new DomainException("A member's end without an answer records why; give a reason.");
        }

        if (session is Guid sessionId)
        {
            RequireExpected(member, sessionId, "an end without an answer");
        }

        if (usage is not null)
        {
            RequireMeasurement(usage);
        }

        RequireFileHashes(promptHash, transcriptHash, "A member's end without an answer");
        if (promptHash is not null && session is null)
        {
            throw new DomainException("A member's end without an answer records the hashes of a session's files only for the session it names; none was given.");
        }

        return new AgentStepUnanswered(flowRun.Id, group, member.Step, agent, reason.Trim(), now, session, usage, promptHash, transcriptHash);
    }

    /// <summary>
    /// Records the answer the session <paramref name="sessionId"/> gave for the current agent step
    /// step. Only the session the visit currently expects may answer it: the one its latest launch
    /// returned, with no resume since that launch. The <paramref name="promptHash"/> and
    /// <paramref name="transcriptHash"/> of the session's files are given together or not at all.
    /// </summary>
    public static AgentStepAnswered Answer(
        Flow flow,
        FlowRun flowRun,
        string step,
        string agent,
        Guid sessionId,
        string agentHash,
        ModelSpec model,
        JsonElement answer,
        Measurement measurement,
        DateTimeOffset now,
        string? promptHash = null,
        string? transcriptHash = null)
    {
        RequireFlow(flow, flowRun);
        RequireRunning(flowRun, "record an answer");
        FlowRunStepEntry current = RequireCurrent(flowRun, step, "an answer");

        if (current.Kind != StepKind.AgentStep)
        {
            throw new DomainException(current.Kind == StepKind.GroupStep
                ? $"Step '{current.Step}' is a group step; its members answer, each on its own visit."
                : $"Step '{current.Step}' is a system step; it takes a result, not an answer.");
        }

        if (!string.Equals(current.Performer, agent, StringComparison.Ordinal))
        {
            throw new DomainException($"Step '{current.Step}' names the agent '{current.Performer}'; an answer from '{agent}' is not its answer.");
        }

        if (string.IsNullOrWhiteSpace(agentHash))
        {
            throw new DomainException("An answer records the content hash of the agent that gave it; none was given.");
        }

        if (string.IsNullOrWhiteSpace(model.Vendor) || string.IsNullOrWhiteSpace(model.Model) || string.IsNullOrWhiteSpace(model.Effort))
        {
            throw new DomainException("An answer records the model spec it ran on: a vendor, a model, and an effort.");
        }

        RequireMeasurement(measurement);
        RequireFileHashes(promptHash, transcriptHash, "An answer");
        RequireExpected(current, sessionId, "an answer");

        return new AgentStepAnswered(flowRun.Id, current.Step, agent, agentHash.Trim(), model, answer.Clone(), measurement, now, promptHash, transcriptHash, current.Group);
    }

    /// <summary>
    /// Counts one more spawn for a resumed agent step whose visit paused without an answer, which
    /// is performed again on the same visit and adds no visit. It is counted once per resume, and
    /// never past the flow's spawn cap; a visit's first spawn is counted when the step is entered.
    /// </summary>
    public static AgentStepRespawned Respawn(Flow flow, FlowRun flowRun, string step, DateTimeOffset now)
    {
        RequireFlow(flow, flowRun);
        RequireRunning(flowRun, "spawn its agent step again");
        FlowRunStepEntry current = RequireCurrent(flowRun, step, "a spawn");

        if (current.Kind != StepKind.AgentStep)
        {
            throw new DomainException(current.Kind == StepKind.GroupStep
                ? $"Step '{current.Step}' is a group step; its members spawn their agents, each on its own visit."
                : $"Step '{current.Step}' is a system step; only an agent step spawns an agent.");
        }

        if (current.ResumedAt is null)
        {
            throw new DomainException(
                $"Step '{current.Step}' has not been resumed since it was entered; its visit's spawn was counted when the flow run entered it.");
        }

        if (current.RespawnedAt is not null)
        {
            throw new DomainException(
                $"Step '{current.Step}' already counted a spawn for its latest resume; a resume spawns its agent step again once.");
        }

        if (current.SpawnedAt is null)
        {
            throw new DomainException(
                $"Step '{current.Step}' has not launched its agent on the spawn it last counted; a resume uses that spawn before it counts another.");
        }

        if (flowRun.Spawns >= flow.SpawnCap)
        {
            throw new DomainException(
                $"Flow '{flow.Name}' reached its spawn cap of {flow.SpawnCap}; performing agent step '{current.Step}' again would spawn another agent.");
        }

        return new AgentStepRespawned(flowRun.Id, current.Step, current.Performer, now, current.Group);
    }

    /// <summary>
    /// Records that the current agent step launched its agent, the definition whose content hash
    /// is <paramref name="agentHash"/> on the model spec <paramref name="model"/>, giving its session
    /// <paramref name="skills"/>, on the spawn its visit last counted. A restart that launches the same
    /// visit again records it again, counting nothing.
    /// </summary>
    public static AgentStepSpawned Spawn(
        Flow flow, FlowRun flowRun, string step, string agentHash, ModelSpec model, IReadOnlyList<LaunchedSkill> skills, DateTimeOffset now)
    {
        RequireFlow(flow, flowRun);
        RequireRunning(flowRun, "launch its agent step");
        FlowRunStepEntry current = RequireCurrent(flowRun, step, "a launch");

        if (current.Kind != StepKind.AgentStep)
        {
            throw new DomainException(current.Kind == StepKind.GroupStep
                ? $"Step '{current.Step}' is a group step; its members spawn their agents, each on its own visit."
                : $"Step '{current.Step}' is a system step; only an agent step spawns an agent.");
        }

        if (string.IsNullOrWhiteSpace(agentHash))
        {
            throw new DomainException("A launch records the content hash of the agent it launches; none was given.");
        }

        if (model is null || string.IsNullOrWhiteSpace(model.Vendor) || string.IsNullOrWhiteSpace(model.Model) || string.IsNullOrWhiteSpace(model.Effort))
        {
            throw new DomainException("A launch records the model spec its agent runs on: a vendor, a model, and an effort.");
        }

        ArgumentNullException.ThrowIfNull(skills);
        foreach (LaunchedSkill? skill in skills)
        {
            if (skill is null
                || string.IsNullOrWhiteSpace(skill.Name)
                || string.IsNullOrWhiteSpace(skill.Module)
                || string.IsNullOrWhiteSpace(skill.Version)
                || skill.Hash is null
                || !FileHash.IsHash(skill.Hash))
            {
                throw new DomainException(
                    $"A launch records each skill it gives its session with the skill's name, the module that ships it, that module's version, and the {FileHash.Prefix} content hash of the skill's folder; '{skill?.Name}' was given without them.");
            }
        }

        return new AgentStepSpawned(flowRun.Id, current.Step, current.Performer, agentHash.Trim(), model, now, Ids.New(), [.. skills], current.Group);
    }

    /// <summary>
    /// Records the session the executor returned for the current agent step's latest launch,
    /// once per launch: a launch must be recorded first, and a later launch or a resume's counted
    /// spawn clears the session it held.
    /// </summary>
    public static AgentStepSessionOpened OpenSession(Flow flow, FlowRun flowRun, string step, Guid sessionId, DateTimeOffset now)
    {
        RequireFlow(flow, flowRun);
        RequireRunning(flowRun, "record its agent step's session");
        FlowRunStepEntry current = RequireCurrent(flowRun, step, "a session");

        if (current.Kind != StepKind.AgentStep)
        {
            throw new DomainException(current.Kind == StepKind.GroupStep
                ? $"Step '{current.Step}' is a group step; its members run their agents' sessions, each on its own visit."
                : $"Step '{current.Step}' is a system step; only an agent step runs an agent's session.");
        }

        if (current.SpawnedAt is null)
        {
            throw new DomainException(
                $"Step '{current.Step}' has not recorded the launch of its agent on the spawn it last counted; a session belongs to a recorded launch.");
        }

        if (current.SessionId is Guid held)
        {
            throw new DomainException(
                $"Step '{current.Step}' already holds session {Ids.Short(held)} for its latest launch; a launch returns one session.");
        }

        return sessionId == Guid.Empty
            ? throw new DomainException("A session is recorded by its id; none was given.")
            : new AgentStepSessionOpened(flowRun.Id, current.Step, sessionId, now, current.Group);
    }

    public static SystemStepCompleted Complete(Flow flow, FlowRun flowRun, string step, string systemStep, JsonElement result, DateTimeOffset now)
    {
        RequireFlow(flow, flowRun);
        RequireRunning(flowRun, "record a result");
        FlowRunStepEntry current = RequireCurrent(flowRun, step, "a result");

        if (current.Kind != StepKind.SystemStep)
        {
            throw new DomainException(current.Kind == StepKind.GroupStep
                ? $"Step '{current.Step}' is a group step; it records the joined result of its members' answers, not a result."
                : $"Step '{current.Step}' is an agent step; it takes an answer, not a result.");
        }

        if (!string.Equals(current.Performer, systemStep, StringComparison.Ordinal))
        {
            throw new DomainException($"Step '{current.Step}' names the system step '{current.Performer}'; a result from '{systemStep}' is not its result.");
        }

        return new SystemStepCompleted(flowRun.Id, current.Step, systemStep, result.Clone(), now);
    }

    /// <summary>
    /// Records the id the current system step is dispatched under, minted here, before the daemon
    /// calls the step. A visit that holds a dispatch with no outcome and no resume since is not
    /// dispatched under a new id: the daemon asks that dispatch's status instead.
    /// </summary>
    public static SystemStepDispatched Dispatch(Flow flow, FlowRun flowRun, string step, DateTimeOffset now)
    {
        RequireFlow(flow, flowRun);
        RequireRunning(flowRun, "dispatch a system step");
        FlowRunStepEntry current = RequireCurrent(flowRun, step, "a dispatch");

        if (current.Kind != StepKind.SystemStep)
        {
            throw new DomainException($"Step '{current.Step}' is {KindWords(current.Kind)}; only a system step is dispatched.");
        }

        if (current is { AwaitsDispatch: true, DispatchId: Guid held })
        {
            throw new DomainException(
                $"Step '{current.Step}' holds dispatch {Ids.Short(held)}, which has no outcome and has not been resumed since; its status is asked, and it is not dispatched under a new id.");
        }

        return new SystemStepDispatched(flowRun.Id, current.Step, current.Performer, Ids.New(), now);
    }

    /// <summary>
    /// Records the result the current system step's dispatch <paramref name="dispatchId"/> finished
    /// with, as that dispatch's outcome: the flow run is running, and the dispatch is the visit's
    /// latest, holds no outcome yet, and has not been replaced by a resume.
    /// </summary>
    public static SystemStepCompleted CompleteDispatch(Flow flow, FlowRun flowRun, Guid dispatchId, JsonElement result, DateTimeOffset now)
    {
        RequireFlow(flow, flowRun);
        FlowRunStepEntry current = RequireOutcomeAccepted(flowRun, dispatchId);
        return new SystemStepCompleted(flowRun.Id, current.Step, current.Performer, result.Clone(), now, dispatchId);
    }

    /// <summary>
    /// The current visit of <paramref name="flowRun"/> when it would take an outcome under
    /// <paramref name="dispatchId"/> now: the flow run is running, and the dispatch is the visit's
    /// latest, holds no outcome yet, and has not been replaced by a resume. Otherwise it refuses with
    /// the rule the outcome command quotes.
    /// </summary>
    public static FlowRunStepEntry RequireOutcomeAccepted(FlowRun flowRun, Guid dispatchId)
    {
        RequireRunning(flowRun, "record a dispatch's outcome");
        return RequireDispatch(flowRun, dispatchId);
    }

    /// <summary>
    /// The current visit of <paramref name="flowRun"/> when the module <paramref name="module"/> holds
    /// its dispatch <paramref name="dispatchId"/>: the visit would take an outcome under that id now
    /// (<see cref="RequireOutcomeAccepted"/>), and the system step it performs, as the visit recorded it,
    /// has the form <c>&lt;module&gt;/&lt;step&gt;</c> with that module before the slash; an unprefixed
    /// system step is no module's.
    /// </summary>
    public static FlowRunStepEntry RequireHeldBy(FlowRun flowRun, Guid dispatchId, string module)
    {
        FlowRunStepEntry current = RequireOutcomeAccepted(flowRun, dispatchId);
        if (string.Equals(ModuleNames.PrefixOf(current.Performer), module, StringComparison.Ordinal))
        {
            return current;
        }

        throw new DomainException(
            $"Dispatch {Ids.Short(dispatchId)} of flow run {Ids.Short(flowRun.Id)} is a dispatch of the system step '{current.Performer}', which is not module '{module}''s; a module writes only on a dispatch of one of its own steps.");
    }

    /// <summary>
    /// Pauses the flow run as the outcome of the current system step's dispatch
    /// <paramref name="dispatchId"/>, under every rule of <see cref="CompleteDispatch"/> and of a pause.
    /// </summary>
    public static FlowRunPaused PauseDispatch(
        Flow flow, FlowRun flowRun, Guid dispatchId, string reason, string lever, string pausedBy, DateTimeOffset now)
    {
        FlowRunPaused paused = Pause(flow, flowRun, reason, lever, pausedBy, now);
        RequireDispatch(flowRun, dispatchId);
        return paused with { DispatchId = dispatchId };
    }

    /// <summary>
    /// Records what an agent step on the current step spent when neither its answer nor its pause was
    /// recorded: a person paused or stopped the flow run while it ran, or its visit no longer expects
    /// the session <paramref name="sessionId"/>. A running, paused, or stopped flow run accepts it, and
    /// it changes nothing but the flow run's cost.
    /// </summary>
    public static AgentStepUsageRecorded RecordUsage(
        Flow flow, FlowRun flowRun, string step, string agent, Guid sessionId, Measurement usage, DateTimeOffset now)
    {
        RequireFlow(flow, flowRun);

        if (flowRun.Status is not (FlowRunStatus.Running or FlowRunStatus.Paused or FlowRunStatus.Stopped))
        {
            throw new DomainException(
                $"Flow run {Ids.Short(flowRun.Id)} {Describe(flowRun.Status)}; an agent step's usage is recorded on a running, paused, or stopped flow run.");
        }

        FlowRunStepEntry at = flowRun.Current
            ?? throw new DomainException($"Flow run {Ids.Short(flowRun.Id)} has entered no step, so an agent step's usage has nowhere to go.");

        FlowRunStepEntry current = string.Equals(at.Step, step, StringComparison.Ordinal)
            ? at
            : flowRun.OpenMember(step) ?? throw new DomainException(at.Kind == StepKind.GroupStep
                ? $"Flow run {Ids.Short(flowRun.Id)} is at group step '{at.Step}'; an agent step's usage is recorded only for the current step or a member its open visit entered, not '{step}'."
                : $"Flow run {Ids.Short(flowRun.Id)} is at step '{at.Step}'; an agent step's usage is recorded only for the current step, not '{step}'.");

        if (current.Kind != StepKind.AgentStep)
        {
            throw new DomainException(current.Kind == StepKind.GroupStep
                ? $"Step '{current.Step}' is a group step; its members report usage, each on its own visit."
                : $"Step '{current.Step}' is a system step; only an agent step reports usage.");
        }

        if (!string.Equals(current.Performer, agent, StringComparison.Ordinal))
        {
            throw new DomainException($"Step '{current.Step}' names the agent '{current.Performer}'; usage from '{agent}' is not its usage.");
        }

        if (sessionId == Guid.Empty)
        {
            throw new DomainException("An agent step's usage is recorded with the session that reported it; none was given.");
        }

        RequireMeasurement(usage);

        return new AgentStepUsageRecorded(flowRun.Id, current.Step, agent, sessionId, usage, now, current.Group);
    }

    /// <summary>
    /// Pauses a running flow run; <paramref name="usage"/> is what an agent step that paused without an
    /// answer reported. When the agent step's <paramref name="session"/> is given, the current visit
    /// must still expect that session, as it must for an answer. The <paramref name="promptHash"/> and
    /// <paramref name="transcriptHash"/> of the session's files are given together, and only with the session.
    /// </summary>
    public static FlowRunPaused Pause(
        Flow flow,
        FlowRun flowRun,
        string reason,
        string lever,
        string pausedBy,
        DateTimeOffset now,
        Measurement? usage = null,
        Guid? session = null,
        string? promptHash = null,
        string? transcriptHash = null)
    {
        RequireFlow(flow, flowRun);
        RequireRunning(flowRun, "pause it");

        if (session is Guid sessionId)
        {
            FlowRunStepEntry current = flowRun.Current
                ?? throw new DomainException($"Flow run {Ids.Short(flowRun.Id)} has entered no step, so no agent step's session can pause it.");
            RequireExpected(current, sessionId, "a pause");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new DomainException("A pause records why the flow run stopped; give a reason.");
        }

        if (string.IsNullOrWhiteSpace(lever))
        {
            throw new DomainException("A pause records the lever a person acts on to resume the flow run; give a lever.");
        }

        if (usage is not null)
        {
            RequireMeasurement(usage);
        }

        RequireFileHashes(promptHash, transcriptHash, "A pause");
        if (promptHash is not null && session is null)
        {
            throw new DomainException("A pause records the hashes of a session's files only for the agent step session it names; none was given.");
        }

        return new FlowRunPaused(
            flowRun.Id, reason.Trim(), lever.Trim(), pausedBy, now, usage, PromptHash: promptHash, TranscriptHash: transcriptHash, Group: GroupAt(flowRun));
    }

    /// <summary>The most characters a resume's answer holds after trimming, as <see cref="string.Length"/> counts them.</summary>
    public const int ResumeAnswerMaxLength = 200;

    /// <summary>
    /// Resumes a paused flow run. An <paramref name="answer"/>, when given, is recorded trimmed for the
    /// visit the resume lands on: it is a single line of at most <see cref="ResumeAnswerMaxLength"/>
    /// characters, not blank, and given only to a wait-for-human step whose visit has recorded nothing
    /// (a recorded visit is performed again as a new visit, and the answer would reach no step). It
    /// must also be one <see cref="WaitForHumanAnswer.Refusal"/> accepts: the transition the step would
    /// take on it routes on the answer and fires at the visit. Any other answer is refused.
    /// </summary>
    public static FlowRunResumed Resume(Flow flow, FlowRun flowRun, string? note, string? answer, string resumedBy, DateTimeOffset now)
    {
        RequireFlow(flow, flowRun);

        if (flowRun.Status != FlowRunStatus.Paused)
        {
            throw new DomainException($"Flow run {Ids.Short(flowRun.Id)} {Describe(flowRun.Status)}; only a paused flow run resumes.");
        }

        string? trimmed = answer is null
            ? null
            : ResumeAnswer(flow, flowRun, answer);
        return new FlowRunResumed(flowRun.Id, resumedBy, note?.Trim() ?? string.Empty, now, trimmed, GroupAt(flowRun));
    }

    /// <summary>
    /// The trimmed answer a resume records, refused when it breaks the answer's rule, would reach no
    /// step, or would reach a step that does not route on it: only an unrecorded visit to a
    /// wait-for-human step takes an answer, and only one <see cref="WaitForHumanAnswer.Refusal"/>
    /// accepts at that visit.
    /// </summary>
    private static string ResumeAnswer(Flow flow, FlowRun flowRun, string answer)
    {
        string trimmed = answer.Trim();
        if (trimmed.Length == 0)
        {
            throw new DomainException("A resume's answer is blank; give an answer that is not blank, or resume without one.");
        }

        if (answer.Any(char.IsControl))
        {
            throw new DomainException(
                "A resume's answer is a single line; it holds no carriage return, line feed, or other control character.");
        }

        if (trimmed.Length > ResumeAnswerMaxLength)
        {
            throw new DomainException(
                $"A resume's answer is at most {ResumeAnswerMaxLength} characters after trimming; this one is {trimmed.Length}.");
        }

        return flowRun.Current switch
        {
            null => throw new DomainException(
                $"Flow run {Ids.Short(flowRun.Id)} has entered no step, so an answer would reach no step; resume without one."),
            { Kind: StepKind.GroupStep } current => throw new DomainException(
                $"Flow run {Ids.Short(flowRun.Id)}'s current step '{current.Step}' is a group step, whose members are agent steps; a resume at a group takes no answer, so resume without one."),
            { } current when current is not { Kind: StepKind.SystemStep, Performer: CoreSystemSteps.WaitForHuman } => throw new DomainException(
                $"Flow run {Ids.Short(flowRun.Id)}'s current step '{current.Step}' is not a wait-for-human step; only a wait-for-human step takes an answer, so resume without one."),
            { IsRecorded: true } current => throw new DomainException(
                $"Flow run {Ids.Short(flowRun.Id)}'s visit of step '{current.Step}' has recorded, so the resume performs it again as a new visit and an answer would reach no step; resume without one."),
            { } current => WaitForHumanAnswer.Refusal(
                    flow, StepOf(flow, current.Step), flowRun.Position.VisitsTo(current.Step), flowRun.Position.Spawns, trimmed) is string refusal
                ? throw new DomainException(refusal)
                : trimmed,
        };
    }

    /// <summary>
    /// A running flow run's end with <paramref name="outcome"/>, and its parcel's release.
    /// <paramref name="closes"/> is the closing resolution the transition it ends through names, or
    /// null when that transition names none; the end is refused when it names one its flow neither
    /// declares nor names on a transition to end, so no end closes a parcel as its flow cannot.
    /// </summary>
    public static (FlowRunEnded Ended, ParcelFlowRunReleased Released) End(
        Flow flow, FlowRun flowRun, string outcome, string? closes, string endedBy, DateTimeOffset now)
    {
        RequireFlow(flow, flowRun);
        RequireRunning(flowRun, "end it");

        if (!flow.EndOutcomes.Contains(outcome))
        {
            throw new DomainException(
                $"Flow '{flow.Name}' ends with its declared outcome '{flow.Outcome}' or an outcome a transition to end names, not '{outcome}'.");
        }

        if (closes is not null)
        {
            RequireClosing(flow, closes);
        }

        return (new FlowRunEnded(flowRun.Id, outcome, endedBy, now), new ParcelFlowRunReleased(flowRun.ParcelId, flowRun.Id, now));
    }

    /// <summary>
    /// The close a flow run's end records beside its release: with <paramref name="closes"/>, the
    /// resolution the transition it ended through names, when that transition names one, otherwise
    /// with its flow's declared closing resolution, or null when neither names one. It is decided
    /// against <paramref name="released"/>, the parcel as the end's release leaves it, by every rule of
    /// <see cref="ParcelDecider.Close"/>, the gates the type binds to a close among them;
    /// <paramref name="closedBy"/> is the flow run's own principal, and the reason names the flow run,
    /// its flow, and where the resolution came from. A refusal quotes the close's rule.
    /// </summary>
    public static ParcelClosed? CloseOnEnd(
        Flow flow, FlowRun flowRun, string? closes, ParcelType type, GateSet gates, Parcel released, string closedBy, DateTimeOffset now)
    {
        if ((closes ?? flow.Closes) is not { } resolution)
        {
            return null;
        }

        RequireClosing(flow, resolution);

        if (released.Id != flowRun.ParcelId)
        {
            throw new DomainException(
                $"Flow run {Ids.Short(flowRun.Id)} runs on parcel {Ids.Short(flowRun.ParcelId)}; its end closes that parcel, not {Ids.Short(released.Id)}.");
        }

        string reason = closes is null
            ? $"Flow run {Ids.Short(flowRun.Id)} of flow '{flow.Name}' reached its end, and the flow closes its parcel as '{resolution}'."
            : $"Flow run {Ids.Short(flowRun.Id)} of flow '{flow.Name}' reached its end through a transition that closes its parcel as '{resolution}'.";
        try
        {
            return ParcelDecider.Close(type, gates, released, resolution, reason, closedBy, now);
        }
        catch (DomainException refused)
        {
            throw new DomainException(
                $"Flow run {Ids.Short(flowRun.Id)} of flow '{flow.Name}' reached its end, but its parcel could not be closed as '{resolution}', so neither the end nor the close was recorded: {refused.Message}");
        }
    }

    private static void RequireClosing(Flow flow, string resolution)
    {
        if (!flow.ClosingResolutions.Contains(resolution))
        {
            throw new DomainException(
                $"Flow '{flow.Name}' closes its parcel at its end only with its declared closing resolution or one a transition to end names, not '{resolution}'.");
        }
    }

    /// <summary>Stops a live flow run, running or paused, so that a pause nobody resumes does not hold its parcel forever.</summary>
    public static (FlowRunStopped Stopped, ParcelFlowRunReleased Released) Stop(FlowRun flowRun, string reason, string stoppedBy, DateTimeOffset now)
    {
        if (!flowRun.IsLive)
        {
            throw new DomainException($"Flow run {Ids.Short(flowRun.Id)} {Describe(flowRun.Status)}; only a live flow run stops.");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new DomainException("Stopping a flow run records why; give a reason.");
        }

        return (new FlowRunStopped(flowRun.Id, stoppedBy, reason.Trim(), now), new ParcelFlowRunReleased(flowRun.ParcelId, flowRun.Id, now));
    }

    private static void RequireMeasurement(Measurement measurement)
    {
        if (measurement.Tokens < 0 || measurement.CostUsd < 0 || measurement.Turns < 0 || measurement.Duration < TimeSpan.Zero)
        {
            throw new DomainException("A measurement is never negative: tokens, cost, turns, and duration are zero or more.");
        }

        long?[] counts = [measurement.InputTokens, measurement.OutputTokens, measurement.CacheReadTokens, measurement.CacheWriteTokens];
        switch (counts.Count(count => count is not null))
        {
            case 0:
                return;
            case < 4:
                throw new DomainException(
                    "A measurement splits its tokens into input, output, cache read, and cache write counts all together; only some were given.");
        }

        if (counts.Any(count => count < 0))
        {
            throw new DomainException("A measurement's token counts are never negative: input, output, cache read, and cache write are zero or more.");
        }

        Int128 sum = counts.Aggregate(Int128.Zero, (total, count) => total + (count ?? 0L));
        if (sum != measurement.Tokens)
        {
            throw new DomainException(
                $"A measurement's input, output, cache read, and cache write tokens sum to its total; they sum to {sum}, and its total is {measurement.Tokens}.");
        }
    }

    /// <summary>
    /// Refuses a prompt hash without a transcript hash or the other way round, and either one not
    /// written as <see cref="FileHash"/> writes it. Neither at all is accepted.
    /// </summary>
    private static void RequireFileHashes(string? promptHash, string? transcriptHash, string what)
    {
        switch (promptHash, transcriptHash)
        {
            case (null, null):
                return;
            case (null, _) or (_, null):
                throw new DomainException($"{what} records the hashes of its session's prompt and transcript together; only one was given.");
            case ({ } prompt, { } transcript) when !FileHash.IsHash(prompt) || !FileHash.IsHash(transcript):
                throw new DomainException(
                    $"{what} records each of its session's files as '{FileHash.Prefix}' and the 64 lowercase hexadecimal characters of its SHA-256 digest.");
        }
    }

    /// <summary>Refuses what a session reports unless the visit still expects that session.</summary>
    private static void RequireExpected(FlowRunStepEntry current, Guid sessionId, string what)
    {
        if (current.Expects(sessionId))
        {
            return;
        }

        string expected = current switch
        {
            { SessionId: Guid held, ResumedAt: not null } => $"was resumed after it launched session {Ids.Short(held)}, so the resume performs it again with a new spawn",
            { SessionId: Guid held } => $"expects session {Ids.Short(held)}",
            _ => "holds no session for its latest launch",
        };
        throw new DomainException(
            $"Step '{current.Step}' {expected}; {what} from session {Ids.Short(sessionId)} is not recorded on this visit.");
    }

    /// <summary>
    /// The current visit, when it takes an outcome for <paramref name="dispatchId"/>; otherwise a
    /// refusal naming why: the visit holds another dispatch or none, the dispatch has its outcome, or
    /// a resume has replaced it.
    /// </summary>
    private static FlowRunStepEntry RequireDispatch(FlowRun flowRun, Guid dispatchId)
    {
        FlowRunStepEntry current = flowRun.Current
            ?? throw new DomainException($"Flow run {Ids.Short(flowRun.Id)} has entered no step, so dispatch {Ids.Short(dispatchId)} has no outcome to record.");

        if (current.ExpectsDispatch(dispatchId))
        {
            return current;
        }

        string refusal = current switch
        {
            { Kind: StepKind.AgentStep } => "is an agent step, which is not dispatched",
            { DispatchId: null } => "holds no dispatch",
            { DispatchId: Guid held } when held != dispatchId => $"holds dispatch {Ids.Short(held)}, not {Ids.Short(dispatchId)}",
            { IsRecorded: true } or { DispatchOutcomeAt: not null } => $"already holds the outcome of dispatch {Ids.Short(dispatchId)}",
            _ => $"was resumed after dispatch {Ids.Short(dispatchId)}, so the resume dispatches it again under a new id",
        };
        throw new DomainException(
            $"Step '{current.Step}' of flow run {Ids.Short(flowRun.Id)} {refusal}; an outcome under dispatch {Ids.Short(dispatchId)} is not recorded.");
    }

    private static void RequireFlow(Flow flow, FlowRun flowRun)
    {
        if (!string.Equals(flow.Hash, flowRun.FlowHash, StringComparison.Ordinal))
        {
            throw new DomainException(
                $"Flow run {Ids.Short(flowRun.Id)} runs '{flowRun.FlowName}@{flowRun.FlowHash}', not '{flow.Name}@{flow.Hash}'; a flow run keeps the flow it started under.");
        }
    }

    private static void RequireRunning(FlowRun flowRun, string intent)
    {
        if (flowRun.Status != FlowRunStatus.Running)
        {
            throw new DomainException(
                $"Flow run {Ids.Short(flowRun.Id)} {Describe(flowRun.Status)}; only a running flow run can {intent}.");
        }
    }

    /// <summary>
    /// The visit <paramref name="what"/> is recorded on: the current step's when it is <paramref name="step"/>, or the
    /// visit of the member <paramref name="step"/> of the open group visit, found by its name. A visit that already
    /// holds what it recorded takes nothing more.
    /// </summary>
    private static FlowRunStepEntry RequireCurrent(FlowRun flowRun, string step, string what)
    {
        FlowRunStepEntry at = flowRun.Current
            ?? throw new DomainException($"Flow run {Ids.Short(flowRun.Id)} has entered no step, so {what} has nowhere to go.");

        FlowRunStepEntry current = string.Equals(at.Step, step, StringComparison.Ordinal)
            ? at
            : flowRun.OpenMember(step) ?? throw new DomainException(at.Kind == StepKind.GroupStep
                ? $"Flow run {Ids.Short(flowRun.Id)} is at group step '{at.Step}'; {what} is recorded only for the current step or a member its open visit entered, not '{step}'."
                : $"Flow run {Ids.Short(flowRun.Id)} is at step '{at.Step}'; {what} is recorded only for the current step, not '{step}'.");

        if (current.IsRecorded)
        {
            throw new DomainException(
                $"Step '{current.Step}' already holds what this visit recorded; the flow run enters the step again before it records another.");
        }

        return current;
    }

    private static string Describe(FlowRunStatus status) => status switch
    {
        FlowRunStatus.Running => "is running",
        FlowRunStatus.Paused => "is paused",
        FlowRunStatus.Ended => "has ended",
        FlowRunStatus.Stopped => "has been stopped",
        _ => $"is {status}",
    };

    private static FlowStep StepOf(Flow flow, string step) =>
        flow.Step(step)
            ?? throw new DomainException($"Flow '{flow.Name}' has no step '{step}'; the flow run's current step must be one of its steps.");

    private static StepKind KindOf(FlowStep step) => step switch
    {
        { IsGroup: true } => StepKind.GroupStep,
        { IsAgentStep: true } => StepKind.AgentStep,
        _ => StepKind.SystemStep,
    };

    private static string PerformerOf(FlowStep step) => KindOf(step) switch
    {
        StepKind.GroupStep => string.Empty,
        StepKind.AgentStep => step.Agent ?? string.Empty,
        _ => step.SystemStep ?? string.Empty,
    };

    private static string KindWords(StepKind kind) => kind switch
    {
        StepKind.AgentStep => "an agent step",
        StepKind.SystemStep => "a system step",
        StepKind.GroupStep => "a group step",
        _ => $"a step of kind {kind}",
    };

    /// <summary>The group step the flow run stands at, which a pause or a resume there names, or null when it stands at no group.</summary>
    private static string? GroupAt(FlowRun flowRun) =>
        flowRun.Current is { Kind: StepKind.GroupStep } current ? current.Step : null;
}
