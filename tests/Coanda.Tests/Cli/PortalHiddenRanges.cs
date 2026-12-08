using System.Globalization;
using System.Text.RegularExpressions;
using Coanda.Tests.Sdk;

namespace Coanda.Tests.Cli;

/// <summary>
/// The code points the portal's plain() marks, read from <c>HiddenRanges</c> in portal/scripts/lint-rules.mjs, the
/// list in numbers that the portal's own test holds equal to plain(). A dotnet test that holds another list to it
/// fails when either list changes alone.
/// </summary>
internal static partial class PortalHiddenRanges
{
    /// <summary>The highest code point there is.</summary>
    public const int LastCodePoint = 0x10FFFF;

    private static readonly Lazy<IReadOnlySet<int>> Read = new(ReadPoints);

    /// <summary>Every code point HiddenRanges names.</summary>
    public static IReadOnlySet<int> Points => Read.Value;

    /// <summary>Every code point outside the surrogate range, each of which can stand alone in a string.</summary>
    public static IEnumerable<int> Scalars() =>
        Enumerable.Range(0, LastCodePoint + 1).Where(point => point is < 0xD800 or > 0xDFFF);

    private static HashSet<int> ReadPoints()
    {
        string rules = File.ReadAllText(RepositoryFiles.PathOf("portal/scripts/lint-rules.mjs"));
        Match list = ListPattern().Match(rules);
        Assert.True(list.Success, "portal/scripts/lint-rules.mjs holds no HiddenRanges list.");

        MatchCollection ranges = RangePattern().Matches(list.Groups["body"].Value);
        Assert.NotEmpty(ranges);
        return
        [
            .. ranges.SelectMany(range =>
            {
                int first = int.Parse(range.Groups["first"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                int last = int.Parse(range.Groups["last"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                return Enumerable.Range(first, last - first + 1);
            }),
        ];
    }

    [GeneratedRegex(@"const HiddenRanges = \[(?<body>.*?)\];", RegexOptions.Singleline)]
    private static partial Regex ListPattern();

    [GeneratedRegex(@"\[\s*0x(?<first>[0-9a-fA-F]+)\s*,\s*0x(?<last>[0-9a-fA-F]+)\s*\]")]
    private static partial Regex RangePattern();
}
