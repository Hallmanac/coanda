using System.Collections.Immutable;
using System.Text.Json.Serialization;
using Coanda.Core.FlowRuns.Events;
using Coanda.Core.Flows;

namespace Coanda.Core.FlowRuns;

/// <summary>
/// One execution of a flow on a parcel. State changes only through <c>Apply</c>; the rules live in
/// <see cref="FlowRunDecider"/>. Replaying the events alone, without the flow, yields the same
/// <see cref="Position"/> the interpreter's start and apply produce, because every step entered
/// carries its kind. The one exception is <see cref="AgentStepRespawned"/>: a resumed agent step that
/// paused without an answer spawns again on the same visit, a position the interpreter never
/// produces, so the spawns count one more than the interpreter's entries alone would while the
/// visits stay as they were. The store snapshots this class inline, so it is also the document the
/// list and show queries read.
/// <para>
/// A group step's visit is its own entry, followed by one entry for each member its visit entered. A member's
/// event names its group and is folded onto that member's entry of the group's open visit by step name, never
/// onto the last entry, so the members' events fold to the same flow run in whatever order they interleave.
/// <see cref="Current"/> is the group's entry while the flow run stands at it.
/// </para>
/// </summary>
public sealed class FlowRun
{
    [JsonInclude]
    public Guid Id { get; private set; }
    [JsonInclude]
    public Guid ParcelId { get; private set; }
    [JsonInclude]
    public string FlowName { get; private set; } = string.Empty;
    /// <summary>Not called <c>Version</c>: the store gives an aggregate property of that name the stream's event count.</summary>
    [JsonInclude]
    public int FlowVersion { get; private set; }
    [JsonInclude]
    public string FlowHash { get; private set; } = string.Empty;
    [JsonInclude]
    public string StartedBy { get; private set; } = string.Empty;
    [JsonInclude]
    public DateTimeOffset StartedAt { get; private set; }
    [JsonInclude]
    public DateTimeOffset UpdatedAt { get; private set; }
    [JsonInclude]
    public FlowRunStatus Status { get; private set; }
    [JsonInclude]
    public string CurrentStep { get; private set; } = string.Empty;
    [JsonInclude]
    public Dictionary<string, int> Visits { get; private set; } = new(StringComparer.Ordinal);
    [JsonInclude]
    public int Spawns { get; private set; }
    [JsonInclude]
    public List<FlowRunStepEntry> Steps { get; private set; } = [];
    [JsonInclude]
    public string? PauseReason { get; private set; }
    [JsonInclude]
    public string? Lever { get; private set; }
    [JsonInclude]
    public string? Outcome { get; private set; }
    [JsonInclude]
    public string? StopReason { get; private set; }

    /// <summary>The flow run whose end started this one, or null when nothing did.</summary>
    [JsonInclude]
    public Guid? ParentFlowRunId { get; private set; }

    /// <summary>
    /// The first flow run of this one's chain; a flow run no follow started is its own root. A flow run
    /// recorded before chains existed has no root stored, and reads as its own root too.
    /// </summary>
    [JsonInclude]
    public Guid RootFlowRunId
    {
        get => rootFlowRunId == Guid.Empty ? Id : rootFlowRunId;
        private set => rootFlowRunId = value;
    }

    private Guid rootFlowRunId;

    /// <summary>How many follows lie between this flow run and its root: zero for the root.</summary>
    [JsonInclude]
    public int Depth { get; private set; }

    /// <summary>What the agent steps that paused the flow run without an answer reported spending, in US dollars.</summary>
    [JsonInclude]
    public decimal PausedCost { get; private set; }

    /// <summary>
    /// What the agent steps whose answer or pause was not recorded reported spending, in US dollars:
    /// those a person's pause or stop ended, those whose visit no longer expected their session, and the
    /// members of a group visit that ended without an answer.
    /// </summary>
    [JsonInclude]
    public decimal UnrecordedCost { get; private set; }

    /// <summary>
    /// What the flow run has recorded spending, in US dollars: the cost of every answered agent step, the
    /// usage every paused agent step reported, and the usage of every agent step whose answer or pause
    /// was not recorded. It is read from the recorded visits rather than kept as a running total, so
    /// a flow run recorded before costs were totalled counts its spend too.
    /// </summary>
    [JsonIgnore]
    public decimal Cost => Steps.Sum(entry => entry.Measurement?.CostUsd ?? 0m) + PausedCost + UnrecordedCost;

    /// <summary>The usage the agent step that paused the flow run reported, or null when the pause was not an agent step's.</summary>
    [JsonInclude]
    public Measurement? PauseUsage { get; private set; }

    /// <summary>
    /// The <see cref="FileHash"/> of the prompt of the session whose agent step paused the flow run
    /// after its retry, or null when the pause was any other, or was recorded before it was carried.
    /// </summary>
    [JsonInclude]
    public string? PausePromptHash { get; private set; }

