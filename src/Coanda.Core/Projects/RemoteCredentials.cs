namespace Coanda.Core.Projects;

/// <summary>
/// Whether a repo's remote carries credentials, which a registration refuses because the remote is recorded
/// exactly as given and replicated to every repo's remote. A remote carries credentials when it is a URL with a
/// scheme whose user information holds a password (a <c>:</c>), or an <c>http</c> or <c>https</c> URL with any
/// user information, since a token often stands alone there. A user name alone in another scheme's URL, such as
/// <c>ssh://git@host/owner/repo.git</c>, and an scp-like address such as <c>git@host:owner/repo.git</c>, which
/// has no scheme, carry none. The core cannot reference the SDK, so this is its own small parse.
/// </summary>
public static class RemoteCredentials
{
    /// <summary>Whether <paramref name="remote"/> carries credentials in its user information.</summary>
    public static bool Carries(string remote) =>
        Split(remote) is (_, { } scheme, { } userInformation, _)
            && (userInformation.Contains(':', StringComparison.Ordinal)
                || scheme.Equals("http", StringComparison.OrdinalIgnoreCase)
                || scheme.Equals("https", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// <paramref name="remote"/> with the user information of its URL left out, as in <c>https://host/path</c>
    /// for <c>https://user:secret@host/path</c>, read without its surrounding whitespace, or as given when it is no
    /// URL with a scheme or has none.
    /// </summary>
    public static string WithoutUserInformation(string remote) =>
        Split(remote) is ({ } transports, { } scheme, { }, { } rest)
            ? $"{transports}{scheme}://{rest}"
            : remote;

    /// <summary>
    /// Any transport prefixes, the scheme, the user information, and what follows the user information's <c>@</c>,
    /// of a URL with a scheme; null parts when the remote is no such URL or its authority holds no <c>@</c>. The remote is read
    /// with its surrounding whitespace left out, as a repo's name is (<see cref="ProjectRepo.NameOf"/>), and past
    /// any of git's <c>&lt;transport&gt;::</c> prefixes, so <c>foo::https://token@host/x</c> is read as the URL
    /// after the prefix. The authority ends at the first <c>/</c>,
    /// <c>?</c>, or <c>#</c>, so an <c>@</c> in the path is not read as one, and the user information ends at the
    /// authority's last <c>@</c>, so a password holding an <c>@</c> is read whole. An authority holding no
    /// <c>@</c> but a <c>:</c> that starts no port, as in <c>https://user:ab/cd@host/x</c>, reads as a password
    /// with a <c>/</c> in it, so there the user information ends at the last <c>@</c> before any <c>?</c> or
    /// <c>#</c>.
    /// </summary>
    private static (string? Transports, string? Scheme, string? UserInformation, string? AfterAt) Split(string remote)
    {
        string trimmed = remote.Trim();
        int addressStart = 0;
        while (trimmed.IndexOf("::", addressStart, StringComparison.Ordinal) is var transportEnd and > 0
            && IsScheme(trimmed[addressStart..transportEnd]))
        {
            addressStart = transportEnd + 2;
        }

        int separator = trimmed.IndexOf("://", addressStart, StringComparison.Ordinal);
        if (separator <= addressStart || !IsScheme(trimmed[addressStart..separator]))
        {
            return (null, null, null, null);
        }

        string afterScheme = trimmed[(separator + 3)..];
        int queryStart = afterScheme.IndexOfAny(['?', '#']) is var query and >= 0 ? query : afterScheme.Length;
        int authorityEnd = afterScheme.IndexOfAny(['/', '?', '#']) is var end and >= 0 ? end : afterScheme.Length;
        string authority = afterScheme[..authorityEnd];
        int at = authority.LastIndexOf('@') switch
        {
            >= 0 and int inAuthority => inAuthority,
            _ when HasPassword(authority) => afterScheme[..queryStart].LastIndexOf('@'),
            _ => -1,
        };
        return at < 0
            ? (null, null, null, null)
            : (trimmed[..addressStart], trimmed[addressStart..separator], afterScheme[..at], afterScheme[(at + 1)..]);
    }

    /// <summary>Whether an authority holding no <c>@</c> holds a <c>:</c> followed by anything but a port's digits.</summary>
    private static bool HasPassword(string authority) =>
        authority.IndexOf(':') is var colon and >= 0
            && !(authority.Length > colon + 1 && authority[(colon + 1)..].All(char.IsAsciiDigit));

    /// <summary>Whether <paramref name="text"/> is a URL scheme: a letter, then letters, digits, <c>+</c>, <c>.</c>, and <c>-</c>.</summary>
    private static bool IsScheme(string text) =>
        text is [var first, ..] && char.IsAsciiLetter(first)
            && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '.' or '-');
}
