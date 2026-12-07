using Coanda.Core.Agents;
using Coanda.Daemon.Executors;

namespace Coanda.Tests.Daemon.Windows;

/// <summary>
/// The scripted executor with a send a test can steer: it can hold the next send open until the test lets
/// it go, fail every send while <see cref="Failure"/> is set, and refuse a message longer than
/// <see cref="LongestMessage"/>. A send that neither fails nor is refused is recorded by the scripted
/// executor (<see cref="Sends"/>); every other call is the scripted executor's own.
/// </summary>
internal sealed class WindowExecutor(ScriptedExecutor scripted) : IAgentExecutor
{
    private readonly Lock gate = new();
    private Hold? held;
    private TaskCompletionSource? accepting;
    private int attempts;

    public WindowExecutor()
        : this(new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>()))
    {
    }

    /// <summary>The sends that reached the scripted executor.</summary>
    public IReadOnlyList<ScriptedMessage> Sends => scripted.Sends;

    /// <summary>How many sends were attempted, the failed ones included.</summary>
    public int Attempts => Volatile.Read(ref attempts);

    /// <summary>The exception every send throws while it is set.</summary>
    public Exception? Failure { get; set; }

    /// <summary>The longest message a send accepts, or null for no bound.</summary>
    public int? LongestMessage { get; set; }

    /// <summary>Holds the next send open: it is entered, and waits until the hold is released.</summary>
    public Hold HoldNextSend()
    {
        var hold = new Hold();
        lock (gate)
        {
            held = hold;
        }

        return hold;
    }

    /// <summary>A task that completes the next time a message's length is asked about.</summary>
    public Task NextAccepts()
    {
        var next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            accepting = next;
        }

        return next.Task;
    }

    public bool Accepts(SessionHandle handle, string message)
    {
        TaskCompletionSource? asked;
        lock (gate)
        {
            asked = accepting;
            accepting = null;
        }

        asked?.TrySetResult();
        return LongestMessage is not { } longest || message.Length <= longest;
    }

    public async ValueTask SendAsync(SessionHandle handle, string message, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref attempts);
        Hold? hold;
        lock (gate)
        {
            hold = held;
            held = null;
        }

        if (hold is not null)
        {
            hold.Entered.TrySetResult();
            await hold.Released.Task.WaitAsync(cancellationToken);
        }

        if (Failure is { } failure)
        {
            throw failure;
        }

        if (!Accepts(handle, message))
        {
            throw new InvalidOperationException($"The message is {message.Length} characters long, more than the {LongestMessage} this executor sends.");
        }

        await scripted.SendAsync(handle, message, cancellationToken);
    }

    public ValueTask<SessionHandle> SpawnAsync(
        AgentDefinition agent,
        string context,
        string workingDirectory,
        SpawnCaps caps,
        AnswerSchema answerSchema,
        CredentialProfile? credentialProfile,
        SessionAccess? access,
        IReadOnlyList<SessionSkill> skills,
        SessionFolder folder,
        CancellationToken cancellationToken) =>
        scripted.SpawnAsync(agent, context, workingDirectory, caps, answerSchema, credentialProfile, access, skills, folder, cancellationToken);

    public ValueTask<CollectedAnswer> CollectAsync(SessionHandle handle, CancellationToken cancellationToken) =>
        scripted.CollectAsync(handle, cancellationToken);

    public ValueTask ResumeAsync(SessionHandle handle, string message, CancellationToken cancellationToken) =>
        scripted.ResumeAsync(handle, message, cancellationToken);

    public ValueTask<StopReport?> StopAsync(SessionHandle handle, CancellationToken cancellationToken) =>
        scripted.StopAsync(handle, cancellationToken);

    public ValueTask<IReadOnlyList<SessionHandle>> ListAsync(CancellationToken cancellationToken) =>
        scripted.ListAsync(cancellationToken);

    public ValueTask<Reattachment?> ReattachAsync(SessionHandle handle, SessionAccess? access, CancellationToken cancellationToken) =>
        scripted.ReattachAsync(handle, access, cancellationToken);

    /// <summary>A send held open: <see cref="Entered"/> completes when the send begins, and it goes on once <see cref="Released"/> completes.</summary>
    internal sealed class Hold
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
