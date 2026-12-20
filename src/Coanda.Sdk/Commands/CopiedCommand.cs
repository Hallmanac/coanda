using System.Diagnostics.CodeAnalysis;

namespace Coanda.Sdk.Commands;

/// <summary>
/// The rule for a <c>coa</c> command that a lever or a refusal gives a person to copy into a shell: each name placed
/// in it stands unquoted as a word of the command, so it may stand there only when it is a plain name that does not
/// start with a hyphen. A lever or refusal that has a name failing the rule gives no command and says why in
/// <see cref="Withheld"/>, naming the command by its verbs alone and never the name. The software module and the daemon
/// both give such commands, and the module references only the Sdk, so the rule is written here once and both read
/// it; the core, which references no other project, states the same rule in <c>Coanda.Core.CopiedCommandNames</c>,
/// and one test holds the two to the same answer.
/// </summary>
public static class CopiedCommand
{
    /// <summary>
    /// Whether <paramref name="name"/> may stand as a word of a copied command: not empty, only ASCII letters, digits,
    /// hyphens, and underscores, and not starting with a hyphen, which a command would read as an option.
    /// </summary>
    public static bool MayCarry([NotNullWhen(true)] string? name) =>
        !string.IsNullOrEmpty(name)
            && name[0] != '-'
            && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>Whether every one of <paramref name="names"/> may stand as a word of a copied command.</summary>
    public static bool MayCarryAll(params IEnumerable<string?> names) => names.All(MayCarry);

    /// <summary>
    /// The fixed sentence that stands in place of the command named by <paramref name="verbs"/> (for example
    /// <c>coa project module set</c>) when a name it would carry fails <see cref="MayCarry"/>.
    /// </summary>
    public static string Withheld(string verbs) =>
        $"No {verbs} command is given, because a name it would carry is not a plain name ({PlainName}).";

    /// <summary>What a plain name is, in the words every withheld command's sentence uses.</summary>
    public const string PlainName = "letters, digits, hyphens, and underscores, not starting with a hyphen";
}
