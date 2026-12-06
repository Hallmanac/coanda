using Coanda.Core;
using Spectre.Console;

namespace Coanda.Cli;

/// <summary>
/// What the command app's exception handler prints. A refusal quotes text the daemon sent or recorded, so it
/// is printed in red with its control characters escaped; only the report of a daemon that exited before it
/// was ready keeps its line breaks, since it quotes the daemon's log and output across lines.
/// </summary>
internal static class Refusal
{
    /// <summary>Writes <paramref name="exception"/> to <paramref name="console"/> and returns the exit code it ends with.</summary>
    public static int Write(IAnsiConsole console, Exception exception)
    {
        switch (exception)
        {
            case DaemonStartFailure report:
                console.MarkupLine($"[red]{Printable.MarkupLines(report.Message)}[/]");
                return 2;
            case DomainException domain:
                console.MarkupLine($"[red]{Printable.Markup(domain.Message)}[/]");
                return 2;
            default:
                console.WriteException(exception, ExceptionFormats.ShortenEverything);
                return 1;
        }
    }
}
