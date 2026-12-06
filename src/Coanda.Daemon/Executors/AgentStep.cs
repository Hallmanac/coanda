using Coanda.Core;
using Coanda.Core.Agents;
using Coanda.Core.FlowRuns;

namespace Coanda.Daemon.Executors;

/// <summary>
/// Runs one agent step through an executor: spawn once, collect, and validate the answer against the
/// answer schema of the agent it spawns (<see cref="AgentDefinition.ResolveAnswerSchema"/>). A missing
/// or invalid answer is retried once by resuming the same session, never by a second spawn; a second failure pauses with the transcript as the lever. It
/// records nothing and leaves the session open on either outcome, returning its handle: the runner
/// records the flow run's events and decides when a session ends. If the agent step fails after the
/// spawn, it stops the session rather than leave one nobody holds, except when the caller already
/// took the handle and its stopping token (the daemon's own) is cancelled, which leaves the session
/// for a reattach. Whether a failure is a daemon stop is decided by that token alone, never by the
/// failure's type: an executor that throws a cancellation of its own accord has its session stopped.
/// <see cref="ReattachAsync"/> runs the same collect, validation, and retry on a session a daemon
/// restart found still held, starting from where that session stands instead of a spawn.
/// </summary>
public static class AgentStep
{
    public const string NoAnswerFound = "no answer document was found";

    /// <summary>How long stopping a session after a failure may take before it is given up.</summary>
    public static readonly TimeSpan StopGrace = TimeSpan.FromSeconds(30);

    public static Task<AgentStepOutcome> RunAsync(
        IAgentExecutor executor,
        AgentStepRequest request,
        CancellationToken cancellationToken) =>
        RunAsync(executor, request, onSpawned: null, spend: null, stopping: CancellationToken.None, cancellationToken);

    public static Task<AgentStepOutcome> RunAsync(
        IAgentExecutor executor,
        AgentStepRequest request,
        Func<SessionHandle, CancellationToken, ValueTask>? onSpawned,
        CancellationToken stopping,
        CancellationToken cancellationToken) =>
        RunAsync(executor, request, onSpawned, spend: null, stopping, cancellationToken);

    /// <summary>
    /// Runs the agent step, handing the session's handle to <paramref name="onSpawned"/> as soon as the
    /// spawn returns, so the runner can record it before the first collect. Once the handle is
    /// handed over, a failure while <paramref name="stopping"/> is cancelled (the daemon stopping)
    /// leaves the session alive for a reattach; any other failure, a cancellation of
    /// <paramref name="cancellationToken"/> alone (a wall-clock limit, a person's pause or stop) or
    /// one the executor throws of its own accord among them, stops it. <paramref name="spend"/> is told every attempt's usage as it is
    /// collected and what that stop reports for the attempt in progress, so an agent step that ends
    /// without an outcome still says what it spent.
    /// </summary>
    public static async Task<AgentStepOutcome> RunAsync(
        IAgentExecutor executor,
        AgentStepRequest request,
        Func<SessionHandle, CancellationToken, ValueTask>? onSpawned,
        AgentStepSpend? spend,
        CancellationToken stopping,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(executor);
        ArgumentNullException.ThrowIfNull(request);
        AnswerSchema schema = RequireSchema(request);

        SessionHandle handle = await executor.SpawnAsync(
            request.Agent,
            request.Context,
            request.WorkingDirectory,
            request.Caps,
            schema,
            request.CredentialProfile,
            request.Access,
            request.Skills,
            cancellationToken);

        bool handedOver = false;
        try
        {
            if (onSpawned is not null)
            {
                await onSpawned(handle, cancellationToken);
                handedOver = true;
            }

            return await AnswerAsync(executor, handle, schema, spend, cancellationToken, cancellationToken);
        }
        catch (Exception failure) when (!(handedOver && stopping.IsCancellationRequested))
        {
            await StopAfterFailureAsync(executor, handle, failure, spend);
            throw;
        }
    }

