using Coanda.Core.Agents;

namespace Coanda.Core.FlowRuns.Events;

/// <summary>
/// The flow run's current agent step launched <paramref name="Agent"/>, using the spawn the visit
/// last counted, on the agent definition whose content hash is <paramref name="AgentHash"/> and the
/// model spec <paramref name="Model"/>. It counts nothing itself: a visit's spawn is counted when
/// the step is entered, and a resume's when <see cref="AgentStepRespawned"/> is recorded. The launch
/// performs the resume the visit held, if any. <paramref name="LaunchId"/> is the value the daemon
/// assigned this launch, which tells it apart from every other launch of the visit. A launch
/// recorded before the hash and the model spec were carried replays with both null, and one
/// recorded before launches carried an id replays with none. <paramref name="Skills"/> lists every
/// skill the launch gave its session, in the order the agent names them, and is empty when the agent
/// names none; a launch recorded before launches carried skills replays with no list at all, so
/// "given no skills" and "not recorded" read apart.
/// <paramref name="Group"/> names the group step whose visit the step is a member of, or is null, and then left out of the stored event, for a step that is no member; a build without groups refuses a member's event rather than fold it onto the wrong visit.
/// </summary>
public sealed record AgentStepSpawned(
    Guid FlowRunId,
    string Step,
    string Agent,
    string? AgentHash,
    ModelSpec? Model,
    DateTimeOffset SpawnedAt,
    Guid? LaunchId = null,
    IReadOnlyList<LaunchedSkill>? Skills = null,
    string? Group = null);
