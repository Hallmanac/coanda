using System.Globalization;
using Coanda.Sdk.Commands;
using Coanda.Sdk.Repositories;

namespace Coanda.Tests.Sdk.Repositories;

/// <summary>
/// The variables every git command <see cref="Git.Against"/> and <see cref="Git.In"/> build is given, which
/// turn replacement objects off both through <c>GIT_NO_REPLACE_OBJECTS</c> and through the
/// <c>core.useReplaceRefs</c> setting given by <c>GIT_CONFIG_COUNT</c>, turn grafts off through
/// <c>GIT_GRAFT_FILE</c>, turn the commit-graph off through the <c>core.commitGraph</c> setting and
/// <c>GIT_TEST_COMMIT_GRAPH=0</c>, keep a gc or a fetch from trying to write one through the
/// <c>gc.writeCommitGraph</c> and <c>fetch.writeCommitGraph</c> settings, and give git Coanda's own settings
/// alone, from index 0.
/// </summary>
public sealed class GitEnvironmentTests
{
    public static TheoryData<string> Builders => ["against", "in"];

    [Theory]
    [MemberData(nameof(Builders))]
    public void A_built_command_turns_replacement_objects_grafts_and_the_commit_graph_off(string builder)
    {
        CommandLine command = builder switch
        {
            "against" => Git.Against(Path.Combine(Path.GetTempPath(), "clone.git"), "diff", "a", "b"),
            _ => Git.In(Path.GetTempPath(), "diff", "a", "b"),
        };

        Assert.Equal("1", command.Environment["GIT_NO_REPLACE_OBJECTS"]);
        Assert.Equal("/dev/null", command.Environment["GIT_GRAFT_FILE"]);
        IReadOnlyList<KeyValuePair<string, string>> settings = Settings(command.Environment);
        Assert.Equal("false", Assert.Single(settings, s => s.Key == "core.useReplaceRefs").Value);
        Assert.Equal("false", Assert.Single(settings, s => s.Key == "advice.graftFileDeprecated").Value);
        Assert.Equal("false", Assert.Single(settings, s => s.Key == "core.commitGraph").Value);
        Assert.Equal("false", Assert.Single(settings, s => s.Key == "gc.writeCommitGraph").Value);
        Assert.Equal("false", Assert.Single(settings, s => s.Key == "fetch.writeCommitGraph").Value);
        Assert.Equal("0", command.Environment["GIT_TEST_COMMIT_GRAPH"]);
    }

    [Fact]
    public void Coandas_own_settings_start_at_index_0_and_are_the_only_ones()
    {
        Assert.Equal("core.useReplaceRefs", Git.Environment["GIT_CONFIG_KEY_0"]);
        Assert.Equal("false", Git.Environment["GIT_CONFIG_VALUE_0"]);
        Assert.Equal([.. Git.Settings.Select(s => KeyValuePair.Create(s.Key, s.Value))], Settings(Git.Environment));
    }

    /// <summary>The settings an environment gives git through <c>GIT_CONFIG_COUNT</c>, in order.</summary>
    private static IReadOnlyList<KeyValuePair<string, string>> Settings(IReadOnlyDictionary<string, string> environment)
    {
        int count = int.Parse(environment["GIT_CONFIG_COUNT"], CultureInfo.InvariantCulture);
        return [.. Enumerable.Range(0, count).Select(i => KeyValuePair.Create(environment[$"GIT_CONFIG_KEY_{i}"], environment[$"GIT_CONFIG_VALUE_{i}"]))];
    }
}
