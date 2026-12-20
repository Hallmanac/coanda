using Coanda.Modules.Software;
using Coanda.Modules.Software.Steps;
using Coanda.Sdk.Commands;

namespace Coanda.Tests.Modules.Software.Steps;

/// <summary>
/// The software module's levers give a coa command only when every name placed in it is a plain name that does not
/// start with a hyphen. Otherwise each keeps its instruction and the resume, gives no command line, and ends with the
/// fixed sentence naming the command by its verbs alone; the prose that names the project in quotes stays.
/// </summary>
public sealed class WithheldCommandLeverTests
{
    private const string Step = "build";

    public static TheoryData<string> NotPlainProjects => ["my project", "a;b", "-x"];

    private static string Withheld(string verbs) =>
        $"No {verbs} command is given, because a name it would carry is not a plain name (letters, digits, hyphens, and underscores, not starting with a hyphen).";

    [Fact]
    public void Each_lever_gives_its_command_when_every_name_is_plain()
    {
        Assert.Equal(
            "Give the software module's setting 'build' a value in project 'coanda' (coa project module set coanda software build 'dotnet build'), then resume the flow run to perform step 'build' again.",
            Levers.SetSetting(Step, "coanda", SoftwareSettings.Build, "'dotnet build'", []));
        Assert.Equal(
            "Set the task's 'repos' field to the one repo it works in, which is one of 'api', 'web' (coa parcel set 0a1b2c3d repos --item <repo> --project coanda), then resume the flow run to perform step 'build' again.",
            Levers.NameRepo(Step, "coanda", "0a1b2c3d", ["api", "web"]));
        Assert.Equal(
            "Select one of this node's credential profiles that holds a GitHub token for the software module's setting 'credential-profile' in project 'coanda' (coa project module select-profile coanda software <profile>), then resume the flow run to perform step 'build' again.",
            Levers.SelectProfile(Step, "coanda", null));
    }

    [Theory]
    [MemberData(nameof(NotPlainProjects))]
    public void The_set_setting_lever_withholds_its_command_for_a_project_name_that_is_not_plain(string project)
    {
        string lever = Levers.SetSetting(Step, project, SoftwareSettings.Build, "'dotnet build'", []);

        Assert.Equal(
            $"Give the software module's setting 'build' a value in project '{project}', then resume the flow run to perform step 'build' again. {Withheld("coa project module set")}",
            lever);
        Assert.DoesNotContain("(coa", lever, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(NotPlainProjects))]
    public void The_name_repo_lever_withholds_its_command_for_a_project_name_that_is_not_plain(string project)
    {
        string lever = Levers.NameRepo(Step, project, "0a1b2c3d", ["api", "web"]);

        Assert.Equal(
            $"Set the task's 'repos' field to the one repo it works in, which is one of 'api', 'web', then resume the flow run to perform step 'build' again. {Withheld("coa parcel set")}",
            lever);
        Assert.DoesNotContain(project, lever, StringComparison.Ordinal);
        Assert.DoesNotContain("--item", lever, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(NotPlainProjects))]
    public void The_select_profile_lever_withholds_its_command_for_a_project_name_that_is_not_plain(string project)
    {
        Assert.Equal(
            $"Select one of this node's credential profiles that holds a GitHub token for the software module's setting 'credential-profile' in project '{project}', then resume the flow run to perform step 'build' again. {Withheld("coa project module select-profile")}",
            Levers.SelectProfile(Step, project, null));
        Assert.Equal(
            $"Put a GitHub token in /home/profiles/work/github-token, or select one of this node's credential profiles that holds a GitHub token for the software module's setting 'credential-profile' in project '{project}', then resume the flow run to perform step 'build' again. {Withheld("coa project module select-profile")}",
            Levers.SelectProfile(Step, project, "/home/profiles/work/github-token"));
    }

    [Fact]
    public void The_primary_branch_lever_gives_its_example_for_a_plain_repo_name()
    {
        Assert.Equal(
            "Give the software module's setting 'primary-branch' a value in project 'coanda' (coa project module set coanda software primary-branch '{\"api\":\"<branch>\"}'), then resume the flow run to perform step 'build' again.",
            Levers.SetSetting(Step, "coanda", SoftwareSettings.PrimaryBranch, StepTargets.PrimaryBranchExample("api"), ["api"]));
    }

    [Theory]
    [InlineData("api.v2")]
    [InlineData("it's")]
    public void The_primary_branch_lever_withholds_its_command_for_a_repo_name_that_is_not_plain(string repo)
    {
        string lever = Levers.SetSetting(Step, "coanda", SoftwareSettings.PrimaryBranch, StepTargets.PrimaryBranchExample(repo), [repo]);

        Assert.Equal(
            $"Give the software module's setting 'primary-branch' a value in project 'coanda', then resume the flow run to perform step 'build' again. {Withheld("coa project module set")}",
            lever);
        Assert.DoesNotContain(repo, lever, StringComparison.Ordinal);
    }

    [Fact]
    public void The_sentence_is_the_sdks()
    {
        Assert.Equal(CopiedCommand.Withheld("coa parcel set"), Withheld("coa parcel set"));
    }
}