    /// <summary>
    /// Runs the agent step on a session launched before a daemon restart that the executor still
    /// holds: collects it, validates its answer against the answer schema of <paramref name="agent"/>,
    /// the agent whose content hash the launch recorded, and retries
    /// once on the same session after a missing or invalid answer, exactly as for a fresh spawn.
    /// Nothing is spawned. A session already on a later attempt than its spawn's was resumed for the
    /// retry before the restart, so its answer is the retry's: it is not retried again, and the
    /// usage its earlier attempts' collects returned, which nothing recorded at the daemon stop, is
    /// counted with its own. A failure while <paramref name="stopping"/> is cancelled leaves the
    /// session held for the next start to reattach again; any other failure stops it, and a token
    /// cancelled before the first collect (a wall-clock limit already past) is such a failure for a
    /// session still running. A session that had already <see cref="ReattachedSession.Finished"/>
    /// ran no longer than it did, so its collect, which returns at once, is bounded by
    /// <paramref name="finishedCollect"/> (the daemon stop and a person's pause or stop, not the
    /// wall-clock limit): its answer is recorded however late the restart came, and only a retry it
    /// needs is refused once the limit is past.
    /// </summary>
    public static async Task<AgentStepOutcome> ReattachAsync(
        IAgentExecutor executor,
        ReattachedSession session,
        AgentDefinition agent,
        AgentStepSpend? spend,
        CancellationToken stopping,
        CancellationToken finishedCollect,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(executor);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(agent);
        bool retrying = session.Attempt > 1;
        if (retrying)
        {
            spend?.Add(session.Earlier);
        }

        try
        {
            AnswerSchema answerSchema = agent.ResolveAnswerSchema();
            CancellationToken collecting = session.Finished ? finishedCollect : cancellationToken;
            collecting.ThrowIfCancellationRequested();
            return retrying
                ? await RetriedAsync(executor, session.Handle, answerSchema, session.Earlier, spend, collecting)
                : await AnswerAsync(executor, session.Handle, answerSchema, spend, collecting, cancellationToken);
        }
        catch (Exception failure) when (!stopping.IsCancellationRequested)
        {
            await StopAfterFailureAsync(executor, session.Handle, failure, spend);
            throw;
        }
    }

    /// <summary>
    /// Collects the session's first attempt under <paramref name="firstCollect"/>, and answers with
    /// it or resumes the session for its one retry under <paramref name="cancellationToken"/>.
    /// </summary>
    private static async Task<AgentStepOutcome> AnswerAsync(
        IAgentExecutor executor,
        SessionHandle handle,
        AnswerSchema answerSchema,
        AgentStepSpend? spend,
        CancellationToken firstCollect,
        CancellationToken cancellationToken)
    {
        CollectedAnswer first = await executor.CollectAsync(handle, firstCollect);
        spend?.Add(first.Usage);
        IReadOnlyList<string> firstFailures = Check(answerSchema, first.Answer);
        if (first.Answer is { } firstAnswer && firstFailures.Count == 0)
        {
            return new AgentStepOutcome.Answered(handle, firstAnswer, first.TranscriptPath, first.Usage, first.Hashes);
        }

        await executor.ResumeAsync(handle, RetryMessage(answerSchema, first.Answer, firstFailures), cancellationToken);
        return await RetriedAsync(executor, handle, answerSchema, first.Usage, spend, cancellationToken);
    }

    /// <summary>
    /// Collects the session's one retry, whose earlier attempts' collects returned
    /// <paramref name="earlier"/>, and answers with it or pauses: there is no retry after it.
    /// </summary>
    private static async Task<AgentStepOutcome> RetriedAsync(
        IAgentExecutor executor,
        SessionHandle handle,
        AnswerSchema answerSchema,
        Measurement earlier,
        AgentStepSpend? spend,
        CancellationToken cancellationToken)
    {
        CollectedAnswer second = await executor.CollectAsync(handle, cancellationToken);
        spend?.Add(second.Usage);
        Measurement usage = Sum(earlier, second.Usage);
        IReadOnlyList<string> secondFailures = Check(answerSchema, second.Answer);
        return second.Answer is { } secondAnswer && secondFailures.Count == 0
            ? new AgentStepOutcome.Answered(handle, secondAnswer, second.TranscriptPath, usage, second.Hashes)
            : new AgentStepOutcome.Paused(
                handle,
                $"Agent '{handle.Agent}' gave no valid '{answerSchema.Name}' answer after one retry: {string.Join("; ", secondFailures)}.",
                second.TranscriptPath,
                usage,
                second.Hashes);
    }

