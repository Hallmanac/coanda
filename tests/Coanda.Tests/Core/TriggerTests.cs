using Coanda.Core.Flows;
using Coanda.Core.Triggers;

namespace Coanda.Tests.Core;

public sealed class TriggerTests
{
    private static readonly Trigger Assigned = new("pr-assigned", new Dictionary<string, string> { ["assignee"] = "brian", ["repo"] = "coanda" });

    /// <summary>The id of the flow run whose end these tests read.</summary>
    private static readonly Guid Ended = Guid.Parse("0190a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a5b");

    private static TriggerEvent Event(string kind, params (string Name, string Value)[] fields) =>
        new(kind, fields.ToDictionary(f => f.Name, f => f.Value));

    [Fact]
    public void A_trigger_matches_an_event_of_its_kind_whose_fields_equal_every_filter()
    {
        Assert.True(Assigned.Matches(Event("pr-assigned", ("assignee", "brian"), ("repo", "coanda"), ("title", "Fix it"))));
    }

    [Fact]
    public void A_trigger_does_not_match_when_one_filter_value_differs()
    {
        Assert.False(Assigned.Matches(Event("pr-assigned", ("assignee", "someone-else"), ("repo", "coanda"))));
        Assert.False(Assigned.Matches(Event("pr-assigned", ("assignee", "Brian"), ("repo", "coanda"))), "equality is exact");
    }

    [Fact]
    public void A_trigger_does_not_match_when_the_event_lacks_a_filtered_field()
    {
        Assert.False(Assigned.Matches(Event("pr-assigned", ("assignee", "brian"))));
    }

    [Fact]
    public void A_trigger_does_not_match_an_event_of_another_kind()
    {
        Assert.False(Assigned.Matches(Event("pr-opened", ("assignee", "brian"), ("repo", "coanda"))));
    }

    [Fact]
    public void A_parcel_entry_reads_as_parcel_entered_with_its_type_and_stage_and_a_binding_is_that_trigger()
    {
        TriggerEvent entered = TriggerEvent.ParcelEntered("task", "build");
        Assert.Equal("parcel-entered", entered.Kind);
        Assert.Equivalent(new Dictionary<string, string> { ["type"] = "task", ["stage"] = "build" }, entered.Fields, strict: true);

        Trigger binding = Trigger.ForBinding(SoftwareTypes.Task, SoftwareTypes.Task.FlowBindings.Single(b => b.Stage == "build"));
        Assert.True(binding.Matches(entered));
        Assert.False(binding.Matches(TriggerEvent.ParcelEntered("task", "review")));
        Assert.False(binding.Matches(TriggerEvent.ParcelEntered("idea", "build")));
    }

    [Fact]
    public void A_follow_matches_a_flow_run_end_with_its_outcome_and_its_flow_when_it_names_one()
    {
        TriggerEvent ended = TriggerEvent.FlowRunEnded(Ended, "build", "pr-opened", "task", "Add the button");
        Assert.Equal("flow-run-ended", ended.Kind);
        Assert.Equivalent(
            new Dictionary<string, string> { ["flow-run"] = "0190a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a5b", ["flow"] = TriggerEvent.FlowKey("build"), ["outcome"] = "pr-opened", ["type"] = "task", ["title"] = "Add the button" },
            ended.Fields,
            strict: true);

        Assert.True(Trigger.ForFollow(new FlowFollow { Outcome = "pr-opened", Flow = "build", DepthCap = 1 }).Matches(ended));
        Assert.True(Trigger.ForFollow(new FlowFollow { Outcome = "pr-opened", DepthCap = 1 }).Matches(ended), "a follow naming no flow takes the outcome from any flow");
        Assert.False(Trigger.ForFollow(new FlowFollow { Outcome = "pr-opened", Flow = "discovery", DepthCap = 1 }).Matches(ended));
        Assert.False(Trigger.ForFollow(new FlowFollow { Outcome = "report-produced", DepthCap = 1 }).Matches(ended));
    }

    [Fact]
    public void A_follow_names_its_flow_in_any_spelling_as_flow_names_compare_without_case()
    {
        TriggerEvent ended = TriggerEvent.FlowRunEnded(Ended, "build", "pr-opened", "task", "Add the button");

        Assert.True(Trigger.ForFollow(new FlowFollow { Outcome = "pr-opened", Flow = "Build", DepthCap = 1 }).Matches(ended));
        Assert.True(Trigger.ForFollow(new FlowFollow { Outcome = "pr-opened", Flow = "build", DepthCap = 1 })
            .Matches(TriggerEvent.FlowRunEnded(Ended, "BUILD", "pr-opened", "task", "Add the button")));
        Assert.False(Trigger.ForFollow(new FlowFollow { Outcome = "PR-Opened", Flow = "build", DepthCap = 1 }).Matches(ended), "an outcome is a typed value and compares exactly");
    }

    [Fact]
    public void A_follow_never_matches_an_event_of_another_kind_carrying_the_same_fields()
    {
        Trigger follow = Trigger.ForFollow(new FlowFollow { Outcome = "pr-opened", DepthCap = 1 });

        Assert.False(follow.Matches(Event("pr-merged", ("flow", "build"), ("outcome", "pr-opened"), ("type", "task"))));
    }

