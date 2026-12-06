using Coanda.Cli;
using Coanda.Core;
using Spectre.Console;

namespace Coanda.Tests.Cli;

/// <summary>
/// The one rule coa prints received text by: every character in U+0000 to U+001F and U+007F to U+009F
/// becomes a visible escape, except the line breaks and tabs the few multi-line places keep.
/// </summary>
public sealed class PrintableTests
{
    [Fact]
    public void Every_control_character_prints_as_a_backslash_u_and_four_uppercase_hexadecimal_digits()
    {
        Assert.Equal(@"\u001B[2J", Printable.Text("\u001B[2J"));
        Assert.Equal(@"a\u0000b\u0007c\u001Fd\u007Fe\u0080f\u009Bg", Printable.Text("a\0b\u0007c\u001Fd\u007Fe\u0080f\u009Bg"));
        Assert.Equal(@"one\u000Atwo\u0009three\u000D\u000Afour", Printable.Text("one\ntwo\tthree\r\nfour"));

        string all = new([.. Enumerable.Range(0, 0xA0).Select(code => (char)code)]);
        Assert.DoesNotContain(Printable.Text(all), IsControl);
    }

    [Fact]
    public void Text_with_no_control_character_is_returned_as_it_is()
    {
        const string plain = "A [bracketed] title, with a \\u001B already written out and   after the controls.";

        Assert.Same(plain, Printable.Text(plain));
        Assert.Same(plain, Printable.Lines(plain));
        Assert.Equal(string.Empty, Printable.Text(null));
    }

    [Fact]
    public void Lines_keeps_a_line_feed_a_tab_and_a_carriage_return_before_a_line_feed_and_escapes_the_rest()
    {
        Assert.Equal("one\ntwo\tthree\r\nfour", Printable.Lines("one\ntwo\tthree\r\nfour"));
        Assert.Equal(@"one\u000Dtwo\u001B[2J" + "\n" + @"\u000D", Printable.Lines("one\rtwo\u001B[2J\n\r"));
    }

    [Fact]
    public void Markup_escapes_square_brackets_after_the_control_characters()
    {
        Assert.Equal(@"[[x]] \u001B[[2J", Printable.Markup("[x] \u001B[2J"));
        Assert.Equal("[[x]]\n" + @"\u001B[[2J", Printable.MarkupLines("[x]\n\u001B[2J"));
    }

    [Fact]
    public void Interpolated_escapes_each_value_and_keeps_the_formats_own_markup_and_value_formats()
    {
        DateTimeOffset at = new(2026, 11, 20, 9, 10, 0, TimeSpan.Zero);
        string title = "[x]\u001B]0;owned\u0007";

        Assert.Equal(@"[red]Parcel [[x]]\u001B]]0;owned\u0007 at 2026-11-20[/]", Printable.Interpolated($"[red]Parcel {title} at {at:yyyy-MM-dd}[/]"));
    }

    [Fact]
    public void A_refusal_prints_on_one_line_and_only_the_daemon_start_report_keeps_its_line_breaks()
    {
        string refused = Written(console => Refusal.Write(console, new DomainException("Refused\n\u001B[2J here.")), out int refusedCode);

        Assert.Equal(2, refusedCode);
        Assert.Equal(@"Refused\u000A\u001B[2J here.", refused.TrimEnd());

        string newline = Environment.NewLine;
        string report = Written(
            console => Refusal.Write(console, new DaemonStartFailure($"The daemon exited before it was ready. It wrote:{newline}first\u001B[2J{newline}\tsecond\rthird")),
            out int reportCode);

        Assert.Equal(2, reportCode);
        string[] lines = report.TrimEnd().Split('\n');
        Assert.Equal(3, lines.Length);
        Assert.Equal(@"first\u001B[2J", lines[1].TrimEnd('\r'));
        Assert.Equal("\tsecond" + @"\u000Dthird", lines[2].TrimEnd('\r'));
        Assert.DoesNotContain(report, character => IsControl(character) && character is not '\n' and not '\r' and not '\t');
    }

    /// <summary>What <paramref name="write"/> prints to a console with no color and a width nothing here wraps at.</summary>
    internal static string Written(Func<IAnsiConsole, int> write, out int exitCode)
    {
        using var output = new StringWriter();
        IAnsiConsole console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(output),
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
        });
        console.Profile.Width = 1000;
        exitCode = write(console);
        return output.ToString();
    }

    internal static bool IsControl(char character) => character is <= '\u001F' or (>= '\u007F' and <= '\u009F');
}
