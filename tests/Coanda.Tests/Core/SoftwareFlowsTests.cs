using System.Collections.Immutable;
using System.Text.Json;
using Coanda.Core.Definitions;
using Coanda.Core.Flows;
using Coanda.Modules.Software;

namespace Coanda.Tests.Core;

public sealed class SoftwareFlowsTests
{
    /// <summary>
    /// Routes the way the interpreter will, with equality only: the first transition of the step
    /// whose field equals the value. Test scaffolding only; the interpreter is a later task.
    /// </summary>
    private static string Next(Flow flow, string step, string verdict)
    {
        FlowStep from = flow.Step(step) ?? throw new InvalidOperationException($"No step '{step}'.");
        return from.Transitions
            .Single(t => t.Field == "verdict" && t.Value.GetString() == verdict)
            .Target;
    }

    private static List<string> Walk(Flow flow, Func<FlowStep, string> answer)
    {
        List<string> visited = [];
        string at = flow.First!.Name;
        while (at != Flow.End)
        {
            visited.Add(at);
            FlowStep step = flow.Step(at)!;
            at = Next(flow, at, answer(step));
        }

        return visited;
    }

    [Fact]
    public void The_shipped_flows_pass_validation_with_the_known_system_step_names()
    {
        Assert.Equal(["build", "merge", "rebase", "discovery", "review-on-assignment", "refine", "courier"], SoftwareFlows.All.Select(f => f.Name));
        foreach (Flow flow in SoftwareFlows.All)
        {
            flow.Validate(ShippedSystemSteps.Names);
        }
    }

    [Fact]
    public void The_shipped_system_steps_are_the_core_catalog_and_the_software_catalog()
    {
        string[] expected =
        [
            "wait-for-human", "wait-for-external-event", "timer", "emit-outcome", "move-parcel", "derive-parcels", "deliver-to-window",
            "wait-for-derived-parcels", "set-field",
            "software/worktree", "software/gates", "software/review-diff", "software/open-pr", "software/gated-merge", "software/rebase",
            "software/checkout", "software/pull-request-diff",
        ];
        Assert.Equivalent(expected, ShippedSystemSteps.Names, strict: true);
    }

    [Fact]
    public void The_shipped_flows_accept_types_that_ship_and_declare_their_outcomes()
    {
        (string Name, string Accepts, string Outcome, string[] EndsWith)[] expected =
        [
            ("build", "task", "pr-opened", ["pr-opened"]),
            ("merge", "task", "merged", ["merged"]),
            ("rebase", "task", "rebased", ["rebased"]),
            ("discovery", "idea", "parcels-derived", ["carried-forward", "parcels-derived", "stopped"]),
            ("review-on-assignment", "review", "report-produced", ["report-produced"]),
            ("refine", "task", "refined", ["refined"]),
        ];

        foreach ((string name, string accepts, string outcome, string[] endsWith) in expected)
        {
            Flow flow = SoftwareFlows.Find(name)!;
            Assert.Equal([accepts], flow.Accepts);
            Assert.Equal(outcome, flow.Outcome);
            Assert.Equal(endsWith, flow.EndOutcomes.Order(StringComparer.Ordinal));
            Assert.NotNull(SoftwareTypes.Find(accepts));
        }
    }

    [Fact]
    public void No_shipped_flow_holds_an_emit_outcome_step()
    {
        Assert.DoesNotContain(SoftwareFlows.All.SelectMany(f => f.Steps), s => s.SystemStep == CoreSystemSteps.EmitOutcome);
    }

    [Fact]
    public void The_build_flow_on_done_and_clean_visits_the_steps_in_order_and_reaches_end()
    {
        Flow build = SoftwareFlows.Build;

        List<string> visited = Walk(build, step => step.Name switch
        {
            "reviews" => "clean",
            "open-pr" => "opened",
            _ => "done",
        });

        // a group step names neither a system step nor an agent, so it stands here for the agents of its members, in order
        List<string> systemSteps =
        [
            .. visited.Select(name => build.Step(name) is { IsGroup: true, Members: { } members }
                ? string.Join(" then ", members.Select(member => build.Step(member)!.Agent))
                : build.Step(name)!.SystemStep ?? build.Step(name)!.Agent!),
        ];
        Assert.Equal(["software/worktree", "build", "software/gates", "software/review-diff", "reviewer-adversarial then reviewer-conformance then reviewer-security", "software/open-pr", "move-parcel"], systemSteps);
        // the merge is a flow of its own that follows pr-opened
        Assert.DoesNotContain(build.Steps, s => s.SystemStep == SoftwareSteps.GatedMerge);
        Assert.Equal("worktree", build.First!.Name);
        Assert.Equal(1, build.Steps.Count(s => s.SystemStep == CoreSystemSteps.MoveParcel));

        FlowStep move = build.Step(visited[^1])!;
        Assert.Equal("stage", Assert.Single(move.Arguments).Key);
        Assert.Equal("review", move.Arguments["stage"].GetString());
        Assert.True(SoftwareTypes.Task.AllowsMove("build", "review"));
    }

    [Fact]
    public void In_the_build_flow_a_review_that_is_not_clean_and_failed_from_gates_lead_to_fix_and_fix_done_returns_to_gates()
    {
        Flow build = SoftwareFlows.Build;

        Assert.Equal("fix", Next(build, "reviews", "not-clean"));
        Assert.Equal("fix", Next(build, "gates", "failed"));
        Assert.Equal("gates", Next(build, "fix", "done"));
        Assert.Equal("open-pr", Next(build, "reviews", "clean"));
    }

