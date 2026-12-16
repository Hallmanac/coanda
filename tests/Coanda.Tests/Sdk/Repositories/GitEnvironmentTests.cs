using System.Globalization;
using Coanda.Sdk.Commands;
using Coanda.Sdk.Repositories;

namespace Coanda.Tests.Sdk.Repositories;

/// <summary>
/// The variables every git command <see cref="Git.Against"/> and <see cref="Git.In"/> build is given, which
/// turn replacement objects off both through <c>GIT_NO_REPLACE_OBJECTS</c> and through the
/// <c>core.useReplaceRefs</c> setting given by <c>GIT_CONFIG_COUNT</c>, turn grafts off through
/// <c>GIT_GRAFT_FILE</c>, and keep the settings the daemon's own process gives git ahead of Coanda's own.
/// </summary>
public sealed class GitEnvironmentTests
{
    public static TheoryData<string> Builders => ["against", "in"];

    [Theory]
    [MemberData(nameof(Builders))]
    public void A_built_command_turns_replacement_objects_and_grafts_off(string builder)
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
    }

    [Fact]
    public void Settings_the_process_gives_git_come_first_and_Coandas_own_follow_them()
    {
        var process = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["GIT_CONFIG_COUNT"] = "2",
            ["GIT_CONFIG_KEY_0"] = "http.proxy",
            ["GIT_CONFIG_VALUE_0"] = "http://proxy.example:3128",
            ["GIT_CONFIG_KEY_1"] = "core.useReplaceRefs",
            ["GIT_CONFIG_VALUE_1"] = "true",
        };

        IReadOnlyDictionary<string, string> environment = Git.EnvironmentFrom(process.GetValueOrDefault);

        Assert.Equal(
            [
                KeyValuePair.Create("http.proxy", "http://proxy.example:3128"),
                KeyValuePair.Create("core.useReplaceRefs", "true"),
                .. Git.Settings.Select(s => KeyValuePair.Create(s.Key, s.Value)),
            ],
            Settings(environment));
        Assert.Equal("false", Settings(environment).Last(s => s.Key == "core.useReplaceRefs").Value);
    }

    public static TheoryData<string?, string?, string?> Unusable => new()
    {
        { null, null, null },
        { "two", "http.proxy", "x" },
        { "-1", "http.proxy", "x" },
        { "1", null, "x" },
        { "1", "", "x" },
        { "1", "http.proxy", null },
    };

    [Theory]
    [MemberData(nameof(Unusable))]
    public void A_process_count_git_would_refuse_carries_none_of_the_process_settings(string? count, string? key, string? value)
    {
        var process = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["GIT_CONFIG_COUNT"] = count,
            ["GIT_CONFIG_KEY_0"] = key,
            ["GIT_CONFIG_VALUE_0"] = value,
        };

        IReadOnlyDictionary<string, string> environment = Git.EnvironmentFrom(n => process.GetValueOrDefault(n));

        Assert.Equal([.. Git.Settings.Select(s => KeyValuePair.Create(s.Key, s.Value))], Settings(environment));
    }

    /// <summary>The settings an environment gives git through <c>GIT_CONFIG_COUNT</c>, in order.</summary>
    private static IReadOnlyList<KeyValuePair<string, string>> Settings(IReadOnlyDictionary<string, string> environment)
    {
        int count = int.Parse(environment["GIT_CONFIG_COUNT"], CultureInfo.InvariantCulture);
        return [.. Enumerable.Range(0, count).Select(i => KeyValuePair.Create(environment[$"GIT_CONFIG_KEY_{i}"], environment[$"GIT_CONFIG_VALUE_{i}"]))];
    }
}
