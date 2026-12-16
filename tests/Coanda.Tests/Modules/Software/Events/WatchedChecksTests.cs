using Coanda.Modules.Software.Events;
using Coanda.Sdk.Contract;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Coanda.Tests.Modules.Software.Events;

/// <summary>
/// Stopping a project's checks while a check is in flight ends quietly even when that check, cut short by
/// the stop, fails with something other than a cancellation, as a read of a daemon that has stopped
/// listening fails with a refused connection. A check that fails before any stop is logged and the project is
/// checked again; a loop that ends because logging that failure failed is started again by a later watch request
/// still holding a watch, and a stop of it throws the failure it ended on. Every held check here starts, holds
/// until its token is cancelled, and then throws, so no timing decides whether the stop meets a check in flight;
/// the failing checks throw on their first call only and hold on every later one.
/// </summary>
public sealed class WatchedChecksTests
{
    private const string Kind = "software/test-kind";
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task Disposing_while_checks_in_flight_fail_after_the_stop_completes_and_stops_every_project()
    {
        var checks = new WatchedChecks(Kind, TimeProvider.System, TimeSpan.Zero, NullLogger.Instance);
        var first = new HeldCheck();
        var second = new HeldCheck();
        await checks.WatchAsync(Watching("first"), first.RunAsync, None);
        await checks.WatchAsync(Watching("second"), second.RunAsync, None);
        await first.Started.WaitAsync(TestPatience.Bound, None);
        await second.Started.WaitAsync(TestPatience.Bound, None);

        await checks.DisposeAsync();

        Assert.True(first.Ended.IsCompleted);
        Assert.True(second.Ended.IsCompleted);
    }