    [Fact]
    public void The_build_flows_reviews_step_is_a_group_of_the_three_reviewers_joined_on_verdict_and_its_members_route_nowhere()
    {
        Flow build = SoftwareFlows.Build;
        FlowStep reviews = build.Step("reviews")!;

        Assert.True(reviews.IsGroup);
        Assert.Equal(["adversarial-review", "conformance-review", "security-review"], reviews.Members);
        Assert.Equal("verdict", reviews.Join);
        Assert.Equal(
            [("verdict", "clean", 5, "open-pr"), ("verdict", "not-clean", 3, "fix"), (Flow.Settled, Flow.Mixed, 3, "fix")],
            reviews.Transitions.Select(t => (t.Field, t.Value.GetString(), t.VisitCap, t.Target)));
        Assert.All(reviews.Members!, member => Assert.Empty(build.Step(member)!.Transitions));
        Assert.DoesNotContain(build.Steps.SelectMany(s => s.Transitions), t => reviews.Members!.Contains(t.Target));
        Assert.Equal(20, build.SpawnCap);
        Assert.Equal(34m, build.Budget);
    }

    [Fact]
    public void The_build_flows_security_review_runs_the_security_reviewer_with_the_conformance_reviews_fields_and_the_project_record_and_only_fix_reads_it()
    {
        Flow build = SoftwareFlows.Build;
        FlowStep security = build.Step("security-review")!;

        Assert.Equal(("reviewer-security", "review"), (security.Agent, security.AnswerSchema));
        Assert.Equal(["objective", "criteria", "non-goals"], security.Fields);
        Assert.Equal([("decision", (int?)100), ("lesson", null)], security.Sources.Select(s => (s.Type, s.Limit)));
        Assert.Empty(security.Transitions);

        // fix reads it before every other source, so no other reviewer's long answer pushes it out of a context the cap cuts,
        // and no other step, in this flow or another, names it
        Assert.Equal(
            ["security-review", "gates", "adversarial-review", "conformance-review", "decision", "lesson"],
            build.Step("fix")!.Sources.Select(s => s.Step ?? s.Type));
        Assert.Equal(
            [("build", "fix")],
            SoftwareFlows.All.SelectMany(f => f.Steps.Where(s => s.Sources.Any(source => source.Step == security.Name)).Select(s => (f.Name, s.Name))));
    }

    [Theory]
    [InlineData("clean", "clean", "clean", "open-pr")]
    [InlineData("not-clean", "not-clean", "not-clean", "fix")]
    [InlineData("not-clean", "clean", "clean", "fix")]
    [InlineData("clean", "not-clean", "clean", "fix")]
    [InlineData("clean", "clean", "not-clean", "fix")]
    [InlineData("not-clean", "not-clean", "clean", "fix")]
    public void The_build_flows_reviews_step_routes_on_the_result_its_join_computes(string adversarial, string conformance, string security, string target)
    {
        Flow build = SoftwareFlows.Build;
        FlowStep reviews = build.Step("reviews")!;
        FlowRunPosition position = Interpreter.Start(build);
        foreach ((string step, string verdict) in new[] { ("worktree", "done"), ("build", "done"), ("gates", "done"), ("review-diff", "done") })
        {
            Assert.Equal(step, position.Step);
            using JsonDocument answer = JsonDocument.Parse($$"""{"verdict":"{{verdict}}"}""");
            position = Interpreter.Apply(build, position, Assert.IsType<FlowRunMove.GoTo>(Interpreter.Decide(build, position, answer)));
        }

        Assert.Equal("reviews", position.Step);
        Assert.Null(Interpreter.GroupPause(build, position, reviews.Members!.Count));
        position = Interpreter.EnterMembers(build, position);
        using JsonDocument adversarialAnswer = JsonDocument.Parse($$"""{"verdict":"{{adversarial}}","findings":[]}""");
        using JsonDocument conformanceAnswer = JsonDocument.Parse($$"""{"verdict":"{{conformance}}","findings":[]}""");
        using JsonDocument securityAnswer = JsonDocument.Parse($$"""{"verdict":"{{security}}","findings":[]}""");
        GroupJoin joined = Interpreter.Join(build, reviews, new Dictionary<string, JsonElement>
        {
            ["adversarial-review"] = adversarialAnswer.RootElement,
            ["conformance-review"] = conformanceAnswer.RootElement,
            ["security-review"] = securityAnswer.RootElement,
        });

        Assert.Null(joined.Refusal);
        using JsonDocument result = JsonSerializer.SerializeToDocument(joined.Result);
        Assert.Equal(adversarial == conformance && conformance == security ? Flow.Alike : Flow.Mixed, result.RootElement.GetProperty(Flow.Settled).GetString());
        Assert.Equal(new FlowRunMove.GoTo(target), Interpreter.Decide(build, position, result));
    }

    [Fact]
    public void In_the_build_flow_every_path_into_the_reviews_passes_through_the_review_diff_step_written_after_gates()
    {
        Flow build = SoftwareFlows.Build;

        Assert.Equal("review-diff", Next(build, "gates", "done"));
        Assert.Equal("reviews", Next(build, "review-diff", "done"));
        Assert.Equal(SoftwareSteps.ReviewDiff, build.Step("review-diff")?.SystemStep);
        Assert.Equal(
            ["review-diff"],
            build.Steps.Where(s => s.Transitions.Any(t => t.Target == "reviews")).Select(s => s.Name));
        Assert.Equal(["gates"], build.Steps.Where(s => s.Transitions.Any(t => t.Target == "review-diff")).Select(s => s.Name));
    }

    [Fact]
    public void In_the_build_flow_blocked_answers_pause()
    {
        Assert.Equal(Flow.Pause, Next(SoftwareFlows.Build, "build", "blocked"));
        Assert.Equal(Flow.Pause, Next(SoftwareFlows.Build, "fix", "blocked"));
    }

