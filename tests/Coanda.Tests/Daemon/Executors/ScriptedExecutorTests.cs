using Coanda.Core;
using Coanda.Core.Agents;
using Coanda.Core.FlowRuns;
using Coanda.Daemon.Executors;

namespace Coanda.Tests.Daemon.Executors;

public sealed class ScriptedExecutorTests
{
    private static readonly SpawnCaps Caps = new(2.50m, TimeSpan.FromMinutes(20));
    private static readonly ScriptEntry First = new("""{"verdict":"done"}""", "/transcripts/build-1.jsonl", new Measurement(1200, 0.10m, 3, TimeSpan.FromSeconds(40)));
    private static readonly ScriptEntry Second = new("""{"verdict":"blocked"}""", "/transcripts/build-2.jsonl", new Measurement(900, 0.07m, 2, TimeSpan.FromSeconds(25)));

    private static readonly CredentialProfile Work = new("claude-code", "work-profile", "/home/me/.claude-work", null);

    private static ScriptedExecutor Executor() => new(new Dictionary<string, IReadOnlyList<ScriptEntry>>
    {
        [SoftwareAgents.Build.Name] = [First, Second],
    });

    private static ValueTask<SessionHandle> Spawn(ScriptedExecutor executor, string context = "Step: build", CredentialProfile? profile = null) =>
        executor.SpawnAsync(SoftwareAgents.Build, context, "/work/tree", Caps, SoftwareAgents.Build.ResolveAnswerSchema(), profile, null, CancellationToken.None);

    [Fact]
    public async Task Two_spawns_of_one_agent_receive_its_first_and_second_entries()
    {
        CancellationToken token = CancellationToken.None;
        ScriptedExecutor executor = Executor();

        SessionHandle one = await Spawn(executor, "first context", Work);
        SessionHandle two = await Spawn(executor, "second context");

        CollectedAnswer firstAnswer = await executor.CollectAsync(one, token);
        CollectedAnswer secondAnswer = await executor.CollectAsync(two, token);

        Assert.Equal(new CollectedAnswer(First.Answer, First.TranscriptPath, First.Usage), firstAnswer);
        Assert.Equal(new CollectedAnswer(Second.Answer, Second.TranscriptPath, Second.Usage), secondAnswer);
        Assert.Equal(
            [
                new ScriptedSpawn(one, "build", "first context", "/work/tree", Caps, "build", Work) { Model = SoftwareAgents.Build.Model },
                new ScriptedSpawn(two, "build", "second context", "/work/tree", Caps, "build", null) { Model = SoftwareAgents.Build.Model },
            ],
            executor.Spawns);
    }

    [Fact]
    public async Task Collecting_again_before_a_resume_returns_the_same_answer_and_a_resume_advances()
    {
        CancellationToken token = CancellationToken.None;
        ScriptedExecutor executor = Executor();
        SessionHandle handle = await Spawn(executor);

        Assert.Equal(First.Answer, (await executor.CollectAsync(handle, token)).Answer);
        Assert.Equal(First.Answer, (await executor.CollectAsync(handle, token)).Answer);

        await executor.ResumeAsync(handle, "Try again.", token);

        Assert.Equal(Second.Answer, (await executor.CollectAsync(handle, token)).Answer);
        Assert.Equal([new ScriptedMessage(handle, "Try again.")], executor.Resumes);
    }

