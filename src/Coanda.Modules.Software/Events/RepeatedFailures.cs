using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Coanda.Modules.Software.Events;

/// <summary>
/// The message of the last failure a check logged at error for each thing it checks at one place, keyed by
/// <typeparamref name="TKey"/>, so that the same failure found again with no successful check of that thing in
/// between is logged at debug and not at error again. The checks of several projects run at once and share one
/// instance, so every member is safe for concurrent use.
/// </summary>
internal sealed class RepeatedFailures<TKey> where TKey : notnull
{
    private readonly ConcurrentDictionary<TKey, string> last = new();

    /// <summary>
    /// The level to log <paramref name="failure"/> of <paramref name="key"/> at: <see cref="LogLevel.Debug"/> when the
    /// last failure logged for it at error had the same message, and <see cref="LogLevel.Error"/> otherwise, after which
    /// that message is the one remembered.
    /// </summary>
    public LogLevel LevelOf(TKey key, Exception failure)
    {
        string message = failure.Message;
        bool repeated = false;
        last.AddOrUpdate(
            key,
            message,
            (_, previous) =>
            {
                repeated = string.Equals(previous, message, StringComparison.Ordinal);
                return message;
            });
        return repeated
            ? LogLevel.Debug
            : LogLevel.Error;
    }

    /// <summary>Forgets the last failure of <paramref name="key"/>, after a successful check of it.</summary>
    public void Succeeded(TKey key) => last.TryRemove(key, out _);

    /// <summary>Forgets the last failure of every key <paramref name="gone"/> holds for, things no longer checked.</summary>
    public void Forget(Func<TKey, bool> gone)
    {
        foreach (TKey key in last.Keys.Where(gone))
        {
            last.TryRemove(key, out _);
        }
    }
}