    [Fact]
    public void The_reviews_groups_transitions_to_fix_cap_at_three_and_every_other_build_transition_at_five()
    {
        Flow build = SoftwareFlows.Build;

        foreach (FlowStep step in build.Steps)
        {
            foreach (FlowTransition transition in step.Transitions)
            {
                int expected = step.Name == "reviews" && transition.Target == "fix" ? 3 : 5;
                // {step.Name} on {transition.Value} goes to {transition.Target}
                Assert.Equal(expected, transition.VisitCap);
            }
        }
    }

    [Fact]
    public void The_build_flow_names_the_agents_and_schemas_the_agent_definitions_seed()
    {
        Assert.Equal([("build", "build", "build"), ("adversarial-review", "reviewer-adversarial", "review"), ("conformance-review", "reviewer-conformance", "review"), ("security-review", "reviewer-security", "review"), ("fix", "fix", "fix")], SoftwareFlows.Build.Steps.Where(s => s.IsAgentStep).Select(s => (s.Name, s.Agent, s.AnswerSchema)));
    }

    [Fact]
    public void The_discovery_flow_checks_the_primary_branch_out_and_has_one_agent_step_that_derives_through_a_gate_or_carries_forward()
    {
        Flow discovery = SoftwareFlows.Discovery;

        FlowStep checkout = discovery.First!;
        Assert.Equal(SoftwareSteps.Checkout, checkout.SystemStep);
        Assert.Empty(checkout.Arguments);
        Assert.Equal(1, discovery.Steps.Count(s => s.IsAgentStep));
        FlowStep agentStep = Assert.Single(discovery.Steps, s => s.IsAgentStep);
        Assert.Equal([("verdict", "done", agentStep.Name)], checkout.Transitions.Select(t => (t.Field, t.Value.GetString(), t.Target)));
        Assert.Equal("discovery", agentStep.Agent);
        Assert.Equal("discovery", agentStep.AnswerSchema);

        Assert.Equal("gate", Next(discovery, agentStep.Name, "derive"));
        FlowStep gate = discovery.Step("gate")!;
        Assert.Equal(CoreSystemSteps.WaitForHuman, gate.SystemStep);
        Assert.Equal(["lever"], gate.Arguments.Keys);
        Assert.Equal(SoftwareFlows.DiscoveryGateLever, gate.Arguments["lever"].GetString());
        Assert.Equal(
            [("answer", "pursue", "derive-parcels", null, null), ("answer", "stop", Flow.End, "stopped", "concluded")],
            gate.Transitions.Select(t => (t.Field, t.Value.GetString(), t.Target, t.Outcome, t.Closes)));

        string derive = "derive-parcels";
        FlowStep deriveStep = discovery.Step(derive)!;
        Assert.Equal(CoreSystemSteps.DeriveParcels, deriveStep.SystemStep);
        Assert.Equal(["from"], deriveStep.Arguments.Keys);
        Assert.Equal(agentStep.Name, deriveStep.Arguments["from"].GetString());
        Assert.Equal(Flow.End, Next(discovery, derive, "done"));
        FlowTransition derived = deriveStep.Transitions.Single(t => t.Value.GetString() == "done");
        Assert.Null(derived.Outcome);
        Assert.Equal("split", derived.Closes);
        // a list the derive step refuses goes back to the discover step, which reads the reason and the refused list
        FlowTransition refused = deriveStep.Transitions.Single(t => t.Value.GetString() == "failed");
        Assert.Equal(("verdict", agentStep.Name, 5, null, null), (refused.Field, refused.Target, refused.VisitCap, refused.Outcome, refused.Closes));
        Assert.Equal(2, deriveStep.Transitions.Count);
        Assert.Equal(
            [
                new FlowSource { Step = derive },
                new FlowSource { Flow = discovery.Name, Step = agentStep.Name },
                new FlowSource { Type = "decision", Limit = FlowSource.LimitCeiling },
                new FlowSource { Type = "lesson" },
            ],
            agentStep.Sources);
        Assert.Equal(Flow.End, Next(discovery, agentStep.Name, "carry-forward"));
        FlowTransition carried = agentStep.Transitions.Single(t => t.Value.GetString() == "carry-forward");
        Assert.Equal("carried-forward", carried.Outcome);
        // carrying the idea forward leaves it open, since the flow names no closing resolution of its own
        Assert.Null(carried.Closes);
        Assert.Null(discovery.Closes);
        Assert.Equal(["concluded", "split"], discovery.ClosingResolutions.Order(StringComparer.Ordinal));
        Assert.All(discovery.ClosingResolutions, resolution => Assert.True(SoftwareTypes.Idea.IsResolution(resolution)));
        Assert.Equal("parcels-derived", discovery.Outcome);
        Assert.Equal(4, discovery.Steps.Count);
    }

    [Fact]
    public void The_merge_flow_follows_the_builds_pr_opened_and_closes_its_task_as_completed()
    {
        Flow merge = SoftwareFlows.Merge;

        Assert.Equal(new FlowFollow { Outcome = "pr-opened", Flow = "build", DepthCap = merge.Follow!.DepthCap }, merge.Follow);
        Assert.True(merge.Follow.DepthCap > 0, $"Expected a positive depth cap, but found {merge.Follow.DepthCap}.");
        Assert.Equal("completed", merge.Closes);
        Assert.True(SoftwareTypes.Task.IsResolution(merge.Closes!));
        Assert.All(merge.Steps.SelectMany(s => s.Transitions), t => Assert.True(t.VisitCap > 0));
        Assert.Equal(CoreSystemSteps.WaitForHuman, merge.First!.SystemStep);
        Assert.Equal(Flow.End, Next(merge, "gated-merge", "merged"));
    }

