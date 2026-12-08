using System.Text.Json;
using Coanda.Core.Flows;
using Coanda.Daemon.Modules;
using Coanda.Modules.Software;
using Coanda.Sdk.Contract;
using Coanda.Tests.Sdk.Contract;
using Microsoft.Extensions.DependencyInjection;
using NJsonSchema;

namespace Coanda.Tests.Modules.Software;

/// <summary>
/// The software module's describe answer: a document the describe schema accepts, listing the seven
/// steps, each with an argument schema and a result schema, and the module's settings schema, whose
/// step names are the ones the shipped build, merge, rebase, and discovery flows name and whose argument
/// schemas accept the arguments those flows give.
/// </summary>
public sealed class SoftwareDescribeTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task The_describe_answer_meets_the_describe_schema()
    {
        await using SoftwareNode node = await SoftwareNode.StartAsync();
        DescribeAnswer answer = HostedAnswer(node);

        string written = JsonSerializer.Serialize(answer, ModuleJson.Options);

        Assert.Empty(ModuleSchemas.Load("describe.schema.json").Validate(written));
    }

    [Fact]
    public void The_answer_lists_exactly_the_base_moved_and_review_requested_event_kinds_and_only_the_review_requests_two_facts_are_watchable()
    {
        IReadOnlyList<EventKindDescription> kinds = SoftwareDescribe.Answer.EventKinds;

        Assert.Equal(
            [("software/base-moved", ""), ("software/review-requested", "requester-listed head-in-repo")],
            kinds.Select(k => (k.Kind, string.Join(' ', k.WatchableFields))));
    }

    [Fact]
    public void The_written_describe_answer_carries_no_member_for_where_the_feed_starts()
    {
        string written = JsonSerializer.Serialize(SoftwareDescribe.Answer, ModuleJson.Options);

        using JsonDocument document = JsonDocument.Parse(written);
        Assert.False(document.RootElement.TryGetProperty("feedFrom", out _));
        Assert.Null(SoftwareDescribe.Answer.FeedFrom);
    }

    [Fact]
    public void The_answer_lists_the_eight_steps_each_with_an_argument_and_a_result_schema_and_the_settings_schema()
    {
        DescribeAnswer answer = SoftwareDescribe.Answer;

        Assert.Equal(
            ["software/worktree", "software/gates", "software/review-diff", "software/open-pr", "software/gated-merge", "software/rebase", "software/checkout", "software/pull-request-diff"],
            answer.Steps.Select(s => s.Name));
        Assert.All(answer.Steps, step =>
        {
            Assert.Equal(JsonValueKind.Object, step.ArgumentSchema.ValueKind);
            Assert.Equal(JsonValueKind.Object, step.ResultSchema.ValueKind);
        });
        Assert.Same(SoftwareDescribe.Settings, answer.SettingsSchema);
        Assert.Equal(["primary-branch", "build", "test", "required-checks", "review-requesters"], answer.SettingsSchema.Replicated.Select(s => s.Name));
        Assert.Equal(new CredentialProfileSetting(Required: true, DefaultsToNodeIdentity: true), answer.SettingsSchema.CredentialProfile);
    }

    [Fact]
    public async Task The_shipped_build_merge_rebase_discovery_and_review_on_assignment_flows_name_the_software_steps_as_describe_does_and_give_each_arguments_its_schema_accepts()
    {
        Dictionary<string, StepDescription> described = SoftwareDescribe.Answer.Steps.ToDictionary(s => s.Name, StringComparer.Ordinal);
        FlowStep[] software = [.. new[] { SoftwareFlows.Build, SoftwareFlows.Merge, SoftwareFlows.Rebase, SoftwareFlows.Discovery, SoftwareFlows.ReviewOnAssignment }
            .SelectMany(f => f.Steps)
            .Where(s => s.SystemStep is { } name && !CoreSystemSteps.All.Contains(name))];

        Assert.NotEmpty(software);
        // the review-on-assignment flow is the one that names the pull request diff step
        Assert.Equivalent(SoftwareSteps.All, software.Select(s => s.SystemStep).Distinct());
        foreach (FlowStep step in software)
        {
            StepDescription description = described[step.SystemStep ?? string.Empty];
            JsonSchema schema = await JsonSchema.FromJsonAsync(description.ArgumentSchema.GetRawText(), None);
            string arguments = JsonSerializer.Serialize(step.Arguments);

            Assert.Equal("{}", arguments);
            Assert.Empty(schema.Validate(arguments));
        }
    }

    [Fact]
    public async Task An_argument_a_step_does_not_take_is_refused_by_its_argument_schema()
    {
        JsonSchema schema = await JsonSchema.FromJsonAsync(SoftwareDescribe.NoArguments.GetRawText(), None);

        Assert.NotEmpty(schema.Validate("""{ "stage": "review" }"""));
    }

    [Theory]
    [InlineData("""{ "verdict": "done", "systemStep": "software/checkout", "head": "abc" }""", true)]
    [InlineData("""{ "verdict": "done", "systemStep": "software/checkout" }""", false)]
    [InlineData("""{ "verdict": "done", "systemStep": "software/checkout", "head": "abc", "branch": "main" }""", false)]
    [InlineData("""{ "verdict": "failed", "systemStep": "software/checkout", "head": "abc" }""", false)]
    [InlineData("""{ "verdict": "done", "systemStep": "software/checkout", "reason": "project 'p' has 0 repos" }""", true)]
    [InlineData("""{ "verdict": "done", "systemStep": "software/checkout", "head": "abc", "reason": "both" }""", false)]
    [InlineData("""{ "verdict": "done", "systemStep": "software/checkout", "heads": { "api": "abc", "web": "def" } }""", true)]
    [InlineData("""{ "verdict": "done", "systemStep": "software/checkout", "heads": { "api": "abc" } }""", false)]
    [InlineData("""{ "verdict": "done", "systemStep": "software/checkout", "heads": { "api": "abc", "web": "" } }""", false)]
    [InlineData("""{ "verdict": "done", "systemStep": "software/checkout", "heads": { "api": "abc", "web": 7 } }""", false)]
    [InlineData("""{ "verdict": "done", "systemStep": "software/checkout", "heads": { "api": "abc", "web": "def" }, "head": "abc" }""", false)]
    public async Task The_checkout_result_names_the_commit_it_checked_out_or_each_repos_commit_and_no_branch_or_the_reason_it_made_none(string result, bool accepted)
    {
        StepDescription described = SoftwareDescribe.Answer.Steps.Single(s => s.Name == SoftwareSteps.Checkout);
        JsonSchema schema = await JsonSchema.FromJsonAsync(described.ResultSchema.GetRawText(), None);

        Assert.Equal(accepted, schema.Validate(result).Count == 0);
    }

    [Theory]
    [InlineData("""{ "verdict": "done", "systemStep": "software/pull-request-diff", "pull-request": 7, "head": "abc", "base": "def" }""", true)]
    [InlineData("""{ "verdict": "done", "systemStep": "software/pull-request-diff", "pull-request": "7", "head": "abc", "base": "def" }""", false)]
    [InlineData("""{ "verdict": "done", "systemStep": "software/pull-request-diff", "pull-request": 0, "head": "abc", "base": "def" }""", false)]
    [InlineData("""{ "verdict": "done", "systemStep": "software/pull-request-diff", "head": "abc", "base": "def" }""", false)]
    [InlineData("""{ "verdict": "done", "systemStep": "software/pull-request-diff", "pull-request": 7, "head": "abc" }""", false)]
    [InlineData("""{ "verdict": "done", "systemStep": "software/pull-request-diff", "pull-request": 7, "head": "abc", "base": "def", "reason": "both" }""", false)]
    [InlineData("""{ "verdict": "failed", "systemStep": "software/pull-request-diff", "pull-request": 7, "head": "abc", "base": "def" }""", false)]
    public async Task The_pull_request_diff_result_names_the_pull_request_the_head_it_checked_out_and_the_base_it_diffed_from(string result, bool accepted)
    {
        StepDescription described = SoftwareDescribe.Answer.Steps.Single(s => s.Name == SoftwareSteps.PullRequestDiff);
        JsonSchema schema = await JsonSchema.FromJsonAsync(described.ResultSchema.GetRawText(), None);

        Assert.Equal(accepted, schema.Validate(result).Count == 0);
    }

    [Theory]
    [InlineData("""{ "verdict": "done", "systemStep": "software/review-diff", "base": "abc", "head": "def" }""", true)]
    [InlineData("""{ "verdict": "done", "systemStep": "software/review-diff", "reason": "Wrote no .coanda/review.diff: why." }""", true)]
    [InlineData("""{ "verdict": "done", "systemStep": "software/review-diff", "base": "abc", "head": "def", "reason": "both" }""", false)]
    [InlineData("""{ "verdict": "done", "systemStep": "software/review-diff", "base": "abc" }""", false)]
    [InlineData("""{ "verdict": "failed", "systemStep": "software/review-diff", "reason": "why" }""", false)]
    public async Task The_review_diff_result_names_the_commits_it_diffed_or_the_reason_it_wrote_none_and_never_both(string result, bool accepted)
    {
        StepDescription described = SoftwareDescribe.Answer.Steps.Single(s => s.Name == SoftwareSteps.ReviewDiff);
        JsonSchema schema = await JsonSchema.FromJsonAsync(described.ResultSchema.GetRawText(), None);

        Assert.Equal(accepted, schema.Validate(result).Count == 0);
    }

    /// <summary>What the module the daemon hosts answered to describe when the daemon started.</summary>
    private static DescribeAnswer HostedAnswer(SoftwareNode node) =>
        node.Services.GetRequiredService<HostedModules>().DescribeOf(SoftwareSteps.Module)
            ?? throw new InvalidOperationException("The daemon hosts no software module.");
}
