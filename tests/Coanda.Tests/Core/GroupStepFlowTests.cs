using Coanda.Core;
using Coanda.Core.Definitions;
using Coanda.Core.Flows;

namespace Coanda.Tests.Core;

/// <summary>
/// A group step as a flow declares it: its members are agent steps of the same flow that route nowhere of their own,
/// joined on one answer field, and every rule of a group is checked by the flow alone, without reading any agent.
/// </summary>
public sealed class GroupStepFlowTests
{
    private static readonly IReadOnlySet<string> Known = new HashSet<string> { "do-thing" };

    private static FlowTransition On(string field, string value, string target, int cap = 3) =>
        new() { Field = field, Value = FlowValue.Of(value), VisitCap = cap, Target = target };

    private static FlowStep Agent(string name, params FlowTransition[] transitions) =>
        new() { Name = name, Agent = $"{name}-agent", AnswerSchema = "review", Transitions = transitions };

    private static FlowStep Group(string name = "reviews", params string[] members) => new()
    {
        Name = name,
        Members = members.Length == 0 ? ["adversarial", "conformance"] : members,
        Join = "verdict",
        Transitions = [On("verdict", "clean", Flow.End), On("settled", "mixed", "fix"), On("verdict", "not-clean", "fix")],
    };

    /// <summary>A build, a group of two reviewers, and a fix that goes back to the group.</summary>
    internal static Flow Reviewed() => new()
    {
        Name = "reviewed",
        Accepts = ["task"],
        Outcome = "reviewed",
        Budget = 10m,
        SpawnCap = 8,
        Steps =
        [
            Agent("build", On("verdict", "done", "reviews")),
            Group(),
            Agent("adversarial"),
            Agent("conformance"),
            Agent("fix", On("verdict", "done", "reviews")),
        ],
    };

    private static Flow WithStep(string name, Func<FlowStep, FlowStep> change) =>
        Reviewed() with { Steps = [.. Reviewed().Steps.Select(step => step.Name == name ? change(step) : step)] };

    private static Flow WithGroup(Func<FlowStep, FlowStep> change) => WithStep("reviews", change);

    [Fact]
    public void A_group_whose_members_declare_no_transition_is_valid_and_reads_back_with_the_same_hash()
    {
        Flow flow = Reviewed();

        flow.Validate(Known);

        Flow read = Flow.FromJson(Flow.CanonicalJson(flow));
        Assert.Equal(["adversarial", "conformance"], read.Step("reviews")?.Members);
        Assert.Equal("verdict", read.Step("reviews")?.Join);
        Assert.True(read.Step("reviews")?.IsGroup);
        Assert.False(read.Step("adversarial")?.IsGroup);
        Assert.Equal(flow.Hash, read.Hash);
        // the members and the join field are part of the hash
        Assert.NotEqual(flow.Hash, WithGroup(group => group with { Join = "summary" }).Hash);
        Assert.NotEqual(flow.Hash, WithGroup(group => group with { Members = ["conformance", "adversarial"] }).Hash);
    }

    [Fact]
    public void A_step_that_is_no_group_writes_no_members_or_join_field()
    {
        Flow flow = Reviewed();

        string json = Flow.CanonicalJson(flow with { Steps = [flow.Steps[0]] });

        Assert.DoesNotContain("Members", json, StringComparison.Ordinal);
        Assert.DoesNotContain("Join", json, StringComparison.Ordinal);
    }

    [Fact]
    public void A_group_may_be_the_first_step_and_still_needs_a_transition_as_every_step_outside_a_group_does()
    {
        Flow first = Reviewed() with { Steps = [.. Reviewed().Steps.Skip(1)] };
        first.Validate(Known);

        DomainException group = Assert.Throws<DomainException>(() => WithGroup(g => g with { Transitions = [] }).Validate(Known));
        Assert.Equal("Step 'reviews' of flow 'reviewed' needs at least one transition.", group.Message);
        DomainException fix = Assert.Throws<DomainException>(() => WithStep("fix", f => f with { Transitions = [] }).Validate(Known));
        Assert.Equal("Step 'fix' of flow 'reviewed' needs at least one transition.", fix.Message);
    }