    [Fact]
    public void The_merge_flow_holds_for_a_persons_answer_merge_once_before_its_gated_merge()
    {
        Flow merge = SoftwareFlows.Merge;
        FlowStep hold = merge.First!;
        FlowTransition onMerge = Assert.Single(hold.Transitions);

        Assert.Equal("hold", hold.Name);
        Assert.Equal(CoreSystemSteps.WaitForHuman, hold.SystemStep);
        Assert.Equal((WaitForHumanAnswer.Field, "merge", "gated-merge"), (onMerge.Field, onMerge.Value.GetString(), onMerge.Target));
        Assert.Null(onMerge.Outcome);
        Assert.Equal(1, onMerge.VisitCap);
        Assert.Equal(SoftwareSteps.GatedMerge, merge.Step(onMerge.Target)!.SystemStep);
        // the flow run passes the hold once: nothing after it leads back
        Assert.DoesNotContain(merge.Steps.SelectMany(s => s.Transitions), t => t.Target == hold.Name);
        // a person takes the merge with an answer and leaves it with a stop, so no answer ends the flow run
        Assert.Equal(["merge"], WaitForHumanAnswer.Accepted(merge, hold, 1, 0));
        Assert.NotNull(WaitForHumanAnswer.Refusal(merge, hold, 1, 0, "stop"));

        string lever = hold.Arguments["lever"].GetString()!;
        Assert.Contains("coa parcel show", lever, StringComparison.Ordinal);
        Assert.Contains("pull-request", lever, StringComparison.Ordinal);
        Assert.Contains("--answer merge", lever, StringComparison.Ordinal);
        Assert.Contains("coa flow-run stop", lever, StringComparison.Ordinal);
        Assert.Contains("cannot be resumed", lever, StringComparison.Ordinal);
        Assert.Contains("back to build", lever, StringComparison.Ordinal);
    }

    [Fact]
    public void The_merge_flows_lap_waits_at_least_twenty_minutes_with_its_rebase_laps_taken_out_before_it_pauses_and_a_late_merge_still_ends()
    {
        Flow merge = SoftwareFlows.Merge;
        FlowStep gated = merge.Step("gated-merge")!;
        FlowTransition pending = gated.Transitions.Single(t => t.Value.GetString() == "pending");
        FlowTransition merged = gated.Transitions.Single(t => t.Value.GetString() == "merged");
        FlowStep timer = merge.Step(pending.Target)!;
        FlowTransition back = Assert.Single(timer.Transitions);
        FlowTransition rebaseLaps = RebaseLapCap(merge);

        Assert.Equal(CoreSystemSteps.Timer, timer.SystemStep);
        Assert.Equal("gated-merge", back.Target);
        double seconds = timer.Arguments["seconds"].GetDouble();
        double waited = seconds * (pending.VisitCap - rebaseLaps.VisitCap);
        Assert.True(waited >= 1200, $"Expected at least 1200 seconds, but found {waited}: the lap waits at least twenty minutes in all once the rebase laps' visits are taken out.");
        Assert.True(back.VisitCap >= pending.VisitCap, $"Expected at least {pending.VisitCap}, but found {back.VisitCap}: the timer never pauses the lap before the pending cap does.");
        Assert.True(merged.VisitCap >= pending.VisitCap + 100, $"Expected at least {pending.VisitCap + 100}, but found {merged.VisitCap}: a merge on the lap's last visit or on any of a hundred resumes still ends the flow run.");
        Assert.True(merged.VisitCap >= pending.VisitCap + 5, $"Expected at least {pending.VisitCap + 5}, but found {merged.VisitCap}.");
    }

    [Fact]
    public void The_merge_flow_routes_a_behind_head_through_a_worktree_and_a_rebase_back_to_the_timer_with_no_agent_step()
    {
        Flow merge = SoftwareFlows.Merge;
        FlowStep gated = merge.Step("gated-merge")!;
        FlowTransition pending = gated.Transitions.Single(t => t.Value.GetString() == "pending");
        FlowTransition behind = gated.Transitions.Single(t => t.Value.GetString() == "behind");
        FlowStep worktree = merge.Step(behind.Target)!;
        FlowTransition checkedOut = Assert.Single(worktree.Transitions);
        FlowStep rebase = merge.Step(checkedOut.Target)!;
        FlowTransition rebased = Assert.Single(rebase.Transitions);

        Assert.Equal(SoftwareSteps.Worktree, worktree.SystemStep);
        Assert.Equal("done", checkedOut.Value.GetString());
        Assert.Equal(SoftwareSteps.Rebase, rebase.SystemStep);
        Assert.Equal("done", rebased.Value.GetString());
        // the rebase waits one timer period before the pull request is inspected again
        Assert.Equal(pending.Target, rebased.Target);
        // the lap runs no agent step and re-runs no review
        Assert.DoesNotContain(merge.Steps, s => s.IsAgentStep);
        // a head is rebased on any visit the pending cap still allows
        Assert.Equal(pending.VisitCap, behind.VisitCap);
        Assert.True(checkedOut.VisitCap >= 1, $"Expected at least 1, but found {checkedOut.VisitCap}.");
        Assert.True(checkedOut.VisitCap < pending.VisitCap, $"Expected less than {pending.VisitCap}, but found {checkedOut.VisitCap}.");
        Assert.True(rebased.VisitCap >= checkedOut.VisitCap, $"Expected at least {checkedOut.VisitCap}, but found {rebased.VisitCap}.");
    }

    [Fact]
    public void The_build_flows_gates_cap_pause_names_the_review_diff_step_as_its_target()
    {
        Flow build = SoftwareFlows.Build;
        int cap = build.Step("gates")!.Transitions.Single(t => t.Value.GetString() == "done").VisitCap;
        FlowRunPosition position = Interpreter.Start(build);
        using JsonDocument done = JsonDocument.Parse("""{"verdict":"done"}""");
        using JsonDocument failed = JsonDocument.Parse("""{"verdict":"failed"}""");
        position = Go(position, done, "build");
        position = Go(position, done, "gates");

        // the gates fail into fix and back until their visits reach the cap
        for (int visit = 1; visit <= cap; visit++)
        {
            position = Go(position, failed, "fix");
            position = Go(position, done, "gates");
        }

        Assert.Equal(5, cap);
        Assert.Equal("Step 'gates' reached the visit cap of 5 on its transition to 'review-diff'.", Assert.IsType<FlowRunMove.Pause>(Interpreter.Decide(build, position, done)).Reason);

        FlowRunPosition Go(FlowRunPosition from, JsonDocument answer, string step)
        {
            FlowRunMove move = Interpreter.Decide(build, from, answer);
            Assert.Equal(new FlowRunMove.GoTo(step), move);
            return Interpreter.Apply(build, from, (FlowRunMove.GoTo)move);
        }
    }

