namespace Coanda.Daemon.FlowRuns;

/// <summary>
/// What the runner is given when the daemon starts: the wall-clock limit on one agent step, its retry included, and
/// how often it advances again the flow runs whose advance failed on this node since its start.
/// </summary>
public sealed record FlowRunAdvancerOptions(TimeSpan AgentStepLimit, TimeSpan CheckInterval)
{
    /// <summary>
    /// What the runner awaits at the start of each pass over a flow run, given its id, before it reads the flow run;
    /// null awaits nothing. Only a test supplies it, to fail or hold open an advance.
    /// </summary>
    internal Func<Guid, CancellationToken, Task>? Advancing { get; init; }

    /// <summary>
    /// What the runner awaits just before each read of a flow run in a pass over it, given its id; null awaits nothing.
    /// Only a test supplies it, to fail a read as the store failing it would.
    /// </summary>
    internal Func<Guid, CancellationToken, Task>? Reading { get; init; }

    /// <summary>
    /// What the runner awaits just before it records a pause of a flow run that carries no agent step's usage, given its
    /// id; null awaits nothing. Only a test supplies it, to fail or refuse that pause.
    /// </summary>
    internal Func<Guid, CancellationToken, Task>? Pausing { get; init; }

    /// <summary>
    /// What the runner awaits at the start of readying a group visit's member launches, given the flow run's id; null
    /// awaits nothing. Only a test supplies it, to fail that readying as a store failure would.
    /// </summary>
    internal Func<Guid, CancellationToken, Task>? PreparingLaunches { get; init; }

    /// <summary>
    /// What the runner awaits just before it reads the flow run's status after one member of a group visit ends while
    /// others still run, given the flow run's id; null awaits nothing. Only a test supplies it, to fail that read as a
    /// store failure would.
    /// </summary>
    internal Func<Guid, CancellationToken, Task>? ReadingMembers { get; init; }

    /// <summary>
    /// What the runner awaits just before it records an agent step's answer, given the flow run's id and the step's
    /// name; null awaits nothing. Only a test supplies it, to fail that recording as a store failure would.
    /// </summary>
    internal Func<Guid, string, CancellationToken, Task>? RecordingAnswer { get; init; }

    /// <summary>
    /// What the runner awaits just before it records a group visit's joined result, given the flow run's id; null
    /// awaits nothing. Only a test supplies it, to fail that recording or to pause the flow run before it.
    /// </summary>
    internal Func<Guid, CancellationToken, Task>? Joining { get; init; }
}
