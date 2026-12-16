using System.Globalization;
using Coanda.Sdk.Commands;
using Coanda.Sdk.Repositories;

namespace Coanda.Tests.Sdk.Repositories;

/// <summary>
/// The variables every git command <see cref="Git.Against"/> and <see cref="Git.In"/> build is given, which
/// turn replacement objects off both through <c>GIT_NO_REPLACE_OBJECTS</c> and through the
/// <c>core.useReplaceRefs</c> setting given by <c>GIT_CONFIG_COUNT</c>.
/// </summary>
public sealed class GitEnvironmentTests
{
    public static TheoryData<string> Builders => ["against", "in"];

    [Theory]
    [MemberData(nameof(Builders))]
    public void A_built_command_turns_replacement_objects_off_through_the_variable_and_the_setting(string builder)
    {
        CommandLine command = builder switch
        {
            "against" => Git.Against(Path.Combine(Path.GetTempPath(), "clone.git"), "diff", "a", "b"),
            _ => Git.In(Path.GetTempPath(), "diff", "a", "b"),
        };

        Assert.Equal("1", command.Environment["GIT_NO_REPLACE_OBJECTS"]);
        Assert.Equal("false", Assert.Single(Settings(command), s => s.Key == "core.useReplaceRefs").Value);
    }

    /// <summary>The settings a command gives git through <c>GIT_CONFIG_COUNT</c>, in order.</summary>
    private static IReadOnlyList<KeyValuePair<string, string>> Settings(CommandLine command)
    {
        int count = int.Parse(command.Environment["GIT_CONFIG_COUNT"], CultureInfo.InvariantCulture);
        return [.. Enumerable.Range(0, count).Select(i => KeyValuePair.Create(command.Environment[$"GIT_CONFIG_KEY_{i}"], command.Environment[$"GIT_CONFIG_VALUE_{i}"]))];
    }
}