    [Fact]
    public void The_merge_flows_rebase_laps_pause_on_the_worktree_steps_cap_once_spent_before_the_rebase()
    {
        Flow merge = SoftwareFlows.Merge;
        int laps = RebaseLapCap(merge).VisitCap;
        FlowRunPosition position = PastTheHold(merge);
        using JsonDocument behind = JsonDocument.Parse("""{"verdict":"behind"}""");
        using JsonDocument done = JsonDocument.Parse("""{"verdict":"done"}""");

        for (int lap = 1; lap <= laps; lap++)
        {
            position = Go(position, behind, "worktree");
            position = Go(position, done, "rebase");
            position = Go(position, done, "wait-for-checks");
            position = Go(position, done, "gated-merge");
        }

        position = Go(position, behind, "worktree");
        Assert.Equal($"Step 'worktree' reached the visit cap of {laps} on its transition to 'rebase'.", Assert.IsType<FlowRunMove.Pause>(Interpreter.Decide(merge, position, done)).Reason);

        FlowRunPosition Go(FlowRunPosition from, JsonDocument answer, string step)
        {
            FlowRunMove move = Interpreter.Decide(merge, from, answer);
            Assert.Equal(new FlowRunMove.GoTo(step), move);
            return Interpreter.Apply(merge, from, (FlowRunMove.GoTo)move);
        }
    }

    [Fact]
    public void The_build_discovery_merge_review_on_assignment_and_refine_flows_hash_to_their_shipped_hashes_and_their_earlier_versions_to_literals()
    {
        Assert.Equal(ShippedDefinitionHashes.Of(DefinitionKind.Flow, "build"), SoftwareFlows.Build.Hash);
        // the build flow as main shipped it before its review group ran a security reviewer
        Assert.Equal("982097cda73c4652", PreviousFlows.BuildBeforeSecurity.Hash);
        // the build flow as main shipped it before its two reviews ran as one group step
        Assert.Equal("470c2ca9c1c0fe52", PreviousFlows.BuildBeforeGroup.Hash);
        // the build flow as main shipped it before its steps read the project's decisions and lessons
        Assert.Equal("96172170513f94b9", PreviousFlows.BuildBeforeRecord.Hash);
        // the build flow as main shipped it before its review diff step
        Assert.Equal("728a81e81272ed5e", PreviousFlows.BuildBeforeReviewDiff.Hash);
        Assert.Equal(ShippedDefinitionHashes.Of(DefinitionKind.Flow, "discovery"), SoftwareFlows.Discovery.Hash);
        // the discovery flow as main shipped it before its gate's lever said a pursue starts a refine flow run per derived task
        Assert.Equal("46c7a4f9dd04e1ca", PreviousFlows.DiscoveryBeforeRefineLever.Hash);
        // the discovery flow as main shipped it before its discover step read the project's decisions and lessons
        Assert.Equal("99394fe8fe3dc80e", PreviousFlows.DiscoveryBeforeRecord.Hash);
        // the discovery flow as main shipped it before its endings closed the idea
        Assert.Equal("bbd29ddf11661414", PreviousFlows.DiscoveryBeforeCloses.Hash);
        // the discovery flow as main shipped it before a list its derive step refuses went back to the discover step
        Assert.Equal("f0e7d2556f20559e", PreviousFlows.DiscoveryBeforeRouteBack.Hash);
        // the discovery flow as main shipped it before its checkout step
        Assert.Equal("95e0c2cb2e8aeb43", PreviousFlows.DiscoveryBeforeCheckout.Hash);
        // the discovery flow as main shipped it before its transitions to end named their outcomes
        Assert.Equal("07ed9c92745c142c", PreviousFlows.DiscoveryBeforeOutcomes.Hash);
        // the discovery flow as main shipped it before its gate
        Assert.Equal("abe00b1f353b1872", PreviousFlows.DiscoveryBeforeGate.Hash);
        // the discovery flow as main shipped it before its derive-parcels step named the step it derives from
        Assert.Equal("c8b01e99a6cc7916", PreviousFlows.DiscoveryBeforeDerive.Hash);
        Assert.Equal(ShippedDefinitionHashes.Of(DefinitionKind.Flow, "review-on-assignment"), SoftwareFlows.ReviewOnAssignment.Hash);
        // the review-on-assignment flow as main shipped it before it ran the pull request diff step
        Assert.Equal("fabaabb2eb82ff10", PreviousFlows.ReviewOnAssignmentBeforeDiff.Hash);
        Assert.Equal(ShippedDefinitionHashes.Of(DefinitionKind.Flow, "merge"), SoftwareFlows.Merge.Hash);
        // the merge flow as main shipped it before its hold
        Assert.Equal("3ea9bf7b75a6e9f4", PreviousFlows.MergeBeforeHold.Hash);
        Assert.Equal(ShippedDefinitionHashes.Of(DefinitionKind.Flow, "refine"), SoftwareFlows.Refine.Hash);
        // the refine flow as main shipped it before its challenge and its person's step
        Assert.Equal("234c40c4476b19d7", PreviousFlows.RefineBeforeChallenge.Hash);
    }

