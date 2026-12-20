using Coanda.Daemon.Definitions;
using Coanda.Daemon.FlowRuns;
using Coanda.Daemon.SystemSteps;

namespace Coanda.Tests.Daemon.FlowRuns;

/// <summary>
/// The daemon's levers that give a coa command (an unconfigured module's settings, a module switched off, and an agent
/// overlay set against another vendor) give it only when every name placed in it is a plain name that does not start
/// with a hyphen; otherwise they keep the instruction and the resume and end with the fixed sentence naming the command
/// by its verbs alone.
/// </summary>
public sealed class WithheldCommandLeverTests
{
    public static TheoryData<string> NotPlainProjects => ["my project", "a;b", "-x"];

    private static string Withheld(string verbs) =>
        $"No {verbs} command is given, because a name it would carry is not a plain name (letters, digits, hyphens, and underscores, not starting with a hyphen).";

    [Fact]
    public void An_unconfigured_modules_lever_gives_each_command_when_every_name_is_plain()
    {
        Assert.Equal(
            "Set module 'notify''s setting 'channel' in project 'coanda' (coa project module set coanda notify channel <value>); select one of this node's credential profiles for module 'notify''s setting 'credential-profile' in project 'coanda' (coa project module select-profile coanda notify <profile>), then resume the flow run to perform step 'ping' again.",
            FlowSystemSteps.UnconfiguredLever("coanda", "notify", "ping", ["channel", "credential-profile"]));
    }

    [Theory]
    [MemberData(nameof(NotPlainProjects))]
    public void An_unconfigured_modules_lever_withholds_every_command_for_a_project_name_that_is_not_plain(string project)
    {
        string lever = FlowSystemSteps.UnconfiguredLever(project, "notify", "ping", ["channel", "credential-profile"]);

        Assert.Equal(
            $"Set module 'notify''s setting 'channel' in project '{project}'; select one of this node's credential profiles for module 'notify''s setting 'credential-profile' in project '{project}', then resume the flow run to perform step 'ping' again. {Withheld("coa project module set")} {Withheld("coa project module select-profile")}",
            lever);
        Assert.DoesNotContain("(coa", lever, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unconfigured_modules_lever_withholds_only_the_command_of_a_setting_whose_name_starts_with_a_hyphen()
    {
        string lever = FlowSystemSteps.UnconfiguredLever("coanda", "notify", "ping", ["-channel", "region"]);

        Assert.Equal(
            $"Set module 'notify''s setting '-channel' in project 'coanda'; set module 'notify''s setting 'region' in project 'coanda' (coa project module set coanda notify region <value>), then resume the flow run to perform step 'ping' again. {Withheld("coa project module set")}",
            lever);
        Assert.DoesNotContain("notify -channel", lever, StringComparison.Ordinal);
    }

    [Fact]
    public void The_module_switched_off_lever_gives_its_command_when_every_name_is_plain()
    {
        Assert.Equal(
            "Switch module 'evals' on for the project (coa project module on coanda evals), then resume the flow run to perform step 'judge' again.",
            FlowRunLevers.ModuleSwitchedOff("coanda", "evals", "judge"));
    }

    [Theory]
    [MemberData(nameof(NotPlainProjects))]
    public void The_module_switched_off_lever_withholds_its_command_for_a_project_name_that_is_not_plain(string project)
    {
        string lever = FlowRunLevers.ModuleSwitchedOff(project, "evals", "judge");

        Assert.Equal(
            $"Switch module 'evals' on for the project, then resume the flow run to perform step 'judge' again. {Withheld("coa project module on")}",
            lever);
        Assert.DoesNotContain(project, lever, StringComparison.Ordinal);
    }

    [Fact]
    public void The_overlay_lever_gives_both_commands_when_every_name_is_plain()
    {
        Assert.Equal(
            "Set this node's overlay of the agent again or clear it (coa agent overlay set builder --model <model> --effort <effort> --project coanda, or coa agent overlay clear builder --project coanda), then resume the flow run to perform step 'build' again.",
            FlowRunLevers.OverlayVendorChanged("build", AgentOverlayService.Commands("coanda", "builder")));
    }

    [Theory]
    [MemberData(nameof(NotPlainProjects))]
    public void The_overlay_lever_withholds_both_commands_for_a_project_name_that_is_not_plain(string project)
    {
        string lever = FlowRunLevers.OverlayVendorChanged("build", AgentOverlayService.Commands(project, "builder"));

        Assert.Equal(
            $"Set this node's overlay of the agent again or clear it, then resume the flow run to perform step 'build' again. {Withheld("coa agent overlay set or coa agent overlay clear")}",
            lever);
        Assert.DoesNotContain(project, lever, StringComparison.Ordinal);
        Assert.DoesNotContain("builder", lever, StringComparison.Ordinal);
    }

    [Fact]
    public void The_overlay_lever_withholds_both_commands_for_an_agent_name_that_starts_with_a_hyphen()
    {
        Assert.Null(AgentOverlayService.Commands("coanda", "-builder"));
        Assert.Equal(
            $"Set this node's overlay of the agent again or clear it, then resume the flow run to perform step 'build' again. {Withheld("coa agent overlay set or coa agent overlay clear")}",
            FlowRunLevers.OverlayVendorChanged("build", AgentOverlayService.Commands("coanda", "-builder")));
    }
}