    [Fact]
    public async Task A_watch_request_removing_the_last_watch_while_a_check_in_flight_fails_after_the_stop_completes()
    {
        await using var checks = new WatchedChecks(Kind, TimeProvider.System, TimeSpan.Zero, NullLogger.Instance);
        var held = new HeldCheck();
        await checks.WatchAsync(Watching("first"), held.RunAsync, None);
        await held.Started.WaitAsync(TestPatience.Bound, None);

        await checks.WatchAsync(new WatchRequest("first", []), held.RunAsync, None);

        Assert.True(held.Ended.IsCompleted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_check_failing_before_any_stop_is_logged_and_the_project_is_checked_again(bool cancelledElsewhere)
    {
        var logger = new FaultingLogger(0);
        await using var checks = new WatchedChecks(Kind, TimeProvider.System, TimeSpan.Zero, logger);
        var failing = new FailingCheck(cancelledElsewhere
            ? new OperationCanceledException(new CancellationToken(true))
            : new InvalidOperationException("The check failed."));
        var stopped = new List<string>();

        await checks.WatchAsync(Watching("first"), failing.RunAsync, stopped.Add, None);
        await failing.Again.WaitAsync(TestPatience.Bound, None);

        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Error && entry.Message.Contains("first", StringComparison.Ordinal));
        Exception? thrown = await Record.ExceptionAsync(() => checks.WatchAsync(new WatchRequest("first", []), failing.RunAsync, stopped.Add, None));
        Assert.Null(thrown);
        Assert.Equal(["first"], stopped);
    }

    [Fact]
    public async Task A_watch_request_still_holding_the_watch_starts_checks_that_ended_when_logging_a_failure_threw_once()
    {
        var logger = new FaultingLogger(1);
        await using var checks = new WatchedChecks(Kind, TimeProvider.System, TimeSpan.Zero, logger);
        var failing = new FailingCheck(new InvalidOperationException("The check failed."));
        var stopped = new List<string>();
        await checks.WatchAsync(Watching("first"), failing.RunAsync, stopped.Add, None);
        await logger.Thrown.WaitAsync(TestPatience.Bound, None);

        List<Exception> thrown = await RepeatUntilAsync(() => stopped.Count > 0, checks, failing, stopped);
        await failing.Again.WaitAsync(TestPatience.Bound, None);

        Assert.Empty(thrown);
        Assert.Equal(["first"], stopped);
        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Error && entry.Message.Contains("first", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_watch_request_still_holding_the_watch_starts_checks_that_ended_while_logging_keeps_throwing()
    {
        var logger = new FaultingLogger(int.MaxValue);
        await using var checks = new WatchedChecks(Kind, TimeProvider.System, TimeSpan.Zero, logger);
        var failing = new FailingCheck(new InvalidOperationException("The check failed."));
        var stopped = new List<string>();
        await checks.WatchAsync(Watching("first"), failing.RunAsync, stopped.Add, None);
        await logger.Thrown.WaitAsync(TestPatience.Bound, None);

        List<Exception> thrown = await RepeatUntilAsync(() => failing.Again.IsCompleted, checks, failing, stopped);

        Assert.Empty(thrown);
        Assert.Equal(["first"], stopped);
    }

    [Fact]
    public async Task A_watch_request_removing_the_watch_of_checks_that_ended_on_a_failure_throws_it_and_a_later_request_checks_again()
    {
        var logger = new FaultingLogger(1);
        await using var checks = new WatchedChecks(Kind, TimeProvider.System, TimeSpan.Zero, logger);
        var failing = new FailingCheck(new InvalidOperationException("The check failed."));
        var stopped = new List<string>();
        await checks.WatchAsync(Watching("first"), failing.RunAsync, stopped.Add, None);
        await logger.Thrown.WaitAsync(TestPatience.Bound, None);

        // Stopping waits for the loop, so it meets the failure whether or not the loop has ended yet.
        Exception thrown = await Assert.ThrowsAsync<IOException>(() => checks.WatchAsync(new WatchRequest("first", []), failing.RunAsync, stopped.Add, None));
        Assert.Same(logger.Failure, thrown);
        Assert.Equal(["first"], stopped);

        await checks.WatchAsync(Watching("first"), failing.RunAsync, stopped.Add, None);
        await failing.Again.WaitAsync(TestPatience.Bound, None);
        Assert.Equal(["first"], stopped);
    }

    private static WatchRequest Watching(string project) => new(project, [new Watch(Kind, [])]);

    /// <summary>
    /// Sends watch requests holding the watch for <c>first</c> until <paramref name="done"/> holds, within
    /// <see cref="TestPatience.Bound"/>, and answers what any of them threw. Nothing outside the loop shows the
    /// moment a failed loop has ended, and a request that finds it still running does nothing, so repeating is safe.
    /// </summary>
    private static async Task<List<Exception>> RepeatUntilAsync(Func<bool> done, WatchedChecks checks, FailingCheck failing, List<string> stopped)
    {
        List<Exception> thrown = [];
        using var patience = new CancellationTokenSource(TestPatience.Bound);
        while (!done())
        {
            if (await Record.ExceptionAsync(() => checks.WatchAsync(Watching("first"), failing.RunAsync, stopped.Add, None)) is { } failure)
            {
                thrown.Add(failure);
            }

            await Task.Delay(TimeSpan.FromMilliseconds(10), patience.Token);
        }

        return thrown;
    }

    /// <summary>
    /// A check that throws <paramref name="failure"/> on its first call, and on every later call signals
    /// <see cref="Again"/> and holds until its token is cancelled.
    /// </summary>
    private sealed class FailingCheck(Exception failure)
    {
        private readonly TaskCompletionSource again = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int calls;

        public Task Again => again.Task;

        public async Task RunAsync(string project, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                throw failure;
            }

            again.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
    }

    /// <summary>
    /// A logger that keeps each entry's level and message, and whose first <paramref name="throwing"/> calls signal
    /// <see cref="Thrown"/> and then throw <see cref="Failure"/>, as a failing logging provider would.
    /// </summary>
    private sealed class FaultingLogger(int throwing) : ILogger
    {
        private readonly Lock gate = new();
        private readonly List<(LogLevel Level, string Message)> entries = [];
        private readonly TaskCompletionSource thrown = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int calls;

        public IOException Failure { get; } = new("The logging provider failed.");

        public Task Thrown => thrown.Task;

        public IReadOnlyList<(LogLevel Level, string Message)> Entries
        {
            get
            {
                lock (gate)
                {
                    return [.. entries];
                }
            }
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (Interlocked.Increment(ref calls) <= throwing)
            {
                thrown.TrySetResult();
                throw Failure;
            }

            lock (gate)
            {
                entries.Add((logLevel, formatter(state, exception)));
            }
        }
    }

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