    /// <summary>The merge flow run's position once a person answered its hold with merge: at its gated merge's first visit.</summary>
    private static FlowRunPosition PastTheHold(Flow merge)
    {
        FlowRunPosition start = Interpreter.Start(merge);
        using JsonDocument answered = JsonDocument.Parse("""{"verdict":"done","systemStep":"wait-for-human","answer":"merge"}""");
        FlowRunMove move = Interpreter.Decide(merge, start, answered);
        Assert.Equal(new FlowRunMove.GoTo("gated-merge"), move);
        return Interpreter.Apply(merge, start, (FlowRunMove.GoTo)move);
    }

    /// <summary>The visit cap on the merge's worktree step's transition to the rebase, which bounds the rebase laps.</summary>
    private static FlowTransition RebaseLapCap(Flow merge)
    {
        FlowTransition behind = merge.Step("gated-merge")!.Transitions.Single(t => t.Value.GetString() == "behind");
        return Assert.Single(merge.Step(behind.Target)!.Transitions);
    }

    [Fact]
    public void The_merge_flows_pending_cap_pauses_the_flow_run_once_spent_rather_than_waiting_again()
    {
        Flow merge = SoftwareFlows.Merge;
        int cap = SoftwareFlows.MergePendingCap;
        FlowRunPosition position = PastTheHold(merge);
        using JsonDocument pending = JsonDocument.Parse("""{"verdict":"pending"}""");
        using JsonDocument done = JsonDocument.Parse("""{"verdict":"done"}""");

        for (int lap = 1; lap <= cap; lap++)
        {
            FlowRunMove wait = Interpreter.Decide(merge, position, pending);
            // lap {lap} is within the pending cap
            Assert.Equal(new FlowRunMove.GoTo("wait-for-checks"), wait);
            position = Interpreter.Apply(merge, position, (FlowRunMove.GoTo)wait);
            FlowRunMove again = Interpreter.Decide(merge, position, done);
            Assert.Equal(new FlowRunMove.GoTo("gated-merge"), again);
            position = Interpreter.Apply(merge, position, (FlowRunMove.GoTo)again);
        }

        Assert.Contains($"visit cap of {cap}", Assert.IsType<FlowRunMove.Pause>(Interpreter.Decide(merge, position, pending)).Reason, StringComparison.Ordinal);
        using JsonDocument merged = JsonDocument.Parse("""{"verdict":"merged"}""");
        // a merge on the lap's last visit ends the flow run
        Assert.Equal(new FlowRunMove.End("merged"), Interpreter.Decide(merge, position, merged));
    }

    [Fact]
    public void A_merge_on_the_hundredth_resume_after_the_lap_pauses_still_ends_the_flow_run()
    {
        Flow merge = SoftwareFlows.Merge;
        int visits = SoftwareFlows.MergePendingCap + SoftwareFlows.MergeResumes;
        FlowRunPosition position = new(
            "gated-merge",
            ImmutableDictionary.Create<string, int>(StringComparer.Ordinal)
                .SetItem("gated-merge", visits)
                .SetItem("wait-for-checks", SoftwareFlows.MergePendingCap),
            0);
        using JsonDocument pending = JsonDocument.Parse("""{"verdict":"pending"}""");
        using JsonDocument merged = JsonDocument.Parse("""{"verdict":"merged"}""");

        // a resume past the lap looks once and pauses while checks still run
        Assert.IsType<FlowRunMove.Pause>(Interpreter.Decide(merge, position, pending));
        Assert.Equal(new FlowRunMove.End("merged"), Interpreter.Decide(merge, position, merged));
        Assert.True(Interpreter.CanFireAtNextVisit(merge.Step("gated-merge")!, visits - 1));
    }

    [Fact]
    public void The_review_on_assignment_flow_checks_the_pull_request_out_then_runs_the_confined_reviewer_and_closes_the_review_as_reviewed_on_either_verdict()
    {
        Flow review = SoftwareFlows.ReviewOnAssignment;

        Assert.Equal(["review"], review.Accepts);
        Assert.Equal(["pull-request-diff", "review"], review.Steps.Select(s => s.Name));
        Assert.Equal(SoftwareSteps.PullRequestDiff, review.First!.SystemStep);
        Assert.Equal("review", Next(review, "pull-request-diff", "done"));
        Assert.Equal(["done"], review.First.Transitions.Select(t => t.Value.GetString()));

        FlowStep step = review.Step("review")!;
        Assert.Equal(("reviewer-assigned", "review"), (step.Agent, step.AnswerSchema));
        Assert.Equal(["clean", "not-clean"], step.Transitions.Select(t => t.Value.GetString()));
        // both verdicts end the flow run with the flow's own outcome, and the flow closes the parcel as reviewed
        Assert.All(step.Transitions, t => Assert.Equal((Flow.End, null, null), (t.Target, t.Outcome, t.Closes)));
        Assert.Equal(("report-produced", "reviewed"), (review.Outcome, review.Closes));
        Assert.Equal(["reviewed"], review.ClosingResolutions);
        Assert.Contains("reviewed", SoftwareTypes.Review.Resolutions);
        Assert.Empty(step.Sources);
        Assert.Null(review.Follow);
    }

