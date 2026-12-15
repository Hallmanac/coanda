namespace Coanda.Core.Projects;

/// <summary>
/// The credentials rule a registration applies to each repo's remote, which it refuses when the rule is broken
/// because the remote is recorded exactly as given and replicated to every repo's remote. The core cannot
/// reference the SDK, so this is its own small parse.
/// </summary>
public static class RemoteCredentials
{
    /// <summary>
    /// Whether <paramref name="remote"/> breaks the credentials rule. It does when it is an <c>http</c> or
    /// <c>https</c> URL, in any letter case, holding an <c>@</c> anywhere after its <c>://</c>, since a token often
    /// stands alone in the user information and no such remote needs an <c>@</c> elsewhere; or when it is a URL of
    /// another scheme whose user information holds a password (a <c>:</c>). A user name alone in another scheme's
    /// URL, such as <c>ssh://git@host/owner/repo.git</c>, and an scp-like address such as
    /// <c>git@host:owner/repo.git</c>, which has no scheme, break nothing. The remote is read with its surrounding
    /// whitespace left out, as a repo's name is (<see cref="ProjectRepo.NameOf"/>), and past any of git's
    /// <c>&lt;transport&gt;::</c> prefixes, so <c>foo::https://token@host/x</c> is read as the URL after the prefix.
    /// </summary>
    /// <remarks>
    /// A stated limit: a URL of a scheme other than <c>http</c> or <c>https</c> whose password holds an unescaped
    /// <c>/</c>, <c>?</c>, or <c>#</c>, and is all digits up to the first of them, such as
    /// <c>ssh://user:12/cd@host/x.git</c>, is not refused, because those digits are read as a port (see
    /// <see cref="PasswordEnd"/>). A password whose text before that character holds anything but digits, such as
    /// <c>ssh://user:1a/cd@host/x.git</c>, is still refused.
    /// </remarks>
    public static bool Carries(string remote) =>
        Split(remote) switch
        {
            ({ } scheme, { } afterScheme) when IsHttp(scheme) => afterScheme.Contains('@', StringComparison.Ordinal),
            ({ } scheme, { } afterScheme) => UserInformation(scheme, afterScheme)?.Contains(':', StringComparison.Ordinal) ?? false,
            _ => false,
        };

    /// <summary>
    /// The scheme of a URL and what follows its <c>://</c>, read without surrounding whitespace and past any
    /// transport prefixes as <see cref="Carries"/> says; null parts when the remote is no URL with a scheme.
    /// </summary>
    private static (string? Scheme, string? AfterScheme) Split(string remote)
    {
        string trimmed = remote.Trim();
        int addressStart = 0;
        while (trimmed.IndexOf("::", addressStart, StringComparison.Ordinal) is var transportEnd and > 0
            && IsScheme(trimmed[addressStart..transportEnd]))
        {
            addressStart = transportEnd + 2;
        }

        int separator = trimmed.IndexOf("://", addressStart, StringComparison.Ordinal);
        return separator <= addressStart || !IsScheme(trimmed[addressStart..separator])
            ? (null, null)
            : (trimmed[addressStart..separator], trimmed[(separator + 3)..]);
    }

    /// <summary>
    /// The user information of a URL of a scheme other than <c>http</c> or <c>https</c>, given its scheme and what
    /// follows its <c>://</c>, or null when none is found. The authority ends at the first <c>/</c>, <c>?</c>, or
    /// <c>#</c>, so an <c>@</c> in the path is not read as one, and the user information ends at the authority's
    /// last <c>@</c>, so a password holding an <c>@</c> is read whole. An authority holding no <c>@</c> may still be
    /// the front of a pasted password holding an unescaped <c>/</c>, <c>?</c>, or <c>#</c>, as in
    /// <c>ssh://user:ab/cd@host/x</c>; see <see cref="PasswordEnd"/> for when it is read that way.
    /// </summary>
    private static string? UserInformation(string scheme, string afterScheme)
    {
        int authorityEnd = afterScheme.IndexOfAny(['/', '?', '#']) is var end and >= 0 ? end : afterScheme.Length;
        string authority = afterScheme[..authorityEnd];
        int at = authority.LastIndexOf('@') is var inAuthority and >= 0
            ? inAuthority
            : PasswordEnd(scheme, authority, afterScheme);
        return at < 0
            ? null
            : afterScheme[..at];
    }

    /// <summary>
    /// Where the user information ends when <paramref name="authority"/> holds no <c>@</c> but is the front of a
    /// password holding an unescaped <c>/</c>, <c>?</c>, or <c>#</c>, or -1 when it is not. It never is in a
    /// <c>file</c> URL, whose authority may be a drive letter, or when the authority is a bracketed IPv6 host. It
    /// is when the authority holds a <c>:</c> (after a user name, or after none), an <c>@</c> follows, and what
    /// follows the <c>:</c> up to the first <c>/</c>, <c>?</c>, or <c>#</c> is empty or holds anything but digits
    /// (as in <c>ssh://user:ab/cd@host/x</c>). When all of it is digits it is read as a port, so an <c>@</c> in a
    /// real port's path or query is never read as the end of a password; a password that is all digits up to its
    /// first <c>/</c>, <c>?</c>, or <c>#</c> gets past, which is the cost of that, and the limit
    /// <see cref="Carries"/> states. The user information ends at the last <c>@</c> before the first <c>/</c>,
    /// <c>?</c>, or <c>#</c> after the first <c>@</c>, so a password holding an <c>@</c> is read whole.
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

    /// <summary>Whether <paramref name="scheme"/> is <c>http</c> or <c>https</c>, in any letter case.</summary>
    private static bool IsHttp(string scheme) =>
        scheme.Equals("http", StringComparison.OrdinalIgnoreCase) || scheme.Equals("https", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="text"/> is a URL scheme: a letter, then letters, digits, <c>+</c>, <c>.</c>, and <c>-</c>.</summary>
    private static bool IsScheme(string text) =>
        text is [var first, ..] && char.IsAsciiLetter(first)
            && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '.' or '-');
}