    /// <summary>
    /// The agent's own answer schema, refusing before anything is spawned a step whose schema name
    /// differs from the agent's, since the agent is told to answer in its own schema.
    /// </summary>
    private static AnswerSchema RequireSchema(AgentStepRequest request)
    {
        if (!string.Equals(request.AnswerSchema, request.Agent.AnswerSchema, StringComparison.Ordinal))
        {
            throw new DomainException(
                $"The agent step names the answer schema '{request.AnswerSchema}', but agent '{request.Agent.Name}' answers in '{request.Agent.AnswerSchema}'.");
        }

        return request.Agent.ResolveAnswerSchema();
    }

    /// <summary>
    /// Stops a session the agent step can no longer hand back. The failure may itself be the
    /// cancellation of the caller's token, so the stop takes a short, bounded token of its own
    /// rather than that one: an executor that honours its token still stops the session, and a
    /// stop that hangs gives up after <see cref="StopGrace"/>. This is the one place the agent step
    /// does not pass the caller's token on. What the stop reports for the attempt in progress is
    /// added to <paramref name="spend"/>. A stop that also fails is reported alongside the failure.
    /// </summary>
    private static async Task StopAfterFailureAsync(IAgentExecutor executor, SessionHandle handle, Exception failure, AgentStepSpend? spend)
    {
        try
        {
            using var bounded = new CancellationTokenSource(StopGrace);
            StopReport? inProgress = await executor.StopAsync(handle, bounded.Token);
            spend?.Add(inProgress);
        }
        catch (Exception stopFailure)
        {
            throw new AggregateException(
                $"The agent step failed and stopping session {handle.Id} for agent '{handle.Agent}' failed too.",
                failure,
                stopFailure);
        }
    }

    /// <summary>The validator's failures for the answer, or the one failure of there being no answer.</summary>
    private static IReadOnlyList<string> Check(AnswerSchema schema, string? answer) => answer is null
        ? [NoAnswerFound]
        : AnswerValidator.Validate(schema, answer).Failures;

    private static string RetryMessage(AnswerSchema schema, string? answer, IReadOnlyList<string> failures) => answer is null
        ? $"No answer document was found in your reply. End your reply with exactly one JSON document that matches the '{schema.Name}' answer schema."
        : $"Your answer did not match the '{schema.Name}' answer schema. The validator reported: {string.Join("; ", failures)}. "
            + $"End your reply with exactly one JSON document that matches the '{schema.Name}' answer schema.";

    /// <summary>
    /// The two measurements added together, each token count included when both carry the four
    /// counts; when either does not, the sum carries the total alone.
    /// </summary>
    internal static Measurement Sum(Measurement first, Measurement second)
    {
        var total = new Measurement(
            first.Tokens + second.Tokens,
            first.CostUsd + second.CostUsd,
            first.Turns + second.Turns,
            first.Duration + second.Duration);
        return (first, second) switch
        {
            ({ InputTokens: { } input1, OutputTokens: { } output1, CacheReadTokens: { } read1, CacheWriteTokens: { } write1 },
             { InputTokens: { } input2, OutputTokens: { } output2, CacheReadTokens: { } read2, CacheWriteTokens: { } write2 }) => total with
            {
                InputTokens = input1 + input2,
                OutputTokens = output1 + output2,
                CacheReadTokens = read1 + read2,
                CacheWriteTokens = write1 + write2,
            },
            _ => total,
        };
    }
}
