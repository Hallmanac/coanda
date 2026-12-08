using Coanda.Sdk.Contract;

namespace Coanda.Modules.Software.Events;

/// <summary>
/// The checks one of the module's event producers runs: while the last watch request for a project holds a
/// watch for <paramref name="kind"/>, the producer's check runs on that project every
/// <paramref name="interval"/>, timed on <paramref name="clock"/>, and once a later request holds none, or
/// this is disposed, no check of it runs. A watch for any other kind starts nothing here. It also holds the
/// project's watches for <paramref name="kind"/> as the last request carried them, which
/// <see cref="Matches"/> applies to an event the producer is about to record.
/// </summary>
internal sealed class WatchedChecks(string kind, TimeProvider clock, TimeSpan interval) : IAsyncDisposable
{
    private readonly SemaphoreSlim changing = new(1, 1);
    private readonly Dictionary<string, Checking> checking = new(StringComparer.Ordinal);
    private readonly Lock holding = new();
    private readonly Dictionary<string, IReadOnlyList<Watch>> held = new(StringComparer.Ordinal);
    private bool disposed;

    /// <summary>
    /// Holds <paramref name="request"/>'s watches as the project's whole set, replacing the set an earlier
    /// request carried, and starts the project's checks of <paramref name="check"/> or stops them to match.
    /// </summary>
    public Task WatchAsync(WatchRequest request, Func<string, CancellationToken, Task> check, CancellationToken cancellationToken) =>
        WatchAsync(request, check, static _ => { }, cancellationToken);

    /// <summary>
    /// Holds <paramref name="request"/>'s watches as the project's whole set, replacing the set an earlier
    /// request carried, and starts the project's checks of <paramref name="check"/> or stops them to match. When
    /// it stops them, it calls <paramref name="stopped"/> with the project once no check of it is running and
    /// before any later request can start them again.
    /// </summary>
    public async Task WatchAsync(
        WatchRequest request,
        Func<string, CancellationToken, Task> check,
        Action<string> stopped,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(check);
        ArgumentNullException.ThrowIfNull(stopped);
        await changing.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            IReadOnlyList<Watch> watches = [.. request.Watches.Where(w => string.Equals(w.Kind, kind, StringComparison.Ordinal))];
            bool wanted = watches.Count > 0;
            lock (holding)
            {
                if (wanted)
                {
                    held[request.Project] = watches;
                }
                else
                {
                    held.Remove(request.Project);
                }
            }

            checking.TryGetValue(request.Project, out Checking? running);
            switch (wanted, running)
            {
                case (true, null):
                    checking[request.Project] = Checking.Start(token => LoopAsync(request.Project, check, token));
                    break;
                case (false, { } ending):
                    checking.Remove(request.Project);
                    try
                    {
                        await ending.StopAsync();
                    }
                    finally
                    {
                        stopped(request.Project);
                    }

                    break;
            }
        }
        finally
        {
            changing.Release();
        }
    }

    /// <summary>
    /// Whether an event of the kind carrying <paramref name="fields"/> matches at least one watch held for
    /// <paramref name="project"/>: a watch matches when each of its filters' fields holds exactly the filter's
    /// value, so a watch with no filters matches every event, and a project holding no watch matches none.
    /// </summary>
    public bool Matches(string project, IReadOnlyDictionary<string, string> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        IReadOnlyList<Watch>? watches;
        lock (holding)
        {
            held.TryGetValue(project, out watches);
        }

        return (watches ?? []).Any(watch => watch.Filters.All(filter =>
            fields.TryGetValue(filter.Field, out string? value) && string.Equals(value, filter.Value, StringComparison.Ordinal)));
    }

    /// <summary>
    /// Whether an event of the kind whose <paramref name="field"/> holds <paramref name="value"/> can match a watch held
    /// for <paramref name="project"/>, whatever its other fields hold: whether a watch held for it filters that field on
    /// no other value, a watch with no filter on the field included. A project holding no watch can match nothing.
    /// </summary>
    public bool MayMatch(string project, string field, string value)
    {
        IReadOnlyList<Watch>? watches;
        lock (holding)
        {
            held.TryGetValue(project, out watches);
        }

        return (watches ?? []).Any(watch => watch.Filters.All(filter =>
            !string.Equals(filter.Field, field, StringComparison.Ordinal) || string.Equals(filter.Value, value, StringComparison.Ordinal)));
    }

    public async ValueTask DisposeAsync()
    {
        List<Checking> stopping;
        await changing.WaitAsync();
        try
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            stopping = [.. checking.Values];
            checking.Clear();
            lock (holding)
            {
                held.Clear();
            }
        }
        finally
        {
            changing.Release();
        }

        // Every project's checks stop even when one project's loop had already failed before it was stopped.
        List<Exception> failures = [];
        foreach (Checking stopped in stopping)
        {
            try
            {
                await stopped.StopAsync();
            }
            catch (Exception failure)
            {
                failures.Add(failure);
            }
        }

        if (failures.Count > 0)
        {
            throw new AggregateException(failures);
        }
    }

    private async Task LoopAsync(string project, Func<string, CancellationToken, Task> check, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(interval, clock, cancellationToken);
                await check(project, cancellationToken);
            }
            catch (Exception) when (cancellationToken.IsCancellationRequested)
            {
                // Once stopping has begun, whatever the check in flight throws is the stop's doing: a read
                // cut short may surface as a refused connection rather than a cancellation, and stopping
                // must not hand that failure to whoever stopped the checks.
                return;
            }
        }
    }

    /// <summary>One project's checks running, and the means to stop them.</summary>
    private sealed class Checking
    {
        private readonly CancellationTokenSource stopping = new();
        private Task running = Task.CompletedTask;

        public static Checking Start(Func<CancellationToken, Task> loop)
        {
            var checking = new Checking();
            CancellationToken token = checking.stopping.Token;
            checking.running = Task.Run(() => loop(token), CancellationToken.None);
            return checking;
        }

        /// <summary>Stops the checks and waits for the one running, if any, to end.</summary>
        public async Task StopAsync()
        {
            await stopping.CancelAsync();
            try
            {
                await running;
            }
            catch (OperationCanceledException)
            {
                // Stopping is how the loop ends.
            }
            finally
            {
                stopping.Dispose();
            }
        }
    }
}
