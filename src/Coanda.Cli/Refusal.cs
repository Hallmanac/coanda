using Coanda.Core;
using Spectre.Console;

namespace Coanda.Cli;

/// <summary>
/// What the command app's exception handler prints. A refusal quotes text the daemon sent or recorded, so it
/// is printed in red with its control characters escaped; only the report of a daemon that exited before it
/// was ready keeps its line breaks, since it quotes the daemon's log and output across lines. All of it
/// goes to <see cref="Console"/>, standard error unless the daemon points it at its log, so a script
/// reading standard output, such as <c>coa parcel list --json</c>'s, never reads it there.
/// </summary>
internal static class Refusal
{
    /// <summary>
    /// The console the exception handler writes to: one on standard error until something sets
    /// another, as <c>coa daemon run --log-to-file</c> does so its refusals reach its output file and
    /// its log plainly.
    /// </summary>
    public static IAnsiConsole Console
    {
        get => console ??= AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(System.Console.Error) });
        set => console = value;
    }

    private static IAnsiConsole? console;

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