    [Fact]
    public async Task Collecting_past_the_end_of_an_agents_script_names_the_agent_and_the_ordinal()
    {
        CancellationToken token = CancellationToken.None;
        ScriptedExecutor executor = Executor();
        await executor.CollectAsync(await Spawn(executor), token);
        await executor.CollectAsync(await Spawn(executor), token);
        SessionHandle third = await Spawn(executor);

        Func<Task> collect = async () => await executor.CollectAsync(third, token);

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(collect);
        Assert.Contains("'build'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("entry 3", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_agent_with_no_script_fails_at_its_first_ordinal()
    {
        CancellationToken token = CancellationToken.None;
        ScriptedExecutor executor = Executor();
        SessionHandle handle = await executor.SpawnAsync(
            SoftwareAgents.ReviewerAdversarial, "context", "/work/tree", Caps, SoftwareAgents.ReviewerAdversarial.ResolveAnswerSchema(), null, null, token);

        Func<Task> collect = async () => await executor.CollectAsync(handle, token);

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(collect);
        Assert.Contains("'reviewer-adversarial'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("entry 1", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_send_and_a_stop_are_read_back_from_the_records()
    {
        CancellationToken token = CancellationToken.None;
        ScriptedExecutor executor = Executor();
        SessionHandle handle = await Spawn(executor);

        await executor.SendAsync(handle, "The base branch moved.", token);
        await executor.StopAsync(handle, token);

        Assert.Equal([new ScriptedMessage(handle, "The base branch moved.")], executor.Sends);
        Assert.Equal([handle], executor.Stops);
        Assert.Empty(executor.Resumes);
    }

    [Fact]
    public async Task A_spawned_session_appears_in_list_until_it_is_stopped()
    {
        CancellationToken token = CancellationToken.None;
        ScriptedExecutor executor = Executor();
        SessionHandle one = await Spawn(executor);
        SessionHandle two = await Spawn(executor);

        Assert.Equivalent(new[] { one, two }, await executor.ListAsync(token), strict: true);

        await executor.StopAsync(one, token);

        Assert.Equal([two], await executor.ListAsync(token));
    }

    [Fact]
    public async Task Reattach_returns_an_issued_handle_and_reports_an_unknown_or_stopped_one_as_gone()
    {
        CancellationToken token = CancellationToken.None;
        ScriptedExecutor executor = Executor();
        SessionHandle issued = await Spawn(executor);
        SessionHandle stopped = await Spawn(executor);
        await executor.StopAsync(stopped, token);

        Assert.Equal(ReattachedSession.OnSpawn(issued), await executor.ReattachAsync(issued with { }, access: null, token));
        Assert.Null(await executor.ReattachAsync(new SessionHandle(Ids.New(), "build"), access: null, token));
        Assert.Null(await executor.ReattachAsync(stopped, access: null, token));
    }

    [Fact]
    public async Task A_session_answers_from_the_agent_it_was_spawned_for_whatever_name_the_handle_carries()
    {
        CancellationToken token = CancellationToken.None;
        ScriptedExecutor executor = Executor();
        SessionHandle handle = await Spawn(executor);

        CollectedAnswer answer = await executor.CollectAsync(handle with { Agent = "someone-else" }, token);

        Assert.Equal(First.Answer, answer.Answer);
    }

    [Fact]
    public async Task A_wait_for_waiting_collects_completes_once_that_many_wait_and_its_cancellation_drops_its_watch()
    {
        ScriptedHold hold = Executor().Hold(SoftwareAgents.Build.Name);
        using var patience = new CancellationTokenSource(TestPatience.Bound);
        using var cancelled = new CancellationTokenSource();

        Task two = hold.WaitingAsync(2, patience.Token);
        Task dropped = hold.WaitingAsync(2, cancelled.Token);
        Assert.Equal(2, hold.Watching);

        // a cancelled wait fails as cancelled and leaves no watch behind it
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => dropped);
        Assert.True(dropped.IsCanceled);
        Assert.Equal(1, hold.Watching);

        // the other wait completes once two collects wait at the same time
        Task first = hold.WaitAsync(Ids.New(), patience.Token);
        Assert.False(two.IsCompleted);
        Task second = hold.WaitAsync(Ids.New(), patience.Token);
        await two;
        Assert.Equal(0, hold.Watching);

        // a wait already met completes at once and sets no watch
        await hold.WaitingAsync(1, patience.Token);
        Assert.Equal(0, hold.Watching);

        hold.Release();
        await Task.WhenAll(first, second);
    }
}
