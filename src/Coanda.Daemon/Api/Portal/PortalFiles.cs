using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;

namespace Coanda.Daemon.Api.Portal;

/// <summary>
/// Serves the files of the portal's directory (<see cref="DaemonOptions.PortalPath"/>) under <c>/portal/</c> and nowhere
/// else. A path that names a dot segment, an empty segment, a backslash, a colon, a control character, or anything still
/// percent-encoded is refused with 400 before the file system is touched, and so is one whose full path would land
/// outside the directory; a file or folder that is a link is never followed. When the directory is absent, every path
/// answers with one sentence saying the portal is not installed.
/// </summary>
public sealed class PortalFiles(string? root)
{
    public const string NotInstalled = "The portal is not installed.";

    private static readonly FileExtensionContentTypeProvider ContentTypes = new();

    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    /// <summary>True when the portal's directory is set and exists; the code mint refuses while it is false.</summary>
    public bool Installed => root is not null && Directory.Exists(root);

    public IResult Answer(HttpContext context)
    {
        // The route matches without regard to case and with or without the trailing slash, so only the length is relied on.
        string path = context.Request.Path.Value ?? string.Empty;
        if (path.Length <= PortalEndpoints.FilesPrefix.Length)
        {
            // The page's own addresses are relative to the folder, so the folder is always asked for with its slash.
            return Results.Redirect($"{PortalEndpoints.FilesPrefix}/");
        }

        if (root is null || !Directory.Exists(root))
        {
            return Results.Text(NotInstalled, "text/plain; charset=utf-8", statusCode: StatusCodes.Status404NotFound);
        }

        string relative = path[(PortalEndpoints.FilesPrefix.Length + 1)..];
        string[] segments = relative.Split('/');
        if (!segments.Select((s, i) => Acceptable(s, i == segments.Length - 1)).All(ok => ok))
        {
            return Results.Text("The path names no file the portal serves.", "text/plain; charset=utf-8", statusCode: StatusCodes.Status400BadRequest);
        }

        if (segments[^1].Length == 0)
        {
            segments[^1] = "index.html";
        }

        string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string full = Path.GetFullPath(Path.Combine([folder, .. segments]));
        if (!full.StartsWith(folder + Path.DirectorySeparatorChar, PathComparison))
        {
            return Results.Text("The path names no file the portal serves.", "text/plain; charset=utf-8", statusCode: StatusCodes.Status400BadRequest);
        }

        return File.Exists(full) && !PassesThroughLink(folder, segments) && ContentTypes.TryGetContentType(full, out string? contentType)
            ? Results.File(full, contentType)
            : Results.Text("The portal has no such file.", "text/plain; charset=utf-8", statusCode: StatusCodes.Status404NotFound);
    }

    /// <summary>
    /// True for a segment that can only name an entry of the folder it is in: not empty unless it is the last, which
    /// asks for the folder's page, never a dot segment, and holding no separator, drive mark, escape, or control character.
    /// </summary>
    private static bool Acceptable(string segment, bool last) =>
        segment switch
        {
            "" => last,
            "." or ".." => false,
            _ => !segment.Any(c => c is '\\' or '/' or ':' or '%' || char.IsControl(c)),
        };

    /// <summary>True when any entry along <paramref name="segments"/> below <paramref name="folder"/> is a link.</summary>
    private static bool PassesThroughLink(string folder, string[] segments)
    {
        string at = folder;
        foreach (string segment in segments)
        {
            at = Path.Combine(at, segment);
            if (File.GetAttributes(at).HasFlag(FileAttributes.ReparsePoint))
            {
                return true;
            }
        }

        return false;
    }
}
