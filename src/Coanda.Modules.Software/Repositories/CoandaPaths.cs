using System.Globalization;
using System.Text;

namespace Coanda.Modules.Software.Repositories;

/// <summary>
/// How a refusal over a commit that tracks <c>.coanda</c> lists the paths it tracks there. The paths are
/// chosen by whoever wrote the commit, and the refusal becomes a pause reason, which is replicated, so it
/// states how many there are and lists at most <see cref="MostListed"/>, each held to one line and cut
/// at <see cref="LongestListed"/> UTF-16 code units.
/// </summary>
internal static class CoandaPaths
{
    /// <summary>How many paths a refusal lists at most.</summary>
    public const int MostListed = 5;

    /// <summary>How many UTF-16 code units of a listed path are kept at most, the cut mark aside.</summary>
    public const int LongestListed = 120;

    /// <summary>What stands in a listed path for each character that would break its line: U+FFFD, the replacement character.</summary>
    public const char Replacement = (char)0xFFFD;

    /// <summary>What follows a listed path that was cut: U+2026, the horizontal ellipsis.</summary>
    public const char CutMark = (char)0x2026;

    /// <summary>
    /// States how many of <paramref name="paths"/> there are and lists the first <see cref="MostListed"/>,
    /// each as <see cref="OneLine"/> gives it, separated by commas.
    /// </summary>
    public static string Listing(IReadOnlyList<string> paths)
    {
        string counted = paths.Count == 1
            ? "1 path"
            : $"{paths.Count.ToString(CultureInfo.InvariantCulture)} paths";
        string listed = string.Join(", ", paths.Take(MostListed).Select(OneLine));
        return paths.Count > MostListed
            ? $"It tracks {counted} there, of which the first {MostListed.ToString(CultureInfo.InvariantCulture)} are: {listed}."
            : $"It tracks {counted} there: {listed}.";
    }

    /// <summary>
    /// <paramref name="path"/> on one line: every character of Unicode category Cc, and every U+2028 and
    /// U+2029, replaced by <see cref="Replacement"/>, and the result, when it is longer than
    /// <see cref="LongestListed"/> code units, cut to that many, or to one fewer when the last kept would
    /// be the first half of a surrogate pair, with <see cref="CutMark"/> after it.
    /// </summary>
    public static string OneLine(string path)
    {
        var line = new StringBuilder(path.Length);
        foreach (char c in path)
        {
            line.Append(Breaks(c) ? Replacement : c);
        }

        if (line.Length <= LongestListed)
        {
            return line.ToString();
        }

        int kept = char.IsHighSurrogate(line[LongestListed - 1])
            ? LongestListed - 1
            : LongestListed;
        return line.ToString(0, kept) + CutMark;
    }

    private static bool Breaks(char c) =>
        char.GetUnicodeCategory(c) == UnicodeCategory.Control || c is (char)0x2028 or (char)0x2029;
}