    [Fact]
    public void The_refine_flow_checks_the_task_then_challenges_a_ready_task_and_pauses_for_a_person_on_every_verdict()
    {
        Flow refine = SoftwareFlows.Refine;

        Assert.Equal(["checkout", "refine", "challenge", "decide"], refine.Steps.Select(s => s.Name));
        Assert.Equal(SoftwareSteps.Checkout, refine.First!.SystemStep);
        Assert.Equal("refine", Next(refine, "checkout", "done"));

        FlowStep step = refine.Step("refine")!;
        Assert.Equal(("refine", "refine"), (step.Agent, step.AnswerSchema));
        Assert.Equal(["objective", "criteria", "non-goals"], step.Fields);
        Assert.Equal([new FlowSource { Origin = true }], step.Sources);
        // ready goes on to the challenge, and not-ready straight to the person
        Assert.Equal(["ready", "not-ready"], step.Transitions.Select(t => t.Value.GetString()));
        Assert.Equal("challenge", Next(refine, "refine", "ready"));
        Assert.Equal("decide", Next(refine, "refine", "not-ready"));

        FlowStep challenge = refine.Step("challenge")!;
        Assert.Equal(("challenger", "challenge"), (challenge.Agent, challenge.AnswerSchema));
        Assert.Equal(["objective", "criteria", "non-goals"], challenge.Fields);
        Assert.Equal(["clean", "not-clean"], challenge.Transitions.Select(t => t.Value.GetString()));
        Assert.Equal("decide", Next(refine, "challenge", "clean"));
        Assert.Equal("decide", Next(refine, "challenge", "not-clean"));

        // no transition of either agent step ends the flow run, so one past checkout ends only through the person or a stop
        Assert.All(step.Transitions.Concat(challenge.Transitions), t => Assert.NotEqual(Flow.End, t.Target));
        Assert.All(refine.First.Transitions, t => Assert.NotEqual(Flow.End, t.Target));

        FlowStep decide = refine.Step("decide")!;
        Assert.Equal(CoreSystemSteps.WaitForHuman, decide.SystemStep);
        Assert.Equal(["lever"], decide.Arguments.Keys);
        Assert.Equal(
            [(WaitForHumanAnswer.Field, "finish", Flow.End), (WaitForHumanAnswer.Field, "recheck", "checkout")],
            decide.Transitions.Select(t => (t.Field, t.Value.GetString(), t.Target)));
        // the ending answer leaves the task at its stage: it closes nothing and the flow closes nothing
        FlowTransition finish = decide.Transitions.Single(t => t.Value.GetString() == "finish");
        Assert.Equal((null, null, null), (finish.Outcome, finish.Closes, refine.Closes));
        Assert.Equal(["refined"], refine.EndOutcomes);
        Assert.Empty(refine.ClosingResolutions);
    }

    [Fact]
    public void The_refine_flow_never_moves_the_task_sets_its_fields_or_starts_a_build_flow()
    {
        Flow refine = SoftwareFlows.Refine;

        Assert.DoesNotContain(refine.Steps, s => s.SystemStep is CoreSystemSteps.MoveParcel or CoreSystemSteps.SetField);
        Assert.Null(refine.Follow);
        Assert.DoesNotContain(SoftwareFlows.All, f => f.Follow?.Flow == refine.Name);
    }

