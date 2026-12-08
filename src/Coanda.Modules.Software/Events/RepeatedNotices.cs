using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Coanda.Modules.Software.Events;

/// <summary>
/// The last notice a check logged at information for each thing it checks at one place, keyed by
/// <typeparamref name="TKey"/>, so that the same notice found again at a later check is logged at debug and not at
/// information again, until the notice changes or the thing is forgotten. The checks of several projects run at
/// once and share one instance, so every member is safe for concurrent use.
/// </summary>
internal sealed class RepeatedNotices<TKey> where TKey : notnull
{
    private readonly ConcurrentDictionary<TKey, string> last = new();

    /// <summary>
    /// The level to log <paramref name="notice"/> of <paramref name="key"/> at: <see cref="LogLevel.Debug"/> when the
    /// last notice logged for it at information was the same, and <see cref="LogLevel.Information"/> otherwise, after
    /// which <paramref name="notice"/> is the one remembered.
    /// </summary>
    public LogLevel LevelOf(TKey key, string notice)
    {
        bool repeated = false;
        last.AddOrUpdate(
            key,
            notice,
            (_, previous) =>
            {
                repeated = string.Equals(previous, notice, StringComparison.Ordinal);
                return notice;
            });
        return repeated
            ? LogLevel.Debug
            : LogLevel.Information;
    }

    /// <summary>Forgets the notice of <paramref name="key"/>, once what it said no longer holds.</summary>
    public void Forget(TKey key) => last.TryRemove(key, out _);

    /// <summary>Forgets the notice of every key <paramref name="gone"/> holds for.</summary>
    public void Forget(Func<TKey, bool> gone)
    {
        foreach (TKey key in last.Keys.Where(gone))
        {
            last.TryRemove(key, out _);
        }
    }
}