    /// <summary>The <see cref="FileHash"/> of that session's transcript, or null as <see cref="PausePromptHash"/> is.</summary>
    [JsonInclude]
    public string? PauseTranscriptHash { get; private set; }

    /// <summary>Running or paused: the flow run still holds its parcel.</summary>
    public bool IsLive => Status is FlowRunStatus.Running or FlowRunStatus.Paused;

    /// <summary>
    /// The step entered last that is no group's member, which is the one an answer or a result is recorded
    /// against; while the flow run stands at a group step it is the group's visit, and its members are
    /// <see cref="OpenMembers"/>.
    /// </summary>
    [JsonIgnore]
    public FlowRunStepEntry? Current => CurrentIndex < 0 ? null : Steps[CurrentIndex];

    /// <summary>
    /// The member visits the current group visit has entered, in the order it entered them, or none when the
    /// current step is no group or its visit has entered no member yet.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<FlowRunStepEntry> OpenMembers =>
        CurrentIndex >= 0 && Steps[CurrentIndex] is { Kind: StepKind.GroupStep } group
            ? [.. Steps.Skip(CurrentIndex + 1).Where(entry => string.Equals(entry.Group, group.Step, StringComparison.Ordinal))]
            : [];

    /// <summary>The visit of <paramref name="step"/> among <see cref="OpenMembers"/>, or null when the open group visit has none.</summary>
    public FlowRunStepEntry? OpenMember(string step) =>
        OpenMembers.FirstOrDefault(entry => string.Equals(entry.Step, step, StringComparison.Ordinal));

    /// <summary>
    /// The visit the launch <paramref name="launchId"/> was recorded on, the current visit or one of the open group
    /// visit's members, or null when neither holds it as its latest launch.
    /// </summary>
    public FlowRunStepEntry? VisitOfLaunch(Guid launchId) =>
        Current is { } current && current.LaunchId == launchId
            ? current
            : OpenMembers.FirstOrDefault(entry => entry.LaunchId == launchId);

    /// <summary>
    /// Whether the flow run is running and the visit its launch <paramref name="launchId"/> was recorded on still
    /// expects that launch: see <see cref="FlowRunStepEntry.ExpectsLaunch"/>. That visit is the current one or a
    /// member of the open group visit, so a member's launch is expected only until that member has answered. Once
    /// this is false for a launch it is never true again, since every later launch carries an id of its own.
    /// </summary>
    public bool ExpectsLaunch(Guid launchId) =>
        Status == FlowRunStatus.Running && VisitOfLaunch(launchId) is { } visit && visit.ExpectsLaunch(launchId);

    private int CurrentIndex => Steps.FindLastIndex(entry => entry.Group is null);

    /// <summary>Where the flow run stands, as the interpreter reads it.</summary>
    [JsonIgnore]
    public FlowRunPosition Position => new(CurrentStep, Visits.ToImmutableDictionary(StringComparer.Ordinal), Spawns);

    public static FlowRun Create(FlowRunStarted started)
    {
        var flowRun = new FlowRun();
        flowRun.Apply(started);
        return flowRun;
    }

    public void Apply(FlowRunStarted started)
    {
        Id = started.FlowRunId;
        ParcelId = started.ParcelId;
        FlowName = started.FlowName;
        FlowVersion = started.FlowVersion;
        FlowHash = started.FlowHash;
        StartedBy = started.StartedBy;
        StartedAt = started.StartedAt;
        ParentFlowRunId = started.ParentFlowRunId;
        RootFlowRunId = started.RootFlowRunId ?? started.FlowRunId;
        Depth = started.Depth;
        Status = FlowRunStatus.Running;
        Enter(started.FirstStep, started.FirstStepKind, started.FirstStepPerformer, started.StartedAt);
    }

    public void Apply(StepStarted started) =>
        Enter(started.Step, started.Kind, started.Performer, started.StartedAt);

    /// <summary>One more visit to the group step entered, and no spawn, since its members are entered apart.</summary>
    public void Apply(GroupStepStarted started) =>
        Enter(started.Step, StepKind.GroupStep, string.Empty, started.StartedAt);

    /// <summary>One more visit to each member the group visit entered and one more spawn for each, each a visit of its own.</summary>
    public void Apply(GroupMembersEntered entered)
    {
        foreach (GroupMember member in entered.Members)
        {
            Visits[member.Step] = Visits.GetValueOrDefault(member.Step) + 1;
            Spawns += 1;
            Steps.Add(new FlowRunStepEntry
            {
                Step = member.Step,
                Kind = StepKind.AgentStep,
                Performer = member.Agent,
                StartedAt = entered.EnteredAt,
                Group = entered.Group,
            });
        }

        UpdatedAt = entered.EnteredAt;
    }