    /// <summary>The agent steps a refine flow run may perform again after a resume, each one more spawn, without an accepted recheck pausing on the spawn cap.</summary>
    private const int RefineRespawns = 3;

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(RefineRespawns)]
    public void Every_accepted_recheck_of_the_refine_flow_runs_both_agent_steps_without_pausing_on_a_visit_cap_or_the_spawn_cap(int respawns)
    {
        Flow refine = SoftwareFlows.Refine;
        FlowStep decide = refine.Step("decide")!;
        FlowTransition finish = decide.Transitions.Single(t => t.Value.GetString() == "finish");
        FlowTransition recheck = decide.Transitions.Single(t => t.Value.GetString() == "recheck");
        int c = recheck.VisitCap;

        // the re-check is accepted at the step's first visit and refused at visit c + 1, and the ending answer at every visit
        Assert.True(c >= 1);
        Assert.True(Interpreter.Allows(recheck, c));
        Assert.False(Interpreter.Allows(recheck, c + 1));
        Assert.True(finish.VisitCap >= c + 1);
        // the checkout and each agent step are visited at most c + 1 times, and each visit's transitions fire
        Assert.All(
            refine.Step("checkout")!.Transitions.Concat(refine.Step("refine")!.Transitions).Concat(refine.Step("challenge")!.Transitions),
            t => Assert.True(t.VisitCap >= c + 1, $"{t.Value} to {t.Target}"));
        // each of the c + 1 passes spawns at most two agents, and the cap leaves room for agent steps performed again after a resume
        Assert.True(refine.SpawnCap >= 2 * (c + 1) + RefineRespawns);

        // walked as the interpreter routes it: every pass checks the primary branch out, then answers ready then not-clean, the most a pass spawns
        using JsonDocument done = JsonDocument.Parse("""{"verdict":"done"}""");
        using JsonDocument ready = JsonDocument.Parse("""{"verdict":"ready"}""");
        using JsonDocument notClean = JsonDocument.Parse("""{"verdict":"not-clean"}""");
        FlowRunPosition position = Interpreter.Start(refine);
        for (int visit = 1; visit <= c + 1; visit++)
        {
            Assert.Equal(("checkout", visit), (position.Step, position.VisitsTo("checkout")));
            position = Interpreter.Apply(refine, position, Assert.IsType<FlowRunMove.GoTo>(Interpreter.Decide(refine, position, done)));
            Assert.Equal(("refine", visit), (position.Step, position.VisitsTo("refine")));
            // a resume of the first pass's refine step spawns it again for the same visit, as FlowRun.Apply counts AgentStepRespawned
            position = visit == 1
                ? position with { Spawns = position.Spawns + respawns }
                : position;
            position = Interpreter.Apply(refine, position, Assert.IsType<FlowRunMove.GoTo>(Interpreter.Decide(refine, position, ready)));
            Assert.Equal("challenge", position.Step);
            position = Interpreter.Apply(refine, position, Assert.IsType<FlowRunMove.GoTo>(Interpreter.Decide(refine, position, notClean)));
            Assert.Equal(("decide", visit), (position.Step, position.VisitsTo("decide")));

            IReadOnlyList<string> accepted = WaitForHumanAnswer.Accepted(refine, decide, visit, position.Spawns);
            if (visit <= c)
            {
                Assert.Equal(["finish", "recheck"], accepted);
                using JsonDocument again = AnswerOf("recheck");
                position = Interpreter.Apply(refine, position, Assert.IsType<FlowRunMove.GoTo>(Interpreter.Decide(refine, position, again)));
            }
            else
            {
                Assert.Equal(["finish"], accepted);
                Assert.NotNull(WaitForHumanAnswer.Refusal(refine, decide, visit, position.Spawns, "recheck"));
                using JsonDocument end = AnswerOf("finish");
                Assert.Equal(new FlowRunMove.End("refined"), Interpreter.Decide(refine, position, end));
            }
        }
    }

    [Fact]
    public void A_recheck_answered_at_the_spawn_cap_is_accepted_and_runs_the_checkout_and_the_flow_run_then_pauses_on_the_spawn_cap_before_the_refine_step_spawns()
    {
        Flow refine = SoftwareFlows.Refine;
        FlowStep decide = refine.Step("decide")!;
        using JsonDocument done = JsonDocument.Parse("""{"verdict":"done"}""");
        using JsonDocument ready = JsonDocument.Parse("""{"verdict":"ready"}""");
        using JsonDocument notClean = JsonDocument.Parse("""{"verdict":"not-clean"}""");
        FlowRunPosition position = Interpreter.Start(refine);
        position = Interpreter.Apply(refine, position, Assert.IsType<FlowRunMove.GoTo>(Interpreter.Decide(refine, position, done)));
        position = Interpreter.Apply(refine, position, Assert.IsType<FlowRunMove.GoTo>(Interpreter.Decide(refine, position, ready)));
        position = Interpreter.Apply(refine, position, Assert.IsType<FlowRunMove.GoTo>(Interpreter.Decide(refine, position, notClean)));
        // agent steps performed again after resumes have brought the flow run's spawns to its cap, as FlowRunDecider.Respawn allows
        position = position with { Spawns = refine.SpawnCap };
        Assert.Equal(("decide", 1), (position.Step, position.VisitsTo("decide")));

        // the person's step accepts the recheck, since its target is the checkout, a system step that spawns nothing
        Assert.Equal(["finish", "recheck"], WaitForHumanAnswer.Accepted(refine, decide, 1, position.Spawns));
        using JsonDocument recheck = AnswerOf("recheck");
        position = Interpreter.Apply(refine, position, Assert.IsType<FlowRunMove.GoTo>(Interpreter.Decide(refine, position, recheck)));
        Assert.Equal(("checkout", 2), (position.Step, position.VisitsTo("checkout")));

        // the checkout runs, and its done pauses the flow run on the spawn cap rather than going to the refine step
        FlowRunMove.Pause paused = Assert.IsType<FlowRunMove.Pause>(Interpreter.Decide(refine, position, done));
        Assert.Equal($"Flow 'refine' reached its spawn cap of {refine.SpawnCap}; going to agent step 'refine' would spawn another agent.", paused.Reason);
    }

    /// <summary>The result a wait-for-human step records for a person's <paramref name="answer"/>.</summary>
    private static JsonDocument AnswerOf(string answer) =>
        JsonDocument.Parse($$"""{"verdict":"done","systemStep":"{{CoreSystemSteps.WaitForHuman}}","{{WaitForHumanAnswer.Field}}":"{{answer}}"}""");

    [Fact]
    public void The_refine_flows_lever_names_both_answers_and_sends_the_person_to_the_fields_and_to_the_move_that_publishes()
    {
        string lever = SoftwareFlows.Refine.Step("decide")!.Arguments["lever"].GetString()!;

        Assert.Contains("--answer finish", lever, StringComparison.Ordinal);
        Assert.Contains("--answer recheck", lever, StringComparison.Ordinal);
        Assert.Contains("Read the task's objective, criteria, and non-goals as they stand", lever, StringComparison.Ordinal);
        Assert.Contains("not only the two verdicts", lever, StringComparison.Ordinal);
        Assert.Contains("You may revise those fields with coa parcel set while this flow run is paused", lever, StringComparison.Ordinal);
        Assert.Contains("the checkout step checks the primary branch out again as it stands when the recheck runs, then the refine step runs again on the task's current fields", lever, StringComparison.Ordinal);
        Assert.Contains("a field changed after that answer is not checked again", lever, StringComparison.Ordinal);
        Assert.Contains("Once the flow run has ended, coa parcel move <task> build is the publish that starts the build flow", lever, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", lever, StringComparison.Ordinal);
    }

    [Fact]
    public void The_refine_flows_budget_and_spawn_cap_are_the_discovery_flows_rate_for_each_agent_it_may_spawn()
    {
        Flow refine = SoftwareFlows.Refine;

        Assert.Equal((15m, 9), (refine.Budget, refine.SpawnCap));
        // the discovery flow allows 5 dollars for its 3 spawns, and the refine flow the same for each of its own
        Assert.Equal(SoftwareFlows.Discovery.Budget / SoftwareFlows.Discovery.SpawnCap, refine.Budget / refine.SpawnCap);
    }

    [Fact]
    public void Every_shipped_flow_declares_a_budget_and_a_spawn_cap_and_hashes_distinctly()
    {
        Assert.All(SoftwareFlows.All, f => Assert.True(f.Budget > 0 && f.SpawnCap > 0));
        Assert.Equal(SoftwareFlows.All.Count, SoftwareFlows.All.Select(f => f.Hash).Distinct().Count());
        Assert.Equal(SoftwareFlows.All.Select(f => f.Hash), SoftwareDefinitions.Flows.Select(d => d.ContentHash));
    }

    [Fact]
    public void The_shipped_content_reads_back_to_the_same_flow()
    {
        foreach (ModuleDefinition shipped in SoftwareDefinitions.Flows)
        {
            Assert.Equal(DefinitionKind.Flow, shipped.Kind);
            Assert.Equal(shipped.ContentHash, Flow.FromJson(shipped.Content).Hash);
        }
    }
}
