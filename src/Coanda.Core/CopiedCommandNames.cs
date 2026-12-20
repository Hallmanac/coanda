using System.Diagnostics.CodeAnalysis;
using Coanda.Core.Flows;

namespace Coanda.Core;

/// <summary>
/// The core's statement of the rule for a <c>coa</c> command a refusal gives a person to copy into a shell: a name may
/// stand unquoted as a word of the command only when it is a plain name (<see cref="Flow.IsPlainName"/>) that does not
/// start with a hyphen. The rule is written once in the Sdk (<c>Coanda.Sdk.Commands.CopiedCommand</c>), which the core
/// does not reference, so the core applies <see cref="Flow.IsPlainName"/> with the same hyphen test here, and one test
/// holds the two to the same answer.
/// </summary>
public static class CopiedCommandNames
{
    /// <summary>Whether <paramref name="name"/> may stand as a word of a copied command.</summary>
    public static bool MayCarry([NotNullWhen(true)] string? name) =>
        Flow.IsPlainName(name) && name[0] != '-';

    /// <summary>
    /// The fixed sentence that stands in place of the command named by <paramref name="verbs"/> when a name it would
    /// carry fails <see cref="MayCarry"/>, in the Sdk's words.
    /// </summary>
    public static string Withheld(string verbs) =>
        $"No {verbs} command is given, because a name it would carry is not a plain name (letters, digits, hyphens, and underscores, not starting with a hyphen).";
}
