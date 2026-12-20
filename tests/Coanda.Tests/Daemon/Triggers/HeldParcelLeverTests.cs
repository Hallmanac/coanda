using Coanda.Core;
using Coanda.Daemon.Triggers;

namespace Coanda.Tests.Daemon.Triggers;

/// <summary>
/// A held parcel's lever gives the coa flow start command only when the flow name and the project name are both
/// plain names that do not start with a hyphen, since neither is quoted and a person copies the command into a shell; otherwise it gives no command,
/// names neither, and says why and how the parcel is released by hand.
/// </summary>
public sealed class HeldParcelLeverTests
{
    private const string NoCommand =
        "No coa flow start command is given, because the flow name or the project name is not a plain name (letters, digits, hyphens, and underscores, not starting with a hyphen). Release the parcel by starting its stage's flow by hand, or close the parcel.";

    private static readonly Guid Parcel = Guid.Parse("0199a1a2-0000-7000-8000-000000000001");

    public static TheoryData<string> NotPlain => ["build;rm -rf ~", "build now", "build\nnow", "-build"];

    private static HeldParcel Held(string flow) => new() { Id = Parcel, Stage = "build", Flow = flow };

    [Theory]
    [InlineData("build", "coanda")]
    [InlineData("Build-2_x", "my_project-1")]
    public void A_lever_whose_flow_and_project_names_are_plain_gives_the_command(string flow, string project)
    {
        Assert.Equal(
            $"Start flow '{flow}' on the parcel by hand (coa flow start {flow} --parcel {Ids.Short(Parcel)} --project {project}), or close the parcel.",
            Held(flow).Lever(project));
    }

    [Theory]
    [MemberData(nameof(NotPlain))]
    public void A_lever_whose_flow_name_is_not_plain_gives_no_command_and_names_neither(string flow)
    {
        string lever = Held(flow).Lever("coanda");

        Assert.Equal(NoCommand, lever);
        Assert.DoesNotContain(flow, lever, StringComparison.Ordinal);
        Assert.DoesNotContain("coanda", lever, StringComparison.Ordinal);
        Assert.DoesNotContain("--parcel", lever, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(NotPlain))]
    public void A_lever_whose_project_name_is_not_plain_gives_no_command_and_names_neither(string project)
    {
        string lever = Held("deploy").Lever(project);

        Assert.Equal(NoCommand, lever);
        Assert.DoesNotContain(project, lever, StringComparison.Ordinal);
        Assert.DoesNotContain("deploy", lever, StringComparison.Ordinal);
        Assert.DoesNotContain("--parcel", lever, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("a.b")]
    [InlineData("software/build")]
    public void A_name_a_shell_would_take_as_is_but_that_is_not_plain_still_gives_no_command(string name)
    {
        Assert.Equal(NoCommand, Held(name).Lever("coanda"));
        Assert.Equal(NoCommand, Held("deploy").Lever(name));
    }
}
