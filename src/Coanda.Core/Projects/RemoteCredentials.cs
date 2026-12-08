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
    /// of a URL with a scheme; null parts when the remote is no such URL or no user information is found. The remote
    /// is read with its surrounding whitespace left out, as a repo's name is (<see cref="ProjectRepo.NameOf"/>), and
    /// past any of git's <c>&lt;transport&gt;::</c> prefixes, so <c>foo::https://token@host/x</c> is read as the URL
    /// after the prefix. The authority ends at the first <c>/</c>, <c>?</c>, or <c>#</c>, so an <c>@</c> in the path
    /// is not read as one, and the user information ends at the authority's last <c>@</c>, so a password holding an
    /// <c>@</c> is read whole. An authority holding no <c>@</c> may still be the front of a pasted password holding
    /// an unescaped <c>/</c>, <c>?</c>, or <c>#</c>, as in <c>https://user:ab/cd@host/x</c>; see
    /// <see cref="PasswordEnd"/> for when it is read that way.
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

        string scheme = trimmed[addressStart..separator];
        string afterScheme = trimmed[(separator + 3)..];
        int authorityEnd = afterScheme.IndexOfAny(['/', '?', '#']) is var end and >= 0 ? end : afterScheme.Length;
        string authority = afterScheme[..authorityEnd];
        int at = authority.LastIndexOf('@') is var inAuthority and >= 0
            ? inAuthority
            : PasswordEnd(scheme, authority, afterScheme);
        return at < 0
            ? (null, null, null, null)
            : (trimmed[..addressStart], scheme, afterScheme[..at], afterScheme[(at + 1)..]);
    }

    /// <summary>
    /// Where the user information ends when <paramref name="authority"/> holds no <c>@</c> but is the front of a
    /// password holding an unescaped <c>/</c>, <c>?</c>, or <c>#</c>, or -1 when it is not. It never is in a
    /// <c>file</c> URL, whose authority may be a drive letter, or when the authority is a bracketed IPv6 host. It
    /// is when the authority holds a <c>:</c> (after a user name, or after none), an <c>@</c> follows, and what
    /// follows the <c>:</c> is no port (as in <c>https://user:ab/cd@host/x</c>). Digits after the <c>:</c> are
    /// always read as a port, so an <c>@</c> in a real port's path or query is never read as the end of a password;
    /// a password that starts with digits and then holds a <c>/</c>, <c>?</c>, or <c>#</c> gets past, which is the
    /// cost of that. The user information ends at the last <c>@</c> before the first <c>/</c>, <c>?</c>, or
    /// <c>#</c> after the first <c>@</c>, so a password holding an <c>@</c> is read whole.
    /// </summary>
    private static int PasswordEnd(string scheme, string authority, string afterScheme)
    {
        int colon = authority.IndexOf(':');
        if (scheme.Equals("file", StringComparison.OrdinalIgnoreCase) || authority.StartsWith('[') || colon < 0)
        {
            return -1;
        }

        int firstAt = afterScheme.IndexOf('@', colon);
        if (firstAt < 0)
        {
            return -1;
        }

        string port = authority[(colon + 1)..];
        bool passwordLike = port.Length == 0 || !port.All(char.IsAsciiDigit);
        int userInformationEnd = afterScheme.IndexOfAny(['/', '?', '#'], firstAt + 1) is var after and >= 0 ? after : afterScheme.Length;
        return passwordLike
            ? afterScheme.LastIndexOf('@', userInformationEnd - 1)
            : -1;
    }

    /// <summary>Whether <paramref name="text"/> is a URL scheme: a letter, then letters, digits, <c>+</c>, <c>.</c>, and <c>-</c>.</summary>
    private static bool IsScheme(string text) =>
        text is [var first, ..] && char.IsAsciiLetter(first)
            && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '.' or '-');
}
