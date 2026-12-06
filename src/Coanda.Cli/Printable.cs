using System.Globalization;
using System.Text;

namespace Coanda.Cli;

/// <summary>
/// Text coa received from the daemon, or read from the daemon's log and output, made safe to print: every
/// character in U+0000 to U+001F and U+007F to U+009F becomes a backslash, the letter u, and its four
/// uppercase hexadecimal digits, so recorded text can never send a raw control character to the terminal.
/// Text holding none of them is returned as it is. A backslash already in the text is not itself escaped.
/// </summary>
internal static class Printable
{
    /// <summary><paramref name="text"/> with every control character escaped, line breaks and tabs included, so it prints on one line.</summary>
    public static string Text(string? text) => Escape(text ?? string.Empty, keepLines: false);

    /// <summary>
    /// <paramref name="text"/> with every control character escaped except a line feed, a tab, and a carriage
    /// return that comes immediately before a line feed, for the few places that print text across lines.
    /// </summary>
    public static string Lines(string? text) => Escape(text ?? string.Empty, keepLines: true);

    /// <summary><see cref="Text"/>, then escaped as markup, for a table cell or a markup line.</summary>
    public static string Markup(string? text) => Spectre.Console.Markup.Escape(Text(text));

    /// <summary><see cref="Lines"/>, then escaped as markup.</summary>
    public static string MarkupLines(string? text) => Spectre.Console.Markup.Escape(Lines(text));

    /// <summary>
    /// The markup <paramref name="value"/> describes, with each value placed in it escaped by <see cref="Markup"/>
    /// after it is formatted, so the format's own markup applies and a value's text prints as itself.
    /// </summary>
    public static string Interpolated(FormattableString value) =>
        string.Format(MarkupFormatter.Instance, value.Format, value.GetArguments());

    private static string Escape(string text, bool keepLines)
    {
        int first = FirstEscaped(text, keepLines);
        if (first < 0)
        {
            return text;
        }

        var escaped = new StringBuilder(text.Length + 16);
        escaped.Append(text, 0, first);
        for (int index = first; index < text.Length; index++)
        {
            char character = text[index];
            if (Escapes(text, index, keepLines))
            {
                escaped.Append(CultureInfo.InvariantCulture, $"\\u{(int)character:X4}");
            }
            else
            {
                escaped.Append(character);
            }
        }

        return escaped.ToString();
    }

    private static int FirstEscaped(string text, bool keepLines)
    {
        for (int index = 0; index < text.Length; index++)
        {
            if (Escapes(text, index, keepLines))
            {
                return index;
            }
        }

        return -1;
    }

    private static bool Escapes(string text, int index, bool keepLines) => text[index] switch
    {
        '\n' or '\t' when keepLines => false,
        '\r' when keepLines && index + 1 < text.Length && text[index + 1] == '\n' => false,
        <= '\u001F' or (>= '\u007F' and <= '\u009F') => true,
        _ => false,
    };

    /// <summary>Formats each value as it would be formatted in the current culture, then escapes it.</summary>
    private sealed class MarkupFormatter : IFormatProvider, ICustomFormatter
    {
        public static readonly MarkupFormatter Instance = new();

        public object? GetFormat(Type? formatType) => formatType == typeof(ICustomFormatter) ? this : null;

        public string Format(string? format, object? arg, IFormatProvider? formatProvider) =>
            Markup(arg switch
            {
                IFormattable formattable => formattable.ToString(format, CultureInfo.CurrentCulture),
                _ => arg?.ToString(),
            });
    }
}
