namespace Coanda.Daemon.Executors;

/// <summary>
/// A hold a test put on one agent's collects in a <see cref="ScriptedExecutor"/> (<see cref="ScriptedExecutor.Hold"/>):
/// each collect of that agent's sessions waits until <see cref="Release"/>, or until its own token is cancelled. It
/// counts the sessions waiting on it, so a test can see several agent steps in progress at the same time before it
/// lets any of them answer.
/// </summary>
public sealed class ScriptedHold
{
    private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock gate = new();
    private readonly HashSet<Guid> waiting = [];
    private readonly List<(int Count, TaskCompletionSource Reached)> watches = [];

    internal ScriptedHold(string agent) => Agent = agent;

    /// <summary>The agent whose collects this hold keeps waiting.</summary>
    public string Agent { get; }

    /// <summary>Whether the hold has been released, after which no collect waits on it.</summary>
    public bool Released => released.Task.IsCompleted;

    /// <summary>The sessions whose collect is waiting on the hold now.</summary>
    public IReadOnlyCollection<Guid> Waiting
    {
        get
        {
            lock (gate)
            {
                return [.. waiting];
            }
        }
    }

    /// <summary>How many waits for a count of waiting collects (<see cref="WaitingAsync"/>) are still set.</summary>
    internal int Watching
    {
        get
        {
            lock (gate)
            {
                return watches.Count;
            }
        }
    }

    /// <summary>Lets every collect waiting on the hold, and every later one of its agent, answer.</summary>
    public void Release() => released.TrySetResult();

    /// <summary>
    /// Completes once at least <paramref name="count"/> collects are waiting on the hold at the same time. Cancelling
    /// <paramref name="cancellationToken"/> first cancels the returned task and drops the watch it set.
    /// </summary>
    public async Task WaitingAsync(int count, CancellationToken cancellationToken)
    {
        TaskCompletionSource reached;
        lock (gate)
        {
            if (waiting.Count >= count)
            {
                return;
            }

            reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            watches.Add((count, reached));
        }

        try
        {
            await reached.Task.WaitAsync(cancellationToken);
        }
        finally
        {
            lock (gate)
            {
                watches.Remove((count, reached));
            }
        }
    }

    internal async Task WaitAsync(Guid session, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            waiting.Add(session);
            (int Count, TaskCompletionSource Reached)[] due = [.. watches.Where(w => waiting.Count >= w.Count)];
            foreach ((int Count, TaskCompletionSource Reached) watch in due)
            {
                watch.Reached.TrySetResult();
                watches.Remove(watch);
            }
        }

        try
        {
            await released.Task.WaitAsync(cancellationToken);
        }
        finally
        {
            lock (gate)
            {
                waiting.Remove(session);
            }
        }
    }
}