    /// <summary>The group visit's joined result, which its transitions route on.</summary>
    public void Apply(GroupJoined joined)
    {
        Record(entry => entry with { Result = joined.Result, RecordedAt = joined.JoinedAt, ResumedAt = null });
        UpdatedAt = joined.JoinedAt;
    }

    /// <summary>
    /// A member ended without an answer: its visit keeps what it spent and the hashes of its session's files, and
    /// expects its launch no more. The flow run's cost counts that spend as it counts any unrecorded spend.
    /// </summary>
    public void Apply(AgentStepUnanswered unanswered)
    {
        decimal cost = unanswered.Usage?.CostUsd ?? 0m;
        UnrecordedCost += cost;
        RecordMember(unanswered.Group, unanswered.Step, entry => entry with
        {
            UnansweredAt = unanswered.UnansweredAt,
            UnansweredReason = unanswered.Reason,
            UnansweredUsage = unanswered.Usage,
            UnansweredCost = entry.UnansweredCost + cost,
            PromptHash = unanswered.PromptHash ?? entry.PromptHash,
            TranscriptHash = unanswered.TranscriptHash ?? entry.TranscriptHash,
        });
        Touch(unanswered.UnansweredAt);
    }

    public void Apply(AgentStepAnswered answered)
    {
        Record(answered.Group, answered.Step, entry => entry with
        {
            AgentHash = answered.AgentHash,
            Model = answered.Model,
            Answer = answered.Answer,
            Measurement = answered.Measurement,
            PromptHash = answered.PromptHash,
            TranscriptHash = answered.TranscriptHash,
            RecordedAt = answered.AnsweredAt,
            ResumedAt = null,
        });
        Updated(answered.Group, answered.AnsweredAt);
    }

    /// <summary>One more spawn on the current visit, and no visit, since the step was not entered again.</summary>
    public void Apply(AgentStepRespawned respawned)
    {
        Spawns += 1;
        Record(respawned.Group, respawned.Step, entry => entry with { RespawnedAt = respawned.RespawnedAt, SpawnedAt = null, SessionId = null, LaunchId = null });
        Updated(respawned.Group, respawned.RespawnedAt);
    }

    /// <summary>
    /// The current visit launched its agent on the spawn it last counted; nothing more is counted.
    /// The launch performs the resume the visit held, so a restart that launches it again is not a
    /// resume. The visit holds the launched agent's hash and model spec and the skills the launch
    /// gave its session, and no session until the executor returns one for this launch. A member's launch
    /// performs the resume its group's visit held, so a restart that finds every member answered joins them
    /// rather than entering the group again.
    /// </summary>
    public void Apply(AgentStepSpawned spawned)
    {
        if (spawned.Group is not null)
        {
            Record(entry => entry with { ResumedAt = null });
        }

        Record(spawned.Group, spawned.Step, entry => entry with
        {
            SpawnedAt = spawned.SpawnedAt,
            ResumedAt = null,
            AgentHash = spawned.AgentHash,
            Model = spawned.Model,
            Skills = spawned.Skills,
            SessionId = null,
            LaunchId = spawned.LaunchId,
        });
        Updated(spawned.Group, spawned.SpawnedAt);
    }

    /// <summary>The current visit's latest launch returned its session.</summary>
    public void Apply(AgentStepSessionOpened opened)
    {
        Record(opened.Group, opened.Step, entry => entry with { SessionId = opened.SessionId });
        Updated(opened.Group, opened.OpenedAt);
    }

    /// <summary>
    /// The current system step visit is dispatched under a new id, which replaces any it held. The
    /// visit keeps its resume, which the dispatch carries to the step.
    /// </summary>
    public void Apply(SystemStepDispatched dispatched)
    {
        Record(entry => entry with
        {
            DispatchId = dispatched.DispatchId,
            DispatchedAt = dispatched.DispatchedAt,
            DispatchOutcomeAt = null,
            ResumedSinceDispatch = false,
        });
        UpdatedAt = dispatched.DispatchedAt;
    }

    public void Apply(SystemStepCompleted completed)
    {
        Record(entry => entry with
        {
            Result = completed.Result,
            RecordedAt = completed.CompletedAt,
            ResumedAt = null,
            DispatchOutcomeAt = OutcomeOf(entry, completed.DispatchId, completed.CompletedAt),
        });
        UpdatedAt = completed.CompletedAt;
    }

    public void Apply(FlowRunPaused paused)
    {
        Record(entry => entry with { DispatchOutcomeAt = OutcomeOf(entry, paused.DispatchId, paused.PausedAt) });
        Status = FlowRunStatus.Paused;
        PauseReason = paused.Reason;
        Lever = paused.Lever;
        PauseUsage = paused.Usage;
        PausePromptHash = paused.PromptHash;
        PauseTranscriptHash = paused.TranscriptHash;
        PausedCost += paused.Usage?.CostUsd ?? 0m;
        UpdatedAt = paused.PausedAt;
    }

