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
        Split(remote) is ({ } scheme, { } userInformation, _)
            && (userInformation.Contains(':', StringComparison.Ordinal)
                || scheme.Equals("http", StringComparison.OrdinalIgnoreCase)
                || scheme.Equals("https", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// <paramref name="remote"/> with the user information of its URL left out, as in <c>https://host/path</c>
    /// for <c>https://user:secret@host/path</c>, or as given when it is no URL with a scheme or has none.
    /// </summary>
    public static string WithoutUserInformation(string remote) =>
        Split(remote) is ({ } scheme, { }, { } rest)
            ? $"{scheme}://{rest}"
            : remote;

    /// <summary>
    /// The scheme, the user information, and what follows the user information's <c>@</c>, of a URL with a
    /// scheme; null parts when the remote is no such URL or its authority holds no <c>@</c>. The authority ends
    /// at the first <c>/</c>, <c>?</c>, or <c>#</c>, so an <c>@</c> in the path is not read as one, and the user
    /// information ends at the authority's last <c>@</c>, so a password holding an <c>@</c> is read whole.
    /// </summary>
    private static (string? Scheme, string? UserInformation, string? AfterAt) Split(string remote)
    {
        int separator = remote.IndexOf("://", StringComparison.Ordinal);
        if (separator <= 0 || !IsScheme(remote[..separator]))
        {
            return (null, null, null);
        }

        string afterScheme = remote[(separator + 3)..];
        int authorityEnd = afterScheme.IndexOfAny(['/', '?', '#']) is var end and >= 0 ? end : afterScheme.Length;
        int at = afterScheme[..authorityEnd].LastIndexOf('@');
        return at < 0
            ? (null, null, null)
            : (remote[..separator], afterScheme[..at], afterScheme[(at + 1)..]);
    }

    /// <summary>Whether <paramref name="text"/> is a URL scheme: a letter, then letters, digits, <c>+</c>, <c>.</c>, and <c>-</c>.</summary>
    private static bool IsScheme(string text) =>
        text is [var first, ..] && char.IsAsciiLetter(first)
            && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '.' or '-');
}
