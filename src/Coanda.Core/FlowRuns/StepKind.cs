namespace Coanda.Core.FlowRuns;

/// <summary>
/// What a flow step is: an agent step an agent answers, a system step only the daemon does, or a group step whose
/// member agent steps run on one visit and whose joined result it records.
/// </summary>
public enum StepKind
{
    AgentStep,
    SystemStep,
    GroupStep,
}