    [Fact]
    public void A_trigger_definition_on_a_flow_run_end_matches_its_flow_without_regard_to_case_and_its_outcome_exactly()
    {
        TriggerDefinition triage = SampleTriggers.EvaluateBuild with { Filters = SampleTriggers.Filters(("flow", "triage"), ("outcome", "pr-opened")) };
        Trigger matcher = Trigger.ForDefinition(triage);

        Assert.True(matcher.Matches(TriggerEvent.FlowRunEnded(Ended, "Triage", "pr-opened", "task", "A title")));
        Assert.False(matcher.Matches(TriggerEvent.FlowRunEnded(Ended, "Triage", "PR-opened", "task", "A title")), "an outcome compares exactly");
        Assert.False(matcher.Matches(TriggerEvent.FlowRunEnded(Ended, "build", "pr-opened", "task", "A title")));
        // the stored filter is left as written
        Assert.Equal("triage", triage.Filters["flow"]);
    }

    [Fact]
    public void A_flow_run_end_carries_the_ended_flow_runs_full_id_lowercase_and_hyphenated()
    {
        var id = Guid.Parse("0190A1B2-C3D4-7E5F-8A9B-0C1D2E3F4A5B");

        string field = TriggerEvent.FlowRunEnded(id, "build", "pr-opened", "task", "A title").Fields["flow-run"];

        Assert.Equal("0190a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a5b", field);
        Assert.Matches("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$", field);
        Assert.Equal(id, Guid.Parse(field));
    }

    [Fact]
    public void A_trigger_definition_on_a_flow_run_end_naming_one_flow_run_matches_that_flow_runs_end_and_no_other()
    {
        var other = Guid.Parse("0190a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a5c");
        Trigger matcher = Trigger.ForDefinition(
            SampleTriggers.EvaluateBuild with { Filters = SampleTriggers.Filters(("flow", "build"), ("flow-run", TriggerEvent.FlowRunId(Ended))) });

        Assert.True(matcher.Matches(TriggerEvent.FlowRunEnded(Ended, "build", "pr-opened", "task", "A title")));
        Assert.False(matcher.Matches(TriggerEvent.FlowRunEnded(other, "build", "pr-opened", "task", "A title")));
    }

    [Fact]
    public void A_trigger_definition_on_attention_matches_its_flow_without_regard_to_case_and_every_other_field_exactly()
    {
        TriggerDefinition chase = SampleTriggers.EvaluateBuild with
        {
            EventKind = TriggerEvent.AttentionKind,
            Filters = SampleTriggers.Filters(("flow", "triage"), ("step", "draft")),
        };
        Trigger matcher = Trigger.ForDefinition(chase);

        Assert.True(matcher.Matches(TriggerEvent.Attention("Triage", "draft", "task", "A title")));
        Assert.False(matcher.Matches(TriggerEvent.Attention("Triage", "Draft", "task", "A title")), "a step compares exactly");
        Assert.False(matcher.Matches(TriggerEvent.FlowRunEnded(Ended, "Triage", "draft", "task", "A title")), "a flow run's end is another kind");
        Assert.Equal(["flow", "step", "title", "type"], TriggerEvent.Attention("Triage", "draft", "task", "A title").Fields.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_trigger_definition_on_a_flow_run_end_or_on_attention_matches_its_type_without_regard_to_case_and_leaves_the_events_type_as_spelled()
    {
        Trigger onEnd = Trigger.ForDefinition(SampleTriggers.EvaluateBuild with { Filters = SampleTriggers.Filters(("type", "Task")) });
        Trigger onAttention = Trigger.ForDefinition(
            SampleTriggers.EvaluateBuild with { EventKind = TriggerEvent.AttentionKind, Filters = SampleTriggers.Filters(("type", "Task")) });
        TriggerEvent ended = TriggerEvent.FlowRunEnded(Ended, "build", "pr-opened", "task", "A title");

        Assert.True(onEnd.Matches(ended));
        Assert.False(onEnd.Matches(TriggerEvent.FlowRunEnded(Ended, "build", "pr-opened", "tasks", "A title")));
        Assert.True(onAttention.Matches(TriggerEvent.Attention("build", "draft", "task", "A title")));
        Assert.Equal("task", ended.Fields["type"]);
    }

    [Fact]
    public void A_type_filter_on_an_external_event_compares_exactly_as_written()
    {
        Trigger matcher = Trigger.ForDefinition(SampleTriggers.IssueOpened with { Filters = SampleTriggers.Filters(("type", "Task")) });

        Assert.True(matcher.Matches(Event("tracker/issue-opened", ("type", "Task"))));
        Assert.False(matcher.Matches(Event("tracker/issue-opened", ("type", "task"))));
    }

    [Fact]
    public void A_trigger_definition_on_an_external_event_compares_every_filter_exactly_as_written()
    {
        TriggerDefinition opened = SampleTriggers.IssueOpened with { Filters = SampleTriggers.Filters(("flow", "Triage")) };
        Trigger matcher = Trigger.ForDefinition(opened);

        Assert.True(matcher.Matches(Event("tracker/issue-opened", ("flow", "Triage"))));
        Assert.False(matcher.Matches(Event("tracker/issue-opened", ("flow", "TRIAGE"))));
        Assert.False(matcher.Matches(Event("tracker/issue-closed", ("flow", "Triage"))));
    }
}
