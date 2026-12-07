using System.Text.Json;
using System.Text.Json.Nodes;
using Coanda.Core;
using Coanda.Core.Agents;
using Coanda.Core.FlowRuns;
using Coanda.Core.FlowRuns.Events;
using Coanda.Core.Flows;
using Coanda.Core.Parcels;
using Coanda.Core.Parcels.Events;

namespace Coanda.Tests.Core;

/// <summary>
/// A group step in the interpreter and the flow run's record: entering the group counts a visit, entering its
/// members counts a visit and a spawn for each, the join is the interpreter's, and the members' events fold onto
/// their own visits by name, in whatever order they arrive.
/// </summary>
public sealed class GroupFlowRunTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
    private static readonly ModelSpec Model = new("anthropic", "claude-opus-5-5", "high");
    private static readonly Measurement Spend = new(1200, 0.42m, 3, TimeSpan.FromSeconds(63));
    private static readonly Flow Flow = GroupStepFlowTests.Reviewed();

    private static JsonElement Json(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static Parcel ParcelOf() =>
        Parcel.Create(new ParcelCreated(Ids.New(), "alpha", "task", "hash", "build", "A parcel", "owner", Now));

    private static string Hash(char c) => FileHash.Prefix + new string(c, 64);

    /// <summary>A flow run of the reviewed flow whose build answered and which entered its group, with its members entered when asked.</summary>
    private static FlowRun AtGroup(bool members = true, Flow? flow = null)
    {
        flow ??= Flow;
        (FlowRunStarted started, _) = FlowRunDecider.Start(flow, 1, ParcelOf(), "owner", Now);
        FlowRun flowRun = FlowRun.Create(started);
        Answer(flow, flowRun, "build", """{"verdict":"done"}""");
        flowRun.Apply(FlowRunDecider.StartGroup(flow, flowRun, "reviews", Now));
        if (members)
        {
            flowRun.Apply(FlowRunDecider.EnterMembers(flow, flowRun, Now));
        }

        return flowRun;
    }

    /// <summary>Launches the visit of <paramref name="step"/>, opens its session, and records <paramref name="answer"/> from it.</summary>
    private static void Answer(Flow flow, FlowRun flowRun, string step, string answer)
    {
        Guid session = Open(flow, flowRun, step);
        flowRun.Apply(FlowRunDecider.Answer(flow, flowRun, step, $"{step}-agent", session, "agenthash", Model, Json(answer), Spend, Now));
    }

    private static Guid Open(Flow flow, FlowRun flowRun, string step)
    {
        flowRun.Apply(FlowRunDecider.Spawn(flow, flowRun, step, "agenthash", Model, [], Now));
        Guid session = Ids.New();
        flowRun.Apply(FlowRunDecider.OpenSession(flow, flowRun, step, session, Now));
        return session;
    }

    [Fact]
    public void The_interpreter_counts_a_visit_to_the_group_on_entry_and_a_visit_and_a_spawn_for_each_member_it_enters()
    {
        FlowRunPosition atBuild = Interpreter.Start(Flow);
        FlowRunPosition atGroup = Interpreter.Apply(Flow, atBuild, new FlowRunMove.GoTo("reviews"));

        Assert.Equal(1, atGroup.Spawns);
        Assert.Equal(1, atGroup.VisitsTo("reviews"));
        Assert.Equal(0, atGroup.VisitsTo("adversarial"));

        FlowRunPosition entered = Interpreter.EnterMembers(Flow, atGroup);

        Assert.Equal("reviews", entered.Step);
        Assert.Equal(3, entered.Spawns);
        Assert.Equal(1, entered.VisitsTo("adversarial"));
        Assert.Equal(1, entered.VisitsTo("conformance"));
        Assert.Null(Interpreter.GroupPause(Flow, atGroup, 2));
        Assert.Equal(
            "Flow 'reviewed' has spawned 1 of its spawn cap of 2 agents; group step 'reviews' would spawn 2 more, so it launches none of them.",
            Interpreter.GroupPause(Flow with { SpawnCap = 2 }, atGroup, 2));
        // a resume that spawns no member again asks only the group's rules
        Assert.Null(Interpreter.GroupPause(Flow with { SpawnCap = 1 }, atGroup, 0));
    }

    [Fact]
    public void A_group_entered_from_an_unvalidated_flow_that_breaks_a_rule_pauses_with_the_rule()
    {
        Flow broken = Flow with
        {
            Steps = [.. Flow.Steps.Select(step => step.Name == "conformance" ? step with { Transitions = [new FlowTransition { Field = "verdict", Value = FlowValue.Of("x"), VisitCap = 1, Target = Flow.End }] } : step)],
        };
        FlowRunPosition atGroup = Interpreter.Apply(broken, Interpreter.Start(broken), new FlowRunMove.GoTo("reviews"));

        Assert.Equal(broken.GroupRefusal("reviews"), Interpreter.GroupPause(broken, atGroup, 2));
        Assert.StartsWith("Group step 'reviews' of flow 'reviewed' names the member 'conformance', which declares transitions", Interpreter.GroupPause(broken, atGroup, 0), StringComparison.Ordinal);

        FlowRun flowRun = AtGroup(members: false, broken);
        DomainException refused = Assert.Throws<DomainException>(() => FlowRunDecider.EnterMembers(broken, flowRun, Now));
        Assert.Equal(broken.GroupRefusal("reviews"), refused.Message);
    }

    public static TheoryData<string, string, string> Joins => new()
    {
        { """{"verdict":"clean"}""", """{"verdict":"clean","summary":"x"}""", """{"settled":"alike","verdict":"clean","adversarial":"clean","conformance":"clean"}""" },
        { """{"verdict":"clean"}""", """{"verdict":"not-clean"}""", """{"settled":"mixed","adversarial":"clean","conformance":"not-clean"}""" },
        { """{"verdict":2}""", """{"verdict":2.0}""", """{"settled":"alike","verdict":2,"adversarial":2,"conformance":2.0}""" },
        { """{"verdict":true}""", """{"verdict":"true"}""", """{"settled":"mixed","adversarial":true,"conformance":"true"}""" },
    };

    [Theory]
    [MemberData(nameof(Joins))]
    public void The_join_is_alike_only_when_every_members_join_field_is_equal_by_the_interpreters_equality(string first, string second, string joined)
    {
        FlowStep group = Flow.Step("reviews") ?? throw new InvalidOperationException("No group.");

        GroupJoin join = Interpreter.Join(Flow, group, new Dictionary<string, JsonElement> { ["adversarial"] = Json(first), ["conformance"] = Json(second) });

        Assert.Null(join.Refusal);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(joined), JsonNode.Parse(join.Result.GetValueOrDefault().GetRawText())), join.Result?.GetRawText());
    }

    [Theory]
    [InlineData("""{"summary":"x"}""", "the answer of member 'conformance' holds no 'verdict', the field the group joins on, so the group routes nowhere.")]
    [InlineData("""{"verdict":null}""", "the answer of member 'conformance' holds 'verdict' as null, not a string, a number, or a boolean, so the group routes nowhere.")]
    [InlineData("""{"verdict":["clean"]}""", "the answer of member 'conformance' holds 'verdict' as an array, not a string, a number, or a boolean")]
    [InlineData("""{"verdict":{"v":"clean"}}""", "the answer of member 'conformance' holds 'verdict' as an object")]
    public void A_member_answer_with_no_usable_join_field_joins_nothing_and_names_that_member(string answer, string reason)
    {
        FlowStep group = Flow.Step("reviews") ?? throw new InvalidOperationException("No group.");

        GroupJoin join = Interpreter.Join(Flow, group, new Dictionary<string, JsonElement> { ["adversarial"] = Json("""{"verdict":"clean"}"""), ["conformance"] = Json(answer) });

        Assert.Null(join.Result);
        Assert.StartsWith($"Group step 'reviews' of flow 'reviewed' cannot join: {reason}", join.Refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void The_groups_transitions_route_on_the_joined_result_through_the_interpreter()
    {
        FlowRunPosition entered = Interpreter.EnterMembers(Flow, Interpreter.Apply(Flow, Interpreter.Start(Flow), new FlowRunMove.GoTo("reviews")));
        FlowStep group = Flow.Step("reviews") ?? throw new InvalidOperationException("No group.");

        using JsonDocument alike = JsonDocument.Parse(Interpreter.Join(Flow, group, new Dictionary<string, JsonElement>
        {
            ["adversarial"] = Json("""{"verdict":"clean"}"""), ["conformance"] = Json("""{"verdict":"clean"}"""),
        }).Result.GetValueOrDefault().GetRawText());
        using JsonDocument mixed = JsonDocument.Parse(Interpreter.Join(Flow, group, new Dictionary<string, JsonElement>
        {
            ["adversarial"] = Json("""{"verdict":"clean"}"""), ["conformance"] = Json("""{"verdict":"not-clean"}"""),
        }).Result.GetValueOrDefault().GetRawText());

        Assert.Equal(new FlowRunMove.End("reviewed"), Interpreter.Decide(Flow, entered, alike));
        Assert.Equal(new FlowRunMove.GoTo("fix"), Interpreter.Decide(Flow, entered, mixed));
    }

    [Fact]
    public void Replaying_a_group_visits_events_without_the_flow_yields_the_position_the_interpreter_produces()
    {
        FlowRunPosition expected = Interpreter.Start(Flow);
        (FlowRunStarted started, _) = FlowRunDecider.Start(Flow, 1, ParcelOf(), "owner", Now);
        FlowRun flowRun = FlowRun.Create(started);
        Assert.Equal(expected, flowRun.Position);

        Answer(Flow, flowRun, "build", """{"verdict":"done"}""");
        flowRun.Apply(FlowRunDecider.StartGroup(Flow, flowRun, "reviews", Now));
        expected = Interpreter.Apply(Flow, expected, new FlowRunMove.GoTo("reviews"));
        Assert.Equal(expected, flowRun.Position);
        Assert.Empty(flowRun.OpenMembers);

        flowRun.Apply(FlowRunDecider.EnterMembers(Flow, flowRun, Now));
        expected = Interpreter.EnterMembers(Flow, expected);
        Assert.Equal(expected, flowRun.Position);

        Answer(Flow, flowRun, "adversarial", """{"verdict":"clean"}""");
        Answer(Flow, flowRun, "conformance", """{"verdict":"not-clean"}""");
        Assert.Equal(expected, flowRun.Position);
        GroupJoined joined = FlowRunDecider.Join(Flow, flowRun, Now);
        flowRun.Apply(joined);
        Assert.Equal("mixed", joined.Result.GetProperty("settled").GetString());

        using JsonDocument result = JsonDocument.Parse(joined.Result.GetRawText());
        FlowRunMove.GoTo move = Assert.IsType<FlowRunMove.GoTo>(Interpreter.Decide(Flow, flowRun.Position, result));
        flowRun.Apply(FlowRunDecider.StartStep(Flow, flowRun, move.Step, Now));
        expected = Interpreter.Apply(Flow, expected, move);

        Assert.Equal(expected, flowRun.Position);
        Assert.Equal(["build", "reviews", "adversarial", "conformance", "fix"], flowRun.Steps.Select(s => s.Step));
        Assert.Equal([null, null, "reviews", "reviews", null], flowRun.Steps.Select(s => s.Group));
        Assert.Equal(StepKind.GroupStep, flowRun.Steps[1].Kind);
        Assert.Equal(joined.Result.GetRawText(), flowRun.Steps[1].Result?.GetRawText());
    }

    [Fact]
    public void A_flow_run_starting_at_a_group_records_its_members_on_the_start_and_spawns_nothing_until_it_enters_them()
    {
        Flow first = Flow with { Steps = [.. Flow.Steps.Skip(1)] };

        (FlowRunStarted started, _) = FlowRunDecider.Start(first, 1, ParcelOf(), "owner", Now);
        FlowRun flowRun = FlowRun.Create(started);

        Assert.Equal(StepKind.GroupStep, started.FirstStepKind);
        Assert.Equal(["adversarial", "conformance"], started.FirstStepMembers);
        Assert.Equal(Interpreter.Start(first), flowRun.Position);
        flowRun.Apply(FlowRunDecider.EnterMembers(first, flowRun, Now));
        Assert.Equal(Interpreter.EnterMembers(first, Interpreter.Start(first)), flowRun.Position);
    }

    [Fact]
    public void Two_members_events_fold_to_the_same_flow_run_in_every_interleaving()
    {
        // The events are decided in one order, member by member, and folded in every order that keeps each member's own.
        string entered = JsonSerializer.Serialize(AtGroup());
        FlowRun reference = Read(entered);
        Guid adversarialSession = Ids.New();
        Guid conformanceSession = Ids.New();
        List<object> adversarial = [];
        List<object> conformance = [];
        Record(reference, adversarial, FlowRunDecider.Spawn(Flow, reference, "adversarial", "agenthash", Model, [], Now.AddSeconds(1)));
        Record(reference, adversarial, FlowRunDecider.OpenSession(Flow, reference, "adversarial", adversarialSession, Now.AddSeconds(2)));
        Record(reference, adversarial, FlowRunDecider.Answer(
            Flow, reference, "adversarial", "adversarial-agent", adversarialSession, "agenthash", Model, Json("""{"verdict":"clean"}"""), Spend, Now.AddSeconds(5)));
        Record(reference, conformance, FlowRunDecider.Spawn(Flow, reference, "conformance", "agenthash", Model, [], Now.AddSeconds(3)));
        Record(reference, conformance, FlowRunDecider.OpenSession(Flow, reference, "conformance", conformanceSession, Now.AddSeconds(4)));
        Record(reference, conformance, FlowRunDecider.RecordUsage(Flow, reference, "conformance", "conformance-agent", conformanceSession, Spend, Now.AddSeconds(6)));

        List<string> folds = [];
        foreach (IReadOnlyList<object> order in Interleavings(adversarial, conformance))
        {
            FlowRun flowRun = Read(entered);
            foreach (object recorded in order)
            {
                Fold(flowRun, recorded);
            }

            folds.Add(JsonSerializer.Serialize(flowRun));
        }

        Assert.Equal(20, folds.Count);
        Assert.All(folds, fold => Assert.True(JsonNode.DeepEquals(JsonNode.Parse(folds[0]), JsonNode.Parse(fold)), fold));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(JsonSerializer.Serialize(reference)), JsonNode.Parse(folds[0])));
        FlowRun folded = Read(folds[^1]);
        Assert.Equal("clean", folded.OpenMember("adversarial")?.Answer?.GetProperty("verdict").GetString());
        Assert.Equal(conformanceSession, folded.OpenMember("conformance")?.SessionId);
        Assert.Equal(Spend.CostUsd, folded.OpenMember("conformance")?.Cost);
        Assert.Equal(Now.AddSeconds(6), folded.UpdatedAt);
    }

    private static FlowRun Read(string json) =>
        JsonSerializer.Deserialize<FlowRun>(json) ?? throw new InvalidOperationException("No flow run.");

    private static void Record(FlowRun flowRun, List<object> events, object recorded)
    {
        Fold(flowRun, recorded);
        events.Add(recorded);
    }

    private static void Fold(FlowRun flowRun, object recorded)
    {
        switch (recorded)
        {
            case AgentStepSpawned spawned:
                flowRun.Apply(spawned);
                break;
            case AgentStepSessionOpened opened:
                flowRun.Apply(opened);
                break;
            case AgentStepAnswered answered:
                flowRun.Apply(answered);
                break;
            case AgentStepUsageRecorded usage:
                flowRun.Apply(usage);
                break;
            default:
                throw new InvalidOperationException($"No fold for {recorded.GetType().Name}.");
        }
    }

    /// <summary>Every merge of <paramref name="left"/> and <paramref name="right"/> keeping each one's own order.</summary>
    private static IEnumerable<IReadOnlyList<object>> Interleavings(IReadOnlyList<object> left, IReadOnlyList<object> right)
    {
        if (left.Count == 0 || right.Count == 0)
        {
            yield return [.. left, .. right];
            yield break;
        }

        foreach (IReadOnlyList<object> rest in Interleavings([.. left.Skip(1)], right))
        {
            yield return [left[0], .. rest];
        }

        foreach (IReadOnlyList<object> rest in Interleavings(left, [.. right.Skip(1)]))
        {
            yield return [right[0], .. rest];
        }
    }

    [Fact]
    public void Two_members_that_end_without_an_answer_each_keep_their_own_usage_and_hashes()
    {
        FlowRun flowRun = AtGroup();
        Guid first = Open(Flow, flowRun, "adversarial");
        Guid second = Open(Flow, flowRun, "conformance");
        Measurement other = Spend with { CostUsd = 0.1m };

        AgentStepUnanswered one = FlowRunDecider.Unanswered(
            Flow, flowRun, "adversarial", "adversarial-agent", "no valid answer", Now, Spend, first, Hash('a'), Hash('b'));
        flowRun.Apply(one);
        flowRun.Apply(FlowRunDecider.Unanswered(Flow, flowRun, "conformance", "conformance-agent", "lost", Now, other, second, Hash('c'), Hash('d')));

        Assert.Equal("reviews", one.Group);
        FlowRunStepEntry adversarial = flowRun.OpenMember("adversarial") ?? throw new InvalidOperationException("No member.");
        FlowRunStepEntry conformance = flowRun.OpenMember("conformance") ?? throw new InvalidOperationException("No member.");
        Assert.Equal((Spend, Hash('a'), Hash('b'), 0.42m), (adversarial.UnansweredUsage, adversarial.PromptHash, adversarial.TranscriptHash, adversarial.Cost));
        Assert.Equal((other, Hash('c'), Hash('d'), 0.1m), (conformance.UnansweredUsage, conformance.PromptHash, conformance.TranscriptHash, conformance.Cost));
        Assert.Equal(Spend.CostUsd * 2 + 0.1m, flowRun.Cost);
        // an ended member expects its session and its launch no more, and a member does not end twice
        Assert.False(adversarial.Expects(first));
        Assert.False(adversarial.AwaitsLaunchedSession);
        Assert.False(flowRun.ExpectsLaunch(adversarial.LaunchId.GetValueOrDefault()));
        Assert.Throws<DomainException>(() => FlowRunDecider.Unanswered(Flow, flowRun, "adversarial", "adversarial-agent", "again", Now));
    }

    [Fact]
    public void A_resume_at_a_group_performs_again_only_the_members_with_no_answer_on_the_same_visit()
    {
        FlowRun flowRun = AtGroup();
        Answer(Flow, flowRun, "adversarial", """{"verdict":"clean"}""");
        Guid session = Open(Flow, flowRun, "conformance");
        flowRun.Apply(FlowRunDecider.Unanswered(Flow, flowRun, "conformance", "conformance-agent", "no valid answer", Now, Spend, session));
        FlowRunPaused paused = FlowRunDecider.Pause(Flow, flowRun, "no answer from conformance", "resume", "flow-run", Now);
        flowRun.Apply(paused);

        DomainException withAnswer = Assert.Throws<DomainException>(() => FlowRunDecider.Resume(Flow, flowRun, null, "go", "owner", Now));
        Assert.Contains("is a group step, whose members are agent steps; a resume at a group takes no answer", withAnswer.Message, StringComparison.Ordinal);
        FlowRunResumed resumed = FlowRunDecider.Resume(Flow, flowRun, null, null, "owner", Now.AddMinutes(1));
        flowRun.Apply(resumed);

        Assert.Equal("reviews", paused.Group);
        Assert.Equal("reviews", resumed.Group);
        FlowRunStepEntry adversarial = flowRun.OpenMember("adversarial") ?? throw new InvalidOperationException("No member.");
        FlowRunStepEntry conformance = flowRun.OpenMember("conformance") ?? throw new InvalidOperationException("No member.");
        Assert.Null(adversarial.ResumedAt);
        Assert.True(adversarial.IsRecorded);
        Assert.Equal(Now.AddMinutes(1), conformance.ResumedAt);
        Assert.Null(conformance.UnansweredAt);
        Assert.True(conformance.SpawnsAgainOnResume);
        Assert.False(adversarial.SpawnsAgainOnResume);
        Assert.Null(Interpreter.GroupPause(Flow, flowRun.Position, 1));
        Assert.NotNull(Interpreter.GroupPause(Flow with { SpawnCap = flowRun.Spawns }, flowRun.Position, 1));

        AgentStepRespawned respawned = FlowRunDecider.Respawn(Flow, flowRun, "conformance", Now);
        flowRun.Apply(respawned);
        Assert.Equal("reviews", respawned.Group);
        Answer(Flow, flowRun, "conformance", """{"verdict":"clean"}""");
        // the group's resume was performed by the member's launch, so the joined visit routes rather than entering again
        Assert.Null(flowRun.Current?.ResumedAt);
        Assert.Equal("alike", FlowRunDecider.Join(Flow, flowRun, Now).Result.GetProperty("settled").GetString());
        Assert.Equal(4, flowRun.Spawns);
        Assert.Equal(1, flowRun.Visits["conformance"]);
    }

    [Fact]
    public void A_members_launch_is_expected_only_until_that_member_answers_while_the_group_visit_is_still_open()
    {
        FlowRun flowRun = AtGroup();
        Guid adversarialSession = Open(Flow, flowRun, "adversarial");
        Guid launch = flowRun.OpenMember("adversarial")?.LaunchId ?? throw new InvalidOperationException("No launch.");
        Open(Flow, flowRun, "conformance");
        Guid sibling = flowRun.OpenMember("conformance")?.LaunchId ?? throw new InvalidOperationException("No launch.");

        Assert.True(flowRun.ExpectsLaunch(launch));
        Assert.Equal("adversarial", flowRun.VisitOfLaunch(launch)?.Step);
        flowRun.Apply(FlowRunDecider.Answer(Flow, flowRun, "adversarial", "adversarial-agent", adversarialSession, "agenthash", Model, Json("""{"verdict":"clean"}"""), Spend, Now));

        Assert.False(flowRun.ExpectsLaunch(launch));
        Assert.True(flowRun.ExpectsLaunch(sibling));
        Assert.False(flowRun.Current?.IsRecorded);
    }

    [Fact]
    public void A_group_visit_enters_its_members_once_and_only_when_the_spawn_cap_covers_all_of_them()
    {
        Flow capped = Flow with { SpawnCap = 2 };
        FlowRun flowRun = AtGroup(members: false, capped);

        DomainException refused = Assert.Throws<DomainException>(() => FlowRunDecider.EnterMembers(capped, flowRun, Now));

        Assert.Equal("Flow 'reviewed' has spawned 1 of its spawn cap of 2 agents; group step 'reviews' would spawn 2 more, so it launches none of them.", refused.Message);
        Assert.Empty(flowRun.OpenMembers);
        FlowRun entered = AtGroup();
        Assert.Throws<DomainException>(() => FlowRunDecider.EnterMembers(Flow, entered, Now));
        Assert.Throws<DomainException>(() => FlowRunDecider.Join(Flow, entered, Now));
        // a group records no answer of its own, and its members record nothing on each other
        Assert.Throws<DomainException>(() => FlowRunDecider.Spawn(Flow, entered, "reviews", "agenthash", Model, [], Now));
        Assert.Throws<DomainException>(() => FlowRunDecider.Spawn(Flow, entered, "fix", "agenthash", Model, [], Now));
    }
}