    /// <summary>
    /// Only what the agent step spent is kept, and a member's visit keeps it too; the pause, the visit, and the
    /// status stay as they are.
    /// </summary>
    public void Apply(AgentStepUsageRecorded recorded)
    {
        UnrecordedCost += recorded.Usage.CostUsd;
        if (recorded.Group is not null)
        {
            RecordMember(recorded.Group, recorded.Step, entry => entry with { UnansweredCost = entry.UnansweredCost + recorded.Usage.CostUsd });
        }

        Updated(recorded.Group, recorded.RecordedAt);
    }

    public void Apply(FlowRunResumed resumed)
    {
        Status = FlowRunStatus.Running;
        PauseReason = null;
        Lever = null;
        PauseUsage = null;
        PausePromptHash = null;
        PauseTranscriptHash = null;
        Record(entry => entry with
        {
            ResumedAt = resumed.ResumedAt,
            RespawnedAt = null,
            ResumeAnswer = entry.IsRecorded
                ? entry.ResumeAnswer
                : resumed.Answer,
            ResumedSinceDispatch = entry.DispatchId is not null,
        });

        // A resume at a group performs again, on the same visit, each member that has not answered.
        foreach (FlowRunStepEntry member in OpenMembers.Where(member => !member.IsRecorded))
        {
            RecordMember(member.Group ?? string.Empty, member.Step, entry => entry with
            {
                ResumedAt = resumed.ResumedAt,
                RespawnedAt = null,
                UnansweredAt = null,
            });
        }

        UpdatedAt = resumed.ResumedAt;
    }

    public void Apply(FlowRunEnded ended)
    {
        Status = FlowRunStatus.Ended;
        Outcome = ended.Outcome;
        UpdatedAt = ended.EndedAt;
    }

    public void Apply(FlowRunStopped stopped)
    {
        Status = FlowRunStatus.Stopped;
        StopReason = stopped.Reason;
        UpdatedAt = stopped.StoppedAt;
    }

    /// <summary>One more visit to the step entered, and one more spawn when it is an agent step, as the interpreter counts them.</summary>
    private void Enter(string step, StepKind kind, string performer, DateTimeOffset at)
    {
        CurrentStep = step;
        Visits[step] = Visits.GetValueOrDefault(step) + 1;
        Spawns += kind == StepKind.AgentStep ? 1 : 0;
        Steps.Add(new FlowRunStepEntry { Step = step, Kind = kind, Performer = performer, StartedAt = at });
        UpdatedAt = at;
    }

    /// <summary>When the visit's latest dispatch got its outcome: <paramref name="at"/> when the event names that dispatch, as it was otherwise.</summary>
    private static DateTimeOffset? OutcomeOf(FlowRunStepEntry entry, Guid? dispatchId, DateTimeOffset at) =>
        dispatchId is Guid named && entry.DispatchId == named
            ? at
            : entry.DispatchOutcomeAt;

    /// <summary>Changes the current visit, the latest that is no group's member.</summary>
    private void Record(Func<FlowRunStepEntry, FlowRunStepEntry> change)
    {
        int current = CurrentIndex;
        if (current >= 0)
        {
            Steps[current] = change(Steps[current]);
        }
    }

    /// <summary>Changes the member <paramref name="step"/> of <paramref name="group"/>'s latest visit when a group is named, and the current visit otherwise.</summary>
    private void Record(string? group, string step, Func<FlowRunStepEntry, FlowRunStepEntry> change)
    {
        if (group is null)
        {
            Record(change);
        }
        else
        {
            RecordMember(group, step, change);
        }
    }

    /// <summary>
    /// Changes the latest visit of the member <paramref name="step"/> of <paramref name="group"/>, found by its name,
    /// so members' events fold to the same flow run in whatever order they arrive.
    /// </summary>
    private void RecordMember(string group, string step, Func<FlowRunStepEntry, FlowRunStepEntry> change)
    {
        int member = Steps.FindLastIndex(entry =>
            string.Equals(entry.Group, group, StringComparison.Ordinal) && string.Equals(entry.Step, step, StringComparison.Ordinal));
        if (member >= 0)
        {
            Steps[member] = change(Steps[member]);
        }
    }

    /// <summary>
    /// When the flow run last changed: a member's event moves it only forward, so members' events folded in any
    /// order leave it the same, and any other event sets it, as it always has.
    /// </summary>
    private void Updated(string? group, DateTimeOffset at)
    {
        if (group is null)
        {
            UpdatedAt = at;
        }
        else
        {
            Touch(at);
        }
    }

    private void Touch(DateTimeOffset at) => UpdatedAt = at > UpdatedAt ? at : UpdatedAt;
}
