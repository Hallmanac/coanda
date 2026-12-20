namespace Coanda.Tests.Core;

/// <summary>
/// Agent answers nested to a chosen depth, counted as System.Text.Json counts it: the root object is
/// level 1, and every object or array below it adds one.
/// </summary>
internal static class NestedAnswers
{
    /// <summary>
    /// A <c>build</c> answer the shipped schema accepts apart from its depth: a valid <c>verdict</c> and
    /// <c>summary</c>, and a member <c>d</c> holding the nesting, made only of objects or only of arrays.
    /// </summary>
    public static string Build(int levels, bool arrays = false)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(levels, 2);
        int below = levels - 1;
        string nesting = arrays
            ? new string('[', below) + new string(']', below)
            : string.Concat(Enumerable.Repeat("{\"d\":", below - 1)) + "{}" + new string('}', below - 1);
        return $$"""{"verdict":"done","summary":"deep","d":{{nesting}}}""";
    }
}
