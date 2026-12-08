using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Coanda.Daemon.Api.Portal;

/// <summary>
/// The portal's one-time codes and the sessions they are exchanged for, held in this daemon's memory alone,
/// so none survives a restart. Only the SHA-256 hash of a code or a session is kept; neither the value nor
/// its hash is written to the store, the log, or any file. A code is good for one exchange within
/// <see cref="CodeLifetime"/> of its mint, and a session for <see cref="SessionLifetime"/> from its exchange,
/// however recently it was used, since a polling page is never idle.
/// </summary>
public sealed class PortalSessions(TimeProvider clock, ILogger<PortalSessions> logger)
{
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(1);

    public static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(12);

    /// <summary>A code carries 128 random bits.</summary>
    private const int CodeBytes = 16;

    /// <summary>A session carries 256 random bits.</summary>
    private const int SessionBytes = 32;

    private readonly Lock gate = new();

    /// <summary>Each minted code's hash, with when it was minted and whether it has been presented.</summary>
    private readonly Dictionary<string, MintedCode> codes = new(StringComparer.Ordinal);

    /// <summary>Each live session's hash, with when it was exchanged.</summary>
    private readonly Dictionary<string, DateTimeOffset> sessions = new(StringComparer.Ordinal);

    /// <summary>Mints a one-time code and keeps only its hash.</summary>
    public string MintCode()
    {
        string code = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(CodeBytes));
        DateTimeOffset now = clock.GetUtcNow();
        lock (gate)
        {
            Prune(now);
            codes[Hash(code)] = new MintedCode(now, Presented: false);
        }

        return code;
    }

    /// <summary>
    /// Exchanges <paramref name="code"/> for a new session when it is a code this daemon minted, never presented
    /// before, and presented within a minute of its mint; null otherwise. A code presented a second time is
    /// refused and the refusal is logged, without the code.
    /// </summary>
    public PortalSession? Exchange(string? code)
    {
        if (string.IsNullOrEmpty(code))
        {
            return null;
        }

        DateTimeOffset now = clock.GetUtcNow();
        string hash = Hash(code);
        lock (gate)
        {
            if (!codes.TryGetValue(hash, out MintedCode? minted))
            {
                return null;
            }

            if (minted.Presented)
            {
                logger.LogWarning("A portal code was presented a second time and refused; a code is exchanged at most once.");
                return null;
            }

            codes[hash] = minted with { Presented = true };
            if (now - minted.MintedAt >= CodeLifetime)
            {
                return null;
            }

            string session = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(SessionBytes));
            sessions[Hash(session)] = now;
            return new PortalSession(session, now + SessionLifetime);
        }
    }

    /// <summary>True when <paramref name="presented"/> is a live session: exchanged here less than twelve hours ago and not closed.</summary>
    public bool Resolves(string presented)
    {
        if (string.IsNullOrEmpty(presented))
        {
            return false;
        }

        DateTimeOffset now = clock.GetUtcNow();
        string hash = Hash(presented);
        lock (gate)
        {
            if (!sessions.TryGetValue(hash, out DateTimeOffset exchangedAt))
            {
                return false;
            }

            if (now - exchangedAt < SessionLifetime)
            {
                return true;
            }

            sessions.Remove(hash);
            return false;
        }
    }

    /// <summary>
    /// Ends every live session and removes every code not yet presented, so none can still be exchanged, and gives how
    /// many live sessions it ended and how many of the codes it removed were still within their minute. A code already
    /// presented is kept, so a second presentation of it is still told apart and logged.
    /// </summary>
    public PortalClosed CloseAll()
    {
        DateTimeOffset now = clock.GetUtcNow();
        lock (gate)
        {
            int live = sessions.Values.Count(exchangedAt => now - exchangedAt < SessionLifetime);
            sessions.Clear();
            List<KeyValuePair<string, MintedCode>> pending = [.. codes.Where(c => !c.Value.Presented)];
            foreach (KeyValuePair<string, MintedCode> code in pending)
            {
                codes.Remove(code.Key);
            }

            return new PortalClosed(live, pending.Count(c => now - c.Value.MintedAt < CodeLifetime));
        }
    }

    /// <summary>
    /// Drops the sessions past their cap and the codes that can no longer be exchanged. A presented code is kept
    /// for as long as a session lives, so a second presentation within that time is still told apart and logged.
    /// </summary>
    private void Prune(DateTimeOffset now)
    {
        foreach (string expired in sessions.Where(s => now - s.Value >= SessionLifetime).Select(s => s.Key).ToList())
        {
            sessions.Remove(expired);
        }

        foreach (string stale in codes.Where(c => now - c.Value.MintedAt >= SessionLifetime).Select(c => c.Key).ToList())
        {
            codes.Remove(stale);
        }
    }

    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private sealed record MintedCode(DateTimeOffset MintedAt, bool Presented);
}

/// <summary>What a close ended: the live sessions, and the codes not yet presented that were still within their minute.</summary>
public sealed record PortalClosed(int Sessions, int Codes);

/// <summary>A portal session as the exchange answers it: the value the page sends in its header, and when it stops being accepted.</summary>
public sealed record PortalSession(string Session, DateTimeOffset ExpiresAt);
