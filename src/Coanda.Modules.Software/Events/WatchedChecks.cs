using Coanda.Sdk.Contract;

namespace Coanda.Modules.Software.Events;

/// <summary>
/// The checks one of the module's event producers runs: while the last watch request for a project holds a
/// watch for <paramref name="kind"/>, the producer's check runs on that project every
/// <paramref name="interval"/>, timed on <paramref name="clock"/>, and once a later request holds none, or
/// this is disposed, no check of it runs. A watch for any other kind starts nothing here.
/// </summary>
internal sealed class WatchedChecks(string kind, TimeProvider clock, TimeSpan interval) : IAsyncDisposable
{
    private readonly SemaphoreSlim changing = new(1, 1);
    private readonly Dictionary<string, Checking> checking = new(StringComparer.Ordinal);
    private bool disposed;

    /// <summary>
    /// Holds <paramref name="request"/>'s watches as the project's whole set, replacing the set an earlier
    /// request carried, and starts the project's checks of <paramref name="check"/> or stops them to match.
    /// </summary>
    public async Task WatchAsync(WatchRequest request, Func<string, CancellationToken, Task> check, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(check);
        await changing.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            bool wanted = request.Watches.Any(w => string.Equals(w.Kind, kind, StringComparison.Ordinal));
            checking.TryGetValue(request.Project, out Checking? held);
            switch (wanted, held)
            {
                case (true, null):
                    checking[request.Project] = Checking.Start(token => LoopAsync(request.Project, check, token));
                    break;
                case (false, { } stopped):
                    checking.Remove(request.Project);
                    await stopped.StopAsync();
                    break;
            }
        }
        finally
        {
            changing.Release();
        }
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
        }
        finally
        {
            changing.Release();
        }

        foreach (Checking stopped in stopping)
        {
            await stopped.StopAsync();
        }
    }

    private async Task LoopAsync(string project, Func<string, CancellationToken, Task> check, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await Task.Delay(interval, clock, cancellationToken);
            await check(project, cancellationToken);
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
