using System.Globalization;
using Coanda.Daemon.Api.Endpoints;

namespace Coanda.Cli.Commands;

/// <summary>
/// What <c>coa window attach</c> and <c>coa window show</c> print, as plain text built from the daemon's
/// views alone, which carry neither the window's inbox address nor its token. Every line has its control
/// characters escaped, so a delivery's recorded failure cannot drive the terminal.
/// </summary>
internal static class WindowRendering
{
    /// <summary>Why an attach run outside a window is refused.</summary>
    public const string NotInsideAWindow =
        "coa window attach must be run from inside the window: this process's environment names no inbox of a live session the claude-code executor can send to, so nothing was attached.";

    /// <summary>What an attach prints: the window attached, and the one it replaced, if any.</summary>
    public static IReadOnlyList<string> Attached(WindowAttachedView attached) =>
        attached.ReplacedAttachedAt is { } replaced
            ? [
                $"This session is now the window of project '{Printable.Text(attached.Project)}', attached at {Time(attached.AttachedAt)}.",
                $"It replaces the window attached at {Time(replaced)}.",
            ]
            : [$"This session is now the window of project '{Printable.Text(attached.Project)}', attached at {Time(attached.AttachedAt)}."];

    /// <summary>What a show prints: whether a window is attached and since when, and its latest delivery and failure.</summary>
    public static IReadOnlyList<string> Shown(WindowView window)
    {
        if (window.AttachedAt is not { } attachedAt)
        {
            return [$"No window is attached to project '{Printable.Text(window.Project)}'."];
        }

        string delivered = window.LastDeliveredAt is { } deliveredAt
            ? $"Last delivered: {Time(deliveredAt)}."
            : "Nothing has been delivered to it yet.";
        string failed = window.LastFailedAt is { } failedAt
            ? $"Last failed delivery: {Time(failedAt)}: {Printable.Text(window.LastFailure)}"
            : "No delivery to it has failed.";
        return
        [
            $"A window has been attached to project '{Printable.Text(window.Project)}' since {Time(attachedAt)}.",
            delivered,
            failed,
        ];
    }

    /// <summary>A time as a person reads it, in the local time zone.</summary>
    public static string Time(DateTimeOffset time) =>
        time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
}
