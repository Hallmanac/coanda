using Coanda.Core;
using Coanda.Sdk.Commands;

namespace Coanda.Tests.Sdk.Commands;

/// <summary>
/// The one rule for a name placed in a coa command a person copies: a plain name that does not start with a hyphen.
/// The Sdk states it for the software module and the daemon, and the core states it again by applying
/// <c>Flow.IsPlainName</c> with the hyphen test, so each case is asked of both.
/// </summary>
public sealed class CopiedCommandTests
{
    public static TheoryData<string, bool> Names => new()
    {
        { "coanda", true },
        { "my-project_2", true },
        { "", false },
        { "-x", false },
        { "my project", false },
        { "a;b", false },
        { "a$b", false },
        { "a`b", false },
        { "a'b", false },
        { "a\"b", false },
        { "a/b", false },
        { "a.b", false },
        { "caf\u00e9", false },
    };

    [Theory]
    [MemberData(nameof(Names))]
    public void The_sdk_and_the_core_give_each_name_the_same_answer(string name, bool expected)
    {
        Assert.Equal(expected, CopiedCommand.MayCarry(name));
        Assert.Equal(expected, CopiedCommandNames.MayCarry(name));
    }

    [Fact]
    public void The_sdk_and_the_core_say_why_a_command_is_withheld_in_the_same_words_naming_its_verbs()
    {
        const string Sentence =
            "No coa project add command is given, because a name it would carry is not a plain name (letters, digits, hyphens, and underscores, not starting with a hyphen).";

        Assert.Equal(Sentence, CopiedCommand.Withheld("coa project add"));
        Assert.Equal(Sentence, CopiedCommandNames.Withheld("coa project add"));
    }
}
