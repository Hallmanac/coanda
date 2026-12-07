using Coanda.Core.Agents;
using Coanda.Core.FlowRuns;

namespace Coanda.Daemon.Executors;

/// <summary>
/// Everything one agent step's spawn takes: the agent, the assembled context, the spawn's terms,
/// what the session needs to reach the daemon through <c>coa</c>, and the skills its agent names, as
/// the runner resolved them from the modules switched on for the parcel's project.
/// </summary>
public sealed record AgentStepRequest(
    AgentDefinition Agent,
    string Context,
    string WorkingDirectory,
    SpawnCaps Caps,
    string AnswerSchema,
    CredentialProfile? CredentialProfile = null,
    SessionAccess? Access = null)
{
    /// <summary>The skills the session is given, each once, in the order the agent names them; none when it names none.</summary>
    public IReadOnlyList<SessionSkill> Skills { get; init; } = [];

    /// <summary>
    /// What the launch recorded of each skill in <see cref="Skills"/>, its content hash among it, which
    /// the retry of a missing or invalid answer compares each skill's folder against before resuming
    /// the session; null when the launch recorded none, and nothing is then compared.
    /// </summary>
    public IReadOnlyList<LaunchedSkill>? LaunchedSkills { get; init; }

    /// <summary>
    /// The folder under <see cref="WorkingDirectory"/> the session's own files go into: <see cref="SessionFolder.Root"/>
    /// for an agent step that is no group's member, and a folder of its own for a member of a group visit.
    /// </summary>
    public SessionFolder Folder { get; init; } = SessionFolder.Root;
}
