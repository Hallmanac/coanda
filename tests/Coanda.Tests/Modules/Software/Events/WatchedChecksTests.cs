using Coanda.Modules.Software.Events;
using Coanda.Sdk.Contract;

namespace Coanda.Tests.Modules.Software.Events;

/// <summary>
/// Stopping a project's checks while a check is in flight ends quietly even when that check, cut short by
/// the stop, fails with something other than a cancellation, as a read of a daemon that has stopped
/// listening fails with a refused connection. Each check here starts, holds until its token is cancelled,
/// and then throws, so no timing decides whether the stop meets a check in flight.
/// </summary>
public sealed class WatchedChecksTests
{
    private const string Kind = "software/test-kind";
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task Disposing_while_checks_in_flight_fail_after_the_stop_completes_and_stops_every_project()
    {
        var checks = new WatchedChecks(Kind, TimeProvider.System, TimeSpan.Zero);
        var first = new HeldCheck();
        var second = new HeldCheck();
        await checks.WatchAsync(Watching("first"), first.RunAsync, None);
        await checks.WatchAsync(Watching("second"), second.RunAsync, None);
        await first.Started.WaitAsync(TimeSpan.FromSeconds(10), None);
        await second.Started.WaitAsync(TimeSpan.FromSeconds(10), None);

        await checks.DisposeAsync();

        Assert.True(first.Ended.IsCompleted);
        Assert.True(second.Ended.IsCompleted);
    }

    [Fact]
    public async Task A_watch_request_removing_the_last_watch_while_a_check_in_flight_fails_after_the_stop_completes()
    {
        await using var checks = new WatchedChecks(Kind, TimeProvider.System, TimeSpan.Zero);
        var held = new HeldCheck();
        await checks.WatchAsync(Watching("first"), held.RunAsync, None);
        await held.Started.WaitAsync(TimeSpan.FromSeconds(10), None);

        await checks.WatchAsync(new WatchRequest("first", []), held.RunAsync, None);

        Assert.True(held.Ended.IsCompleted);
    }

    private static WatchRequest Watching(string project) => new(project, [new Watch(Kind, [])]);

    /// <summary>A check that signals its start, holds until its token is cancelled, then fails as a refused connection would.</summary>
    private sealed class HeldCheck
    {
        private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started => started.Task;

        public Task Ended => ended.Task;

        public async Task RunAsync(string project, CancellationToken cancellationToken)
        {
            started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                // The stop has cancelled the token; fail the way a cut-short read of a stopped daemon does.
            }

            ended.TrySetResult();
            throw new HttpRequestException($"Connection refused checking {project}.");
        }
    }
}
