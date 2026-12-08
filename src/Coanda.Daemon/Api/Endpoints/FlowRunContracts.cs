using System.Text.Json;
using Coanda.Core.Agents;
using Coanda.Core.FlowRuns;
using Coanda.Daemon.FlowRuns;
using Coanda.Sdk.Contract;

namespace Coanda.Daemon.Api.Endpoints;

public sealed record FlowRunStartRequest(string Project, Guid ParcelId, string Flow);

public sealed record FlowRunPauseRequest(string Project, string Reason);

public sealed record FlowRunStopRequest(string Project, string Reason);

/// <summary>
/// The outcome of the dispatch <see cref="DispatchId"/> of a flow run's current system step, which its
/// step answered running at dispatch: a done result or a pause, in the form a dispatch answer takes.
/// Running is no outcome, and a request with none records nothing.
/// </summary>
public sealed record FlowRunOutcomeRequest(string Project, Guid DispatchId, DispatchAnswer? Outcome);

/// <summary>A resume of a paused flow run, with an optional note for its record and an optional answer for the step it lands on.</summary>
public sealed record FlowRunResumeRequest(string Project, string? Note, string? Answer = null);

/// <summary>
/// A flow run as the loopback API carries it. <see cref="Status"/> is running, paused, ended, or
/// stopped; a running or paused flow run is the live one its parcel names. A flow run a follow started
/// carries its <see cref="ParentFlowRunId"/>, and every flow run its <see cref="RootFlowRunId"/> and
/// <see cref="Depth"/>, zero for a root. <see cref="Working"/> is true while a worker of the daemon
/// advances the flow run or a person's stop of it is being saved, so an ended or stopped flow run that is
/// not working has nothing of the core's still running in its work path. <see cref="WorkPath"/> is the
/// flow run's work path (<see cref="NodeHome.FlowRunWorkPath"/>), which every dispatch of it also carries,
/// so a module that tidies a flow run's workspace outside a dispatch reads it here; it is null for a
/// project whose name is not a plain directory name, which gives its flow runs none.
/// </summary>
public sealed record FlowRunView(
    Guid Id,
    string Project,
    Guid ParcelId,
    string FlowName,
    int FlowVersion,
    string FlowHash,
    string Status,
    string CurrentStep,
    int Spawns,
    string StartedBy,
    DateTimeOffset StartedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<FlowRunStepView> Steps,
    string? PauseReason,
    string? Lever,
    string? Outcome,
    string? StopReason,
    Guid? ParentFlowRunId,
    Guid RootFlowRunId,
    int Depth,
    decimal Cost,
    Measurement? PauseUsage,
    bool Working,
    string? WorkPath)
{
    public static FlowRunView From(string project, FlowRun flowRun, FlowRunWorkers workers, NodeHome home) => new(
        flowRun.Id, project, flowRun.ParcelId, flowRun.FlowName, flowRun.FlowVersion, flowRun.FlowHash,
        StatusName(flowRun.Status), flowRun.CurrentStep, flowRun.Spawns, flowRun.StartedBy, flowRun.StartedAt, flowRun.UpdatedAt,
        [.. flowRun.Steps.Select(FlowRunStepView.From)], flowRun.PauseReason, flowRun.Lever, flowRun.Outcome, flowRun.StopReason,
        flowRun.ParentFlowRunId, flowRun.RootFlowRunId, flowRun.Depth, flowRun.Cost, flowRun.PauseUsage,
        workers.IsWorking(flowRun.Id), home.WorkPathOf(project, flowRun.Id));

    public static string StatusName(FlowRunStatus status) => status switch
    {
        FlowRunStatus.Running => "running",
        FlowRunStatus.Paused => "paused",
        FlowRunStatus.Ended => "ended",
        FlowRunStatus.Stopped => "stopped",
        _ => status.ToString().ToLowerInvariant(),
    };
}

/// <summary>
/// One step a flow run entered, with its answer and measurement (an agent step) or its result (a system
/// step) once recorded, and the answer a person gave on a resume that landed on it (<see cref="ResumeAnswer"/>).
/// <see cref="PromptHash"/> and <see cref="TranscriptHash"/> are the <see cref="FileHash"/> values of the
/// prompt and transcript the session that answered the visit kept, as its answer recorded them, and null
/// for a system step, an agent step that has not answered, and an answer recorded without them. A group step's
/// visit (kind <c>group-step</c>) carries its joined result once recorded, and is followed by its members' visits,
/// each an agent step naming the group in <see cref="Group"/>, with the <see cref="Cost"/> that member spent and,
/// when its launch ended without an answer, why (<see cref="Unanswered"/>). A visit that is no member carries
/// neither a group nor a cost. An agent step launch's <see cref="Model"/> is the model spec it ran with, which a node-local
/// overlay may have made differ from its agent's published one; the show of one flow run, and no list, carries in
/// <see cref="Published"/> the model spec of the agent definition <see cref="AgentHash"/> resolves to on this node.
/// </summary>
public sealed record FlowRunStepView(
    string Step,
    string Kind,
    string Performer,
    DateTimeOffset StartedAt,
    string? AgentHash,
    ModelSpec? Model,
    JsonElement? Answer,
    Measurement? Measurement,
    JsonElement? Result,
    DateTimeOffset? RecordedAt,
    string? ResumeAnswer,
    string? PromptHash,
    string? TranscriptHash,
    string? Group = null,
    decimal? Cost = null,
    string? Unanswered = null,
    PublishedModelView? Published = null)
{
    public static FlowRunStepView From(FlowRunStepEntry entry) => new(
        entry.Step,
        entry.Kind switch
        {
            StepKind.AgentStep => "agent-step",
            StepKind.GroupStep => "group-step",
            _ => "system-step",
        },
        entry.Performer, entry.StartedAt, entry.AgentHash, entry.Model, entry.Answer, entry.Measurement, entry.Result, entry.RecordedAt,
        entry.ResumeAnswer, entry.PromptHash, entry.TranscriptHash,
        entry.Group,
        entry.Group is null ? null : entry.Cost,
        entry.UnansweredAt is null ? null : entry.UnansweredReason);
}

/// <summary>
/// The model spec of the agent definition a launch's recorded hash resolves to on this node, or a null
/// <see cref="Model"/> when this node holds no definition with that hash, as for an owner-scope agent another node launched.
/// </summary>
public sealed record PublishedModelView(ModelSpec? Model);
