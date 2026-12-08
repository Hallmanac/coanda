using System.Globalization;
using System.Text;

namespace Coanda.Cli;

/// <summary>
/// Text coa received from the daemon, or read from the daemon's log and output, made safe to print: every
/// character that draws nothing or acts as a control becomes a visible mark naming its code point, so recorded
/// text can never send a raw control character to the terminal, hide what a line says, or reorder what it shows.
/// The characters marked are the ones the portal's plain() marks (portal/src/plain.ts), listed in
/// <see cref="HiddenRanges"/>: every Default_Ignorable_Code_Point but U+200C, U+200D, U+FE0E, and U+FE0F, the
/// interlinear annotation characters, the line and paragraph separators, and the C0 and C1 controls but tab and
/// line feed. A character in the Basic Multilingual Plane becomes a backslash, the letter u, and its four uppercase
/// hexadecimal digits; one outside it, such as a tag character, becomes a backslash, an uppercase U, and the eight
/// digits of its whole code point, never two surrogate halves. Text holding none of them is returned as it is. A
/// backslash already in the text is not itself escaped.
/// </summary>
internal static class Printable
{
    /// <summary>
    /// The ranges of code points every form marks, first and last each included: the list HiddenRanges in
    /// portal/scripts/lint-rules.mjs names, written in numbers so that no raw character it guards against is ever
    /// written into this file. A test fails when the two lists differ.
    /// </summary>
    private static readonly (int First, int Last)[] HiddenRanges =
    [
        (0x0000, 0x0008),
        (0x000B, 0x001F),
        (0x007F, 0x009F),
        (0x00AD, 0x00AD),
        (0x034F, 0x034F),
        (0x061C, 0x061C),
        (0x115F, 0x1160),
        (0x17B4, 0x17B5),
        (0x180B, 0x180F),
        (0x200B, 0x200B),
        (0x200E, 0x200F),
        (0x2028, 0x202E),
        (0x2060, 0x206F),
        (0x3164, 0x3164),
        (0xFE00, 0xFE0D),
        (0xFEFF, 0xFEFF),
        (0xFFA0, 0xFFA0),
        (0xFFF0, 0xFFFB),
        (0x1BCA0, 0x1BCA3),
        (0x1D173, 0x1D17A),
        (0xE0000, 0xE0FFF),
    ];

    /// <summary><paramref name="text"/> with every hidden character marked, line breaks and tabs included, so it prints on one line.</summary>
    public static string Text(string? text) => Escape(text ?? string.Empty, keepLines: false);

    /// <summary>
    /// <paramref name="text"/> with every hidden character marked except a carriage return that comes immediately
    /// before a line feed, and with a line feed and a tab left as they are, for the few places that print text across lines.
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

    // The text is walked by code point, so a character outside the Basic Multilingual Plane is judged and marked
    // whole. A lone surrogate is no character plain() marks, and is carried over as it is.
    private static string Escape(string text, bool keepLines)
    {
        StringBuilder? escaped = null;
        int index = 0;
        while (index < text.Length)
        {
            int width = char.IsSurrogatePair(text, index) ? 2 : 1;
            int point = width == 2 ? char.ConvertToUtf32(text, index) : text[index];
            if (Marks(text, index, point, keepLines))
            {
                escaped ??= new StringBuilder(text.Length + 16).Append(text, 0, index);
                escaped.Append(Mark(point));
            }
            else
            {
                escaped?.Append(text, index, width);
            }

            index += width;
        }

        return escaped?.ToString() ?? text;
    }

    private static bool Marks(string text, int index, int point, bool keepLines) => point switch
    {
        '\t' or '\n' => !keepLines,
        '\r' when keepLines && index + 1 < text.Length && text[index + 1] == '\n' => false,
        _ => IsHidden(point),
    };

    private static bool IsHidden(int point)
    {
        foreach ((int first, int last) in HiddenRanges)
        {
            if (point >= first && point <= last)
            {
                return true;
            }
        }

        return false;
    }

    private static string Mark(int point) => point <= 0xFFFF
        ? string.Create(CultureInfo.InvariantCulture, $"\\u{point:X4}")
        : string.Create(CultureInfo.InvariantCulture, $"\\U{point:X8}");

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
