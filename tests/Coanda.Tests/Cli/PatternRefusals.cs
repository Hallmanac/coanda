using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Coanda.Core.Agents;

namespace Coanda.Tests.Cli;

/// <summary>
/// The code points an answer schema's pattern refuses, for a test that holds a pattern equal to
/// <see cref="PortalHiddenRanges.Points"/>.
/// </summary>
internal static partial class PatternRefusals
{
    /// <summary>
    /// The code points <paramref name="pattern"/> refuses, each code point outside the surrogate range tried alone as
    /// the answer validator applies the pattern: one answer, an array holding every such code point as a string of its
    /// own, checked by AnswerValidator against a schema whose items carry the pattern, reports each item it refuses.
    /// </summary>
    public static List<int> Of(string pattern)
    {
        int[] points = [.. PortalHiddenRanges.Scalars()];
        string items = JsonSerializer.Serialize(points.Select(char.ConvertFromUtf32));
        string schema = $$$"""{"type":"array","items":{"type":"string","pattern":{{{JsonSerializer.Serialize(pattern)}}}}}""";

        AnswerValidation validation = AnswerValidator.Validate(new AnswerSchema("probe", [], schema), items);

        return
        [
            .. validation.Failures
                .Select(failure => ItemPattern().Match(failure))
                .Where(match => match.Success && match.Groups["kind"].Value == "PatternMismatch")
                .Select(match => points[int.Parse(match.Groups["index"].Value, CultureInfo.InvariantCulture)])
                .Order(),
        ];
    }

    [GeneratedRegex(@"^(?<kind>\w+) at #/\[(?<index>\d+)\]$")]
    private static partial Regex ItemPattern();
}