    public static TheoryData<string, Flow, string> Refusals => new()
    {
        { "no member", WithGroup(g => g with { Members = [] }), "Group step 'reviews' of flow 'reviewed' names no member" },
        { "a join field and no members", WithGroup(g => g with { Members = null }), "Group step 'reviews' of flow 'reviewed' names no member" },
        {
            "nine members",
            Reviewed() with
            {
                Steps = [Reviewed().Steps[0], Group("reviews", [.. Enumerable.Range(1, 9).Select(n => $"m{n}")]), .. Enumerable.Range(1, 9).Select(n => Agent($"m{n}"))],
            },
            "names 9 members; a group names at most 8."
        },
        { "no join field", WithGroup(g => g with { Join = null }), "joins on the answer field ''; a group's join field is a plain name" },
        { "a join field that is not plain", WithGroup(g => g with { Join = "verdict.value" }), "joins on the answer field 'verdict.value'" },
        { "a join field named settled", WithGroup(g => g with { Join = "settled" }), "joins on the answer field 'settled', which names the member of its joined result" },
        { "an agent", WithGroup(g => g with { Agent = "x" }), "declares an agent; a group declares only its name, its members, its join field, and its transitions." },
        { "an answer schema", WithGroup(g => g with { AnswerSchema = "review" }), "declares an answer schema;" },
        { "a system step", WithGroup(g => g with { SystemStep = "do-thing" }), "declares a system step;" },
        { "arguments", WithGroup(g => g with { Arguments = new Dictionary<string, System.Text.Json.JsonElement> { ["a"] = FlowValue.Of("b") } }), "declares arguments;" },
        { "fields", WithGroup(g => g with { Fields = ["objective"] }), "declares fields;" },
        { "sources", WithGroup(g => g with { Sources = [new FlowSource { Step = "build" }] }), "declares sources;" },
        { "a member that is no step", WithGroup(g => g with { Members = ["adversarial", "nowhere"] }), "names the member 'nowhere', which is not a step of the flow" },
        {
            "a member that is a system step",
            WithStep("conformance", _ => new FlowStep { Name = "conformance", SystemStep = "do-thing", Transitions = [On("verdict", "done", Flow.End)] }),
            "names the member 'conformance', which is not an agent step"
        },
        { "a member with transitions", WithStep("conformance", c => c with { Transitions = [On("verdict", "done", Flow.End)] }), "names the member 'conformance', which declares transitions" },
        { "a member a transition targets", WithStep("fix", f => f with { Transitions = [On("verdict", "done", "adversarial")] }), "names the member 'adversarial', which a transition of step 'fix' targets" },
        {
            "a member that is the first step",
            Reviewed() with { Steps = [Agent("adversarial"), .. Reviewed().Steps.Where(s => s.Name != "adversarial")] },
            "names the member 'adversarial', which is the flow's first step"
        },
        {
            "a member of two groups",
            Reviewed() with
            {
                Steps = [.. Reviewed().Steps, Group("again", "conformance") with { Transitions = [On("verdict", "clean", Flow.End)] }],
            },
            "names the member 'conformance', which group step 'again' names too; a member belongs to one group."
        },
        {
            "a member that is a group",
            Reviewed() with
            {
                Steps = [.. Reviewed().Steps.Select(s => s.Name == "reviews" ? Group("reviews", "adversarial", "inner") : s), Group("inner", "conformance")],
            },
            "names the member 'inner', which is itself a group; groups do not nest."
        },
        { "a member that is not a plain name", WithGroup(g => g with { Members = ["adversarial", "con formance"] }), "names the member 'con formance'; a member's name is plain" },
        {
            "two members that differ only by case",
            Reviewed() with { Steps = [.. Reviewed().Steps.Select(s => s.Name == "reviews" ? Group("reviews", "adversarial", "Adversarial") : s), Agent("Adversarial")] },
            "names the members 'adversarial' and 'Adversarial', which differ only by case"
        },
        { "a member named twice", WithGroup(g => g with { Members = ["adversarial", "adversarial"] }), "names the member 'adversarial' twice" },
        {
            "a member named settled",
            Reviewed() with { Steps = [.. Reviewed().Steps.Select(s => s.Name == "reviews" ? Group("reviews", "adversarial", "settled") : s), Agent("settled")] },
            "names the member 'settled', which its joined result gives to the word saying whether its members agreed"
        },
        {
            "a member named by the join field",
            Reviewed() with { Steps = [.. Reviewed().Steps.Select(s => s.Name == "reviews" ? Group("reviews", "adversarial", "verdict") : s), Agent("verdict")] },
            "names the member 'verdict', which its joined result gives to the shared value of its join field"
        },
        { "a member reading a sibling", WithStep("conformance", c => c with { Sources = [new FlowSource { Step = "adversarial" }] }), "which declares a step source naming 'adversarial', a sibling member" },
        { "a member reading its group", WithStep("conformance", c => c with { Sources = [new FlowSource { Step = "reviews" }] }), "which declares a step source naming 'reviews', its own group" },
        {
            "a member reading a sibling through its own flow's name",
            WithStep("conformance", c => c with { Sources = [new FlowSource { Flow = "reviewed", Step = "adversarial" }] }),
            "which declares a step source naming 'adversarial', a sibling member"
        },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public void A_group_breaking_a_rule_is_refused_naming_the_rule(string rule, Flow flow, string expected)
    {
        DomainException exception = Assert.Throws<DomainException>(() => flow.Validate(Known));

        Assert.True(exception.Message.Contains(expected, StringComparison.Ordinal), $"{rule}: {exception.Message}");
        // the flow alone says so, as a flow run entering the group asks it
        Assert.Equal(exception.Message, flow.GroupRefusal(flow.Steps.First(s => s.IsGroup).Name));
    }

    [Fact]
    public void A_member_may_read_a_step_outside_its_group_and_a_step_outside_may_read_a_member_and_the_group()
    {
        Flow flow = Reviewed() with
        {
            Steps =
            [
                .. Reviewed().Steps.Select(step => step.Name switch
                {
                    "conformance" => step with { Sources = [new FlowSource { Step = "build" }, new FlowSource { Flow = "other", Step = "adversarial" }] },
                    "fix" => step with { Sources = [new FlowSource { Step = "adversarial" }, new FlowSource { Step = "reviews" }] },
                    _ => step,
                }),
            ],
        };

        flow.Validate(Known);
        Assert.Null(flow.GroupRefusal("reviews"));
    }

    [Fact]
    public void A_flow_drafted_or_imported_as_a_module_definition_is_refused_by_the_same_group_rules()
    {
        Flow broken = WithStep("conformance", c => c with { Transitions = [On("verdict", "done", Flow.End)] });
        const string rule =
            "Group step 'reviews' of flow 'reviewed' names the member 'conformance', which declares transitions; a member routes nowhere, and its group's transitions route on the joined result.";

        DomainException drafted = Assert.Throws<DomainException>(() => DefinitionDecider.Draft(
            DefinitionKind.Flow, broken.Name, DefinitionScope.Project, "alpha", 0,
            Flow.CanonicalJson(broken), broken.Hash, null, "brian", DateTimeOffset.UnixEpoch, knownSystemSteps: Known));
        DomainException imported = Assert.Throws<DomainException>(() => DefinitionDecider.Import(
            ModuleDefinition.FromFlow(broken), "software", "0.1.0", [], "import", DateTimeOffset.UnixEpoch, knownSystemSteps: Known));

        Assert.Equal(rule, drafted.Message);
        Assert.Equal(rule, imported.Message);
    }
}
