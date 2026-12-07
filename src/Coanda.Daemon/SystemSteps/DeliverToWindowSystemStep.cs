using System.Text.Json;
using Coanda.Core.Flows;
using Coanda.Core.Registry;
using Coanda.Daemon.Attention;
using Coanda.Daemon.Executors;
using Coanda.Daemon.Windows;

namespace Coanda.Daemon.SystemSteps;

/// <summary>
/// Sends the entries of the project's attention its window has not been sent, in one message, through the
/// executor's send to the window's inbox. It takes no arguments. It reads attention through the attention
/// query (<see cref="AttentionService"/>) narrowed to the dispatch's project, as an Agent-role principal with
/// no session (<see cref="Reader"/>), and an entry is told apart by its flow run and its pause time
/// (<see cref="WindowEntries.KeyOf"/>). Those entries are the paused flow runs alone: a parcel held because a blocker
/// closed without releasing it (<see cref="HeldParcelEntry"/>) and a follow held after a failed start
/// (<see cref="HeldFollow"/>) are listed by the attention query apart from them and are never sent, nor kept among the
/// window's delivered entries. When every undelivered entry makes a message longer than the
/// executor accepts (<see cref="IAgentExecutor.Accepts"/>), the message carries the oldest that fit and the
/// rest wait for the next dispatch.
/// <para>
/// It never pauses its flow run, since a pause would itself be attention to deliver: every outcome is done,
/// with the verdict <c>delivered</c> and the number of <c>entries</c> sent, <c>no-window</c>,
/// <c>nothing-undelivered</c>, or <c>failed</c> with a reason that leaves the inbox's address and token out.
/// A failed send leaves its entries undelivered for the next dispatch; the step neither retries within a
/// dispatch nor waits between dispatches, since a failed send spends nothing.
/// </para>
/// <para>
/// Every dispatch for one project takes the project's turn (<see cref="WindowService.TakeTurnAsync"/>), so
/// two flow runs dispatching it at once send each entry once between them, and keeps its result under its
/// dispatch id, so a dispatch made again under the same id, as after a restart, answers the same and sends
/// nothing.
/// </para>
/// </summary>
public sealed class DeliverToWindowSystemStep(WindowService windows, AttentionService attention, IAgentExecutor executor) : IFlowSystemStep
{
    public const string DeliveredVerdict = "delivered";
    public const string NoWindowVerdict = "no-window";
    public const string NothingUndeliveredVerdict = "nothing-undelivered";

    /// <summary>The result's member counting the entries the message carried.</summary>
    public const string EntriesMember = "entries";

    /// <summary>The name a send-only handle to a window carries where a spawned session's agent name stands.</summary>
    public const string HandleName = "window";

    /// <summary>The principal the step reads a project's attention as: Agent-role, bound to no session.</summary>
    public static readonly Principal Reader = new("deliver-to-window", Role.Agent);

    public string Name => CoreSystemSteps.DeliverToWindow;

    public async ValueTask<SystemStepAnswer> DispatchAsync(SystemStepDispatch request, CancellationToken cancellationToken)
    {
        using WindowService.Turn turn = await windows.TakeTurnAsync(request.Project, cancellationToken);
        if (await windows.AnswerOfAsync(request.DispatchId, cancellationToken) is JsonElement kept)
        {
            return new SystemStepAnswer.Done(kept);
        }

        AttachedWindow? window = await windows.FindAsync(request.Project, cancellationToken);
        if (window is null)
        {
            return await KeepAsync(request, SystemStepAnswer.ResultWith(NoWindowVerdict, Name), null, cancellationToken);
        }

        IReadOnlyList<AttentionEntry> paused = await attention.ListAsync(Reader, request.Project, cancellationToken);
        HashSet<string> delivered = [.. window.Delivered];
        List<AttentionEntry> undelivered = [.. paused.Where(entry => !delivered.Contains(WindowEntries.KeyOf(entry)))];
        if (undelivered.Count == 0)
        {
            return await KeepAsync(request, SystemStepAnswer.ResultWith(NothingUndeliveredVerdict, Name), null, cancellationToken);
        }

        var inbox = new SessionInbox(window.Address, window.Token);
        SessionHandle handle = SessionHandle.ForInbox(HandleName, inbox);
        int fit = Fitting(handle, request.Project, undelivered);
        if (fit == 0)
        {
            return await FailedAsync(
                request,
                window,
                $"The oldest undelivered entry, flow run {undelivered[0].FlowRunId}, makes a message longer than the executor sends to the window, so nothing was sent.",
                cancellationToken);
        }

        List<AttentionEntry> sent = [.. undelivered.Take(fit)];
        try
        {
            await executor.SendAsync(handle, WindowEntries.MessageOf(request.Project, sent), cancellationToken);
        }
        catch (Exception failed) when (failed is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return await FailedAsync(request, window, $"The window's inbox did not take the message: {Withheld(failed.Message, inbox)}", cancellationToken);
        }

        // Only entries the query still answers are kept, so the list holds no flow run that is no longer paused.
        delivered.UnionWith(sent.Select(WindowEntries.KeyOf));
        window.Delivered = [.. paused.Select(WindowEntries.KeyOf).Where(delivered.Contains)];
        window.LastDeliveredAt = windows.Clock.GetUtcNow();
        return await KeepAsync(request, SystemStepAnswer.ResultWith(DeliveredVerdict, Name, (EntriesMember, sent.Count)), window, cancellationToken);
    }

    /// <summary>The result kept for the dispatch, when the step kept one; unknown otherwise, on which the dispatch is made again.</summary>
    public async ValueTask<SystemStepStatus> StatusAsync(Guid dispatchId, CancellationToken cancellationToken) =>
        await windows.AnswerOfAsync(dispatchId, cancellationToken) is JsonElement kept
            ? new SystemStepStatus.Done(kept)
            : new SystemStepStatus.Unknown();

    /// <summary>
    /// <paramref name="message"/> with every occurrence of the inbox's address and token replaced, so a reason a
    /// send failed with can be recorded and shown.
    /// </summary>
    public static string Withheld(string message, SessionInbox inbox) =>
        message
            .Replace(inbox.Token, "(the window's token)", StringComparison.Ordinal)
            .Replace(inbox.Address, "(the window's inbox)", StringComparison.Ordinal);

    /// <summary>How many of <paramref name="undelivered"/>, oldest first, make a message the executor accepts for <paramref name="handle"/>.</summary>
    private int Fitting(SessionHandle handle, string project, IReadOnlyList<AttentionEntry> undelivered)
    {
        // A longer list makes a longer message, so the most that fit is found by halving.
        int low = 0;
        int high = undelivered.Count;
        while (low < high)
        {
            int middle = low + ((high - low + 1) / 2);
            if (executor.Accepts(handle, WindowEntries.MessageOf(project, [.. undelivered.Take(middle)])))
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        return low;
    }

    private async Task<SystemStepAnswer> FailedAsync(SystemStepDispatch request, AttachedWindow window, string reason, CancellationToken cancellationToken)
    {
        window.LastFailedAt = windows.Clock.GetUtcNow();
        window.LastFailure = reason;
        return await KeepAsync(request, SystemStepAnswer.FailedWith(Name, reason), window, cancellationToken);
    }

    private async Task<SystemStepAnswer> KeepAsync(SystemStepDispatch request, SystemStepAnswer.Done answer, AttachedWindow? window, CancellationToken cancellationToken)
    {
        await windows.KeepAsync(request.Project, request.DispatchId, answer.Result, window, cancellationToken);
        return answer;
    }
}
