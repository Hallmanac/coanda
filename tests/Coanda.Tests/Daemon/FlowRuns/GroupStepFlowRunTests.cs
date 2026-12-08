using System.Text.Json;
using System.Text.Json.Nodes;
using Coanda.Cli;
using Coanda.Cli.Commands;
using Coanda.Core;
using Coanda.Core.Agents;
using Coanda.Core.Definitions;
using Coanda.Core.Definitions.Events;
using Coanda.Core.FlowRuns;
using Coanda.Core.FlowRuns.Events;
using Coanda.Core.Flows;
using Coanda.Core.Registry;
using Coanda.Core.Types;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Attention;
using Coanda.Daemon.Executors;
using Coanda.Daemon.FlowRuns;
using Coanda.Daemon.Store;
using Coanda.Daemon.SystemSteps;
using Fisher;
using JasperFx.Events;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Daemon.FlowRuns;

/// <summary>
/// A group step in a flow run on the scripted executor: its members run at the same time, each answer is recorded
/// on its own visit, the group routes on the joined result, and every pause at a group resumes only what is left.
/// </summary>
public sealed class GroupStepFlowRunTests
{
    private const string Project = "alpha";
    private const string Adversarial = "adversarial-review";
    private const string Conformance = "conformance-review";
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>The type the flows run on: the task type's unowned fields, bound to no flow.</summary>
    private static readonly ParcelType Source = SoftwareTypes.UnownedTask with { Name = "source", FlowBindings = [] };

    private static FlowTransition On(string field, string value, string target, int cap = 2, string? outcome = null) =>
        new() { Field = field, Value = FlowValue.Of(value), VisitCap = cap, Target = target, Outcome = outcome };

    private static FlowStep Member(string name, string agent, string schema = "review") => new() { Name = name, Agent = agent, AnswerSchema = schema };

    /// <summary>
    /// A build, a group of the two shipped reviewers joined on their verdict, and a fix that reads one reviewer and
    /// the group; alike and clean ends as reviewed, and a mixed result goes to the fix, which ends as fixed.
    /// </summary>
    private static Flow Reviewing(int spawnCap = 8) => new()
    {
        Name = "reviewing",
        Accepts = [Source.Name],
        Outcome = "reviewed",
        Budget = 10m,
        SpawnCap = spawnCap,
        Steps =
        [
            new FlowStep { Name = "build", Agent = "build", AnswerSchema = "build", Transitions = [On("verdict", "done", "reviews")] },
            new FlowStep
            {
                Name = "reviews",
                Members = [Adversarial, Conformance],
                Join = "verdict",
                Transitions = [On("verdict", "clean", Flow.End), On("settled", "mixed", "fix")],
            },
            Member(Adversarial, "reviewer-adversarial"),
            Member(Conformance, "reviewer-conformance"),
            new FlowStep
            {
                Name = "fix",
                Agent = "fix",
                AnswerSchema = "fix",
                Sources = [new FlowSource { Step = Conformance }, new FlowSource { Step = "reviews" }],
                Transitions = [On("verdict", "done", Flow.End, outcome: "fixed")],
            },
        ],
    };

    private static ScriptEntry Review(string verdict, int ordinal, char hash = '\0') => Scripts.Answer(verdict, ordinal) with
    {
        Hashes = hash == '\0' ? null : new SessionFileHashes(Hash(hash), Hash((char)(hash + 1))),
    };

    private static ScriptEntry NoAnswer(int ordinal, char hash = '\0') =>
        new("not an answer", $"/transcripts/{ordinal}.jsonl", Scripts.Usage(ordinal), hash == '\0' ? null : new SessionFileHashes(Hash(hash), Hash((char)(hash + 1))));

    private static string Hash(char c) => FileHash.Prefix + new string(c, 64);

    [Fact]
    public async Task Both_members_run_and_a_mixed_join_routes_to_the_fix_which_reads_a_member_and_the_group()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["build"] = [Scripts.Answer("done", 1)],
            ["reviewer-adversarial"] = [Review("clean", 2)],
            ["reviewer-conformance"] = [Review("not-clean", 3)],
            ["fix"] = [Scripts.Answer("done", 4)],
        });
        await using RunningDaemon daemon = await StartAsync(temp, executor);
        using var client = new DaemonClient(temp.Home);
        Guid flowRunId = await StartAsync(daemon, client, Reviewing());

        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");

        Assert.Equal("fixed", ended.Outcome);
        Assert.Equal(["build", "reviews", Adversarial, Conformance, "fix"], ended.Steps.Select(s => s.Step));
        // the members launch together, in whichever order their launches reach the executor
        Assert.Equal(["build", "fix"], [executor.Spawns[0].Agent, executor.Spawns[^1].Agent]);
        Assert.Equal(["reviewer-adversarial", "reviewer-conformance"], executor.Spawns.Skip(1).Take(2).Select(s => s.Agent).Order(StringComparer.Ordinal));
        Assert.Equal([null, null, "reviews", "reviews", null], ended.Steps.Select(s => s.Group));
        Assert.Equal("group-step", ended.Steps[1].Kind);
        Assert.Equal("clean", ended.Steps[2].Answer?.GetProperty("verdict").GetString());
        Assert.Equal("not-clean", ended.Steps[3].Answer?.GetProperty("verdict").GetString());
        JsonElement joined = ended.Steps[1].Result ?? throw new InvalidOperationException("The group recorded no result.");
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse("""{"settled":"mixed","adversarial-review":"clean","conformance-review":"not-clean"}"""), JsonNode.Parse(joined.GetRawText())));
        Assert.Equal(4, ended.Spawns);
        Assert.Equal(0.5m, ended.Steps[2].Cost);
        Assert.Equal(0.75m, ended.Steps[3].Cost);

        // a step outside the group reads a member's latest answer by its step name and the group's latest joined result by its name
        string fix = Assert.Single(executor.Spawns, s => s.Agent == "fix").Context;
        Assert.Contains("\"verdict\":\"not-clean\"", fix, StringComparison.Ordinal);
        Assert.Contains("\"settled\":\"mixed\"", fix, StringComparison.Ordinal);
        Assert.Contains($"`{Conformance}`:", fix, StringComparison.Ordinal);
        Assert.Contains("`reviews`:", fix, StringComparison.Ordinal);

        // coa flow-run show lists each member under its group with that member's own cost
        IReadOnlyList<string> shown = FlowRunRendering.Show(ended);
        int group = shown.ToList().FindIndex(line => line.StartsWith("  reviews  group-step", StringComparison.Ordinal));
        Assert.True(group > 0, string.Join('\n', shown));
        Assert.StartsWith($"    {Adversarial}  agent-step reviewer-adversarial  verdict=clean", shown[group + 1], StringComparison.Ordinal);
        Assert.EndsWith("member cost $0.50", shown[group + 1], StringComparison.Ordinal);
        Assert.Equal($"    model {SoftwareAgents.ReviewerAdversarial.Model}", shown[group + 2]);
        Assert.StartsWith($"    {Conformance}  agent-step reviewer-conformance  verdict=not-clean", shown[group + 3], StringComparison.Ordinal);
        Assert.EndsWith("member cost $0.75", shown[group + 3], StringComparison.Ordinal);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task Both_members_answering_clean_joins_alike_and_routes_on_the_shared_value()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["build"] = [Scripts.Answer("done", 1)],
            ["reviewer-adversarial"] = [Review("clean", 2)],
            ["reviewer-conformance"] = [Review("clean", 3)],
        });
        await using RunningDaemon daemon = await StartAsync(temp, executor);
        using var client = new DaemonClient(temp.Home);
        Guid flowRunId = await StartAsync(daemon, client, Reviewing());

        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");

        Assert.Equal("reviewed", ended.Outcome);
        JsonElement joined = ended.Steps[1].Result ?? throw new InvalidOperationException("The group recorded no result.");
        Assert.Equal("alike", joined.GetProperty("settled").GetString());
        Assert.Equal("clean", joined.GetProperty("verdict").GetString());
        Assert.DoesNotContain(executor.Spawns, s => s.Agent == "fix");
        // each member session is stopped once its answer is in hand
        Assert.Equal(3, executor.Stops.Count);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_member_with_no_valid_answer_lets_the_next_run_and_a_resume_runs_only_it_again_on_the_same_visit()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["build"] = [Scripts.Answer("done", 1)],
            ["reviewer-adversarial"] = [NoAnswer(2), NoAnswer(3, 'a'), Review("clean", 5)],
            ["reviewer-conformance"] = [Review("clean", 4)],
        });
        await using RunningDaemon daemon = await StartAsync(temp, executor);
        using var client = new DaemonClient(temp.Home);
        Guid flowRunId = await StartAsync(daemon, client, Reviewing());

        FlowRunView paused = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "paused");

        Assert.Equal("reviews", paused.CurrentStep);
        Assert.StartsWith($"Group step 'reviews' has no answer from member '{Adversarial}' (", paused.PauseReason, StringComparison.Ordinal);
        Assert.Equal(FlowRunLevers.MembersAgain("reviews", [Adversarial]), paused.Lever);
        // the sibling of the member with no answer still ran
        Assert.Equal(["build", "reviewer-adversarial", "reviewer-conformance"], executor.Spawns.Select(s => s.Agent).Order(StringComparer.Ordinal));
        FlowRunStepView unanswered = paused.Steps[2];
        Assert.Null(unanswered.Answer);
        Assert.NotNull(unanswered.Unanswered);
        // the member keeps both attempts' usage and its kept files' hashes on its own visit
        Assert.Equal(Scripts.Usage(2).CostUsd + Scripts.Usage(3).CostUsd, unanswered.Cost);
        Assert.Equal((Hash('a'), Hash('b')), (unanswered.PromptHash, unanswered.TranscriptHash));
        Assert.Null(paused.PauseUsage);

        // the attention entry for a pause inside a group names the group
        AttentionEntry attention = Assert.Single(
            await daemon.Services.GetRequiredService<AttentionService>().ListAsync(Principal.LocalOwner, Project, None), a => a.FlowRunId == flowRunId);
        Assert.Equal("reviews", attention.Step);

        DomainException withAnswer = await Assert.ThrowsAsync<DomainException>(() => FlowRunDriver.ResumeAsync(client, Project, flowRunId, null, "clean"));
        Assert.Contains("a resume at a group takes no answer", withAnswer.Message, StringComparison.Ordinal);
        await FlowRunDriver.ResumeAsync(client, Project, flowRunId, "Try the reviewer again.");
        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");

        Assert.Equal("reviewed", ended.Outcome);
        Assert.Equal("reviewer-adversarial", executor.Spawns[^1].Agent);
        Assert.Equal(4, executor.Spawns.Count);
        // the same visit: no second group or member entry, one more spawn for the member run again
        Assert.Equal(["build", "reviews", Adversarial, Conformance], ended.Steps.Select(s => s.Step));
        Assert.Equal(4, ended.Spawns);
        Assert.Equal("clean", ended.Steps[2].Answer?.GetProperty("verdict").GetString());
        Assert.Equal(Scripts.Usage(2).CostUsd + Scripts.Usage(3).CostUsd + Scripts.Usage(5).CostUsd, ended.Steps[2].Cost);

        await using (IQuerySession session = daemon.Services.GetRequiredService<IDocumentStore>().QuerySession(Project))
        {
            IReadOnlyList<IEvent> events = await session.Events.FetchStreamAsync(flowRunId, token: None);
            AssertRefusedByABuildWithoutGroups(daemon, events);
        }

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_member_whose_join_field_is_missing_pauses_the_group_naming_it_and_routes_nowhere_until_a_resume_enters_the_group_again()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["build"] = [Scripts.Answer("done", 1)],
            ["reviewer-adversarial"] = [Review("clean", 2), Review("clean", 4)],
            ["reviewer-conformance"] = [Review("clean", 3), Review("clean", 5)],
        });
        await using RunningDaemon daemon = await StartAsync(temp, executor);
        using var client = new DaemonClient(temp.Home);
        Flow flow = Reviewing();
        flow = flow with { Steps = [.. flow.Steps.Select(s => s.Name == "reviews" ? s with { Join = "findings" } : s)] };
        Guid flowRunId = await StartAsync(daemon, client, flow);

        FlowRunView paused = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "paused");

        Assert.Equal("reviews", paused.CurrentStep);
        Assert.Equal(
            $"Group step 'reviews' of flow 'reviewing' cannot join: the answer of member '{Adversarial}' holds no 'findings', the field the group joins on, so the group routes nowhere.",
            paused.PauseReason);
        Assert.Null(paused.Steps[1].Result);

        await FlowRunDriver.ResumeAsync(client, Project, flowRunId, null);
        FlowRunView again = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "paused");

        // the resume entered the group as a new visit, with both members run again
        Assert.Equal(["build", "reviews", Adversarial, Conformance, "reviews", Adversarial, Conformance], again.Steps.Select(s => s.Step));
        Assert.Equal(5, again.Spawns);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_resume_of_a_persons_pause_between_the_last_answer_and_the_join_joins_the_recorded_answers_and_launches_no_member()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["build"] = [Scripts.Answer("done", 1)],
            ["reviewer-adversarial"] = [Review("clean", 2)],
            ["reviewer-conformance"] = [Review("clean", 3)],
        });
        using var person = new DaemonClient(temp.Home);
        int joins = 0;
        await using RunningDaemon daemon = await StartAsync(temp, new DaemonOptions
        {
            Executor = executor,
            // a person pauses the flow run once every member has answered and before the first join is recorded
            FlowRunJoining = async (flowRunId, _) =>
            {
                if (Interlocked.Increment(ref joins) == 1)
                {
                    await FlowRunDriver.PauseAsync(person, Project, flowRunId, "A person pauses it.");
                }
            },
        });
        Guid flowRunId = await StartAsync(daemon, person, Reviewing());

        // the pass whose join the pause refused has finished with it before the resume, so the refusal cannot pause the resumed run
        FlowRunView paused = await PausedAndIdleAsync(person, flowRunId);
        Assert.Equal("A person pauses it.", paused.PauseReason);
        Assert.Null(paused.Steps[1].Result);
        Assert.All(paused.Steps.Where(s => s.Group is not null), member => Assert.NotNull(member.Answer));

        await AssertJoinedOnResumeAsync(person, executor, flowRunId);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_resume_of_the_daemons_pause_after_the_join_failed_to_record_twice_joins_the_recorded_answers_and_launches_no_member()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["build"] = [Scripts.Answer("done", 1)],
            ["reviewer-adversarial"] = [Review("clean", 2)],
            ["reviewer-conformance"] = [Review("clean", 3)],
        });
        int joins = 0;
        await using RunningDaemon daemon = await StartAsync(temp, new DaemonOptions
        {
            Executor = executor,
            FlowRunCheckInterval = TimeSpan.FromMilliseconds(200),
            // the join fails to record as a store failure would, on the first pass and on the check's pass after it
            FlowRunJoining = (_, _) => Interlocked.Increment(ref joins) <= 2
                ? throw new IOException("the store failed")
                : Task.CompletedTask,
        });
        using var client = new DaemonClient(temp.Home);
        Guid flowRunId = await StartAsync(daemon, client, Reviewing());

        FlowRunView paused = await PausedAndIdleAsync(client, flowRunId);
        Assert.Contains("the store failed", paused.PauseReason, StringComparison.Ordinal);
        Assert.Equal(2, Volatile.Read(ref joins));
        Assert.Null(paused.Steps[1].Result);

        await AssertJoinedOnResumeAsync(client, executor, flowRunId);

        await daemon.StopAsync(None);
    }

    /// <summary>Waits until the flow run is paused and no worker is still advancing it, and returns it as it then reads.</summary>
    private static async Task<FlowRunView> PausedAndIdleAsync(DaemonClient client, Guid flowRunId)
    {
        FlowRunView? read = null;
        await FlowRunDriver.UntilAsync(
            async () => (read = await FlowRunDriver.ShowAsync(client, Project, flowRunId)) is { Status: "paused", Working: false },
            "the flow run is paused and its worker has finished");
        return read ?? throw new InvalidOperationException("No flow run.");
    }

    /// <summary>
    /// Resumes the flow run paused at the group of <see cref="Reviewing"/> with both members answered clean and no join
    /// recorded, and asserts the resume joined those answers on the same visit and routed on the join to the end, with
    /// no member launched again.
    /// </summary>
    private static async Task AssertJoinedOnResumeAsync(DaemonClient client, ScriptedExecutor executor, Guid flowRunId)
    {
        int launched = executor.Spawns.Count;
        await FlowRunDriver.ResumeAsync(client, Project, flowRunId, null);
        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");

        Assert.Equal("reviewed", ended.Outcome);
        Assert.Equal(["build", "reviews", Adversarial, Conformance], ended.Steps.Select(s => s.Step));
        Assert.Equal("alike", ended.Steps[1].Result?.GetProperty("settled").GetString());
        Assert.Equal("clean", ended.Steps[1].Result?.GetProperty("verdict").GetString());
        Assert.Equal(launched, executor.Spawns.Count);
        Assert.Equal(3, ended.Spawns);
    }

    [Fact]
    public async Task A_member_whose_launched_agent_holds_the_edit_tool_pauses_before_its_launch_naming_the_member_and_the_agent()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["build"] = [Scripts.Answer("done", 1)],
            ["reviewer-adversarial"] = [Review("clean", 2)],
        });
        await using RunningDaemon daemon = await StartAsync(temp, executor);
        using var client = new DaemonClient(temp.Home);
        Flow flow = Reviewing();
        flow = flow with { Steps = [.. flow.Steps.Select(s => s.Name == Conformance ? Member(Conformance, "build", "build") : s)] };
        Guid flowRunId = await StartAsync(daemon, client, flow);

        FlowRunView paused = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "paused");

        Assert.Equal(
            $"Member '{Conformance}' of group step 'reviews' would launch agent 'build' (version {SoftwareAgents.Build.Hash}), which holds the edit tool; a group member's agent holds no edit tool, so it was not launched.",
            paused.PauseReason);
        Assert.Equal(FlowRunLevers.EditToolHeld(Conformance, "build"), paused.Lever);
        // every member's agent is resolved before any member launches, so neither the member holding edit nor the
        // reviewer beside it, which holds shell and no edit tool, launched
        Assert.Equal(["build"], executor.Spawns.Select(s => s.Agent));
        Assert.Null(paused.Steps[2].AgentHash);
        Assert.Null(paused.Steps[3].AgentHash);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_group_whose_members_the_spawn_cap_cannot_cover_pauses_before_any_member_is_entered()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["reviewer-adversarial"] = [Review("clean", 1)],
            ["reviewer-conformance"] = [Review("clean", 2)],
        });
        await using RunningDaemon daemon = await StartAsync(temp, executor);
        using var client = new DaemonClient(temp.Home);
        Flow flow = Reviewing(spawnCap: 1);
        flow = flow with { Steps = [.. flow.Steps.Skip(1)] };
        Guid flowRunId = await StartAsync(daemon, client, flow);

        FlowRunView paused = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "paused");

        Assert.Equal(
            "Flow 'reviewing' has spawned 0 of its spawn cap of 1 agents; group step 'reviews' would spawn 2 more, so it launches none of them.",
            paused.PauseReason);
        Assert.Equal(FlowRunLevers.SpawnCapReached("reviewing"), paused.Lever);
        Assert.Equal(["reviews"], paused.Steps.Select(s => s.Step));
        Assert.Equal(0, paused.Spawns);
        Assert.Empty(executor.Spawns);

        await using (IQuerySession session = daemon.Services.GetRequiredService<IDocumentStore>().QuerySession(Project))
        {
            IReadOnlyList<IEvent> events = await session.Events.FetchStreamAsync(flowRunId, token: None);
            Assert.Equal(["reviews", "reviews"], events.Select(e => e.Data switch
            {
                FlowRunStarted started => started.FirstStepMembers is null ? null : started.FirstStep,
                FlowRunPaused pause => pause.Group,
                _ => null,
            }));
            AssertRefusedByABuildWithoutGroups(daemon, events);
        }

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_restart_mid_group_reattaches_the_running_member_and_runs_no_answered_member_again()
    {
        using var temp = new TemporaryHome();
        var scripted = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["build"] = [Scripts.Answer("done", 1)],
            ["reviewer-adversarial"] = [Review("clean", 2)],
            ["reviewer-conformance"] = [Review("clean", 3)],
        });
        ScriptedHold conformance = scripted.Hold("reviewer-conformance");
        Guid flowRunId;
        await using (RunningDaemon first = await StartAsync(temp, scripted))
        {
            using var client = new DaemonClient(temp.Home);
            flowRunId = await StartAsync(first, client, Reviewing());
            await TestPatience.WithinAsync(patience => conformance.WaitingAsync(1, patience));
            FlowRunService flowRuns = first.Services.GetRequiredService<FlowRunService>();
            await FlowRunDriver.UntilAsync(
                async () => (await flowRuns.ShowAsync(Principal.LocalOwner, Project, flowRunId, None)) is { } flowRun
                    && flowRun.OpenMember(Conformance)?.SessionId is not null
                    && flowRun.OpenMember(Adversarial)?.IsRecorded == true,
                "the running member's session and its sibling's answer are recorded");
            await first.StopAsync(None);
        }

        conformance.Release();
        await using RunningDaemon second = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = scripted }, None);
        using var again = new DaemonClient(temp.Home);

        FlowRunView ended = await FlowRunDriver.UntilAsync(again, Project, flowRunId, "ended");

        Assert.Equal("reviewed", ended.Outcome);
        // one launch each: the answered member did not run again, and the running one was reattached
        Assert.Equal(["build", "reviewer-adversarial", "reviewer-conformance"], scripted.Spawns.Select(s => s.Agent).Order(StringComparer.Ordinal));
        Assert.Contains(scripted.Reattaches, r => r.Handle.Agent == "reviewer-conformance");
        Assert.Equal(3, ended.Spawns);

        await second.StopAsync(None);
    }

    [Fact]
    public async Task A_group_an_import_stored_unvalidated_that_breaks_a_rule_pauses_naming_the_rule_and_enters_and_spawns_no_member()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["reviewer-adversarial"] = [Review("clean", 1)],
            ["reviewer-conformance"] = [Review("clean", 2)],
        });
        await using RunningDaemon daemon = await StartAsync(temp, executor);
        using var client = new DaemonClient(temp.Home);

        // The conformance reviewer reads its sibling's answer, which drafting refuses; the flow is stored as an import
        // stores it, never validated here.
        Flow reviewing = Reviewing();
        Flow broken = reviewing with
        {
            Steps = [.. reviewing.Steps.Skip(1).Select(step => step.Name == Conformance ? step with { Sources = [new FlowSource { Step = Adversarial }] } : step)],
        };
        string? rule = broken.GroupRefusal("reviews");
        Assert.EndsWith("a member reads neither its siblings nor its group.", rule, StringComparison.Ordinal);
        Assert.Equal(rule, Assert.Throws<DomainException>(() => broken.Validate(new HashSet<string>(StringComparer.Ordinal))).Message);
        await StoreUnvalidatedAsync(daemon.Services.GetRequiredService<IDocumentStore>(), broken);
        Guid parcelId = (await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, Source.Name, "Review a change", null), None)).Id;
        Guid flowRunId = (await FlowRunDriver.StartAsync(client, Project, parcelId, broken.Name)).Id;

        FlowRunView paused = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "paused");

        Assert.Equal(rule, paused.PauseReason);
        Assert.Equal(FlowRunLevers.GroupBroken("reviews"), paused.Lever);
        Assert.Equal(["reviews"], paused.Steps.Select(s => s.Step));
        Assert.Equal(0, paused.Spawns);
        Assert.Empty(executor.Spawns);
        await using (IQuerySession session = daemon.Services.GetRequiredService<IDocumentStore>().QuerySession(Project))
        {
            IReadOnlyList<IEvent> events = await session.Events.FetchStreamAsync(flowRunId, token: None);
            Assert.DoesNotContain(events, e => e.Data is GroupMembersEntered or AgentStepSpawned or AgentStepRespawned or AgentStepSessionOpened);
            Assert.Equal([typeof(FlowRunStarted), typeof(FlowRunPaused)], events.Select(e => e.Data.GetType()));
        }

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_members_token_resolves_to_nothing_once_its_answer_is_recorded_while_its_sibling_still_runs()
    {
        using var temp = new TemporaryHome();
        var scripted = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["build"] = [Scripts.Answer("done", 1)],
            ["reviewer-adversarial"] = [Review("clean", 2)],
            ["reviewer-conformance"] = [Review("clean", 3)],
        });
        ScriptedHold conformance = scripted.Hold("reviewer-conformance");
        await using RunningDaemon daemon = await StartAsync(temp, scripted);
        using var client = new DaemonClient(temp.Home);
        Guid flowRunId = await StartAsync(daemon, client, Reviewing());
        await TestPatience.WithinAsync(patience => conformance.WaitingAsync(1, patience));
        FlowRunService flowRuns = daemon.Services.GetRequiredService<FlowRunService>();
        await FlowRunDriver.UntilAsync(
            async () => (await flowRuns.ShowAsync(Principal.LocalOwner, Project, flowRunId, None)) is { } flowRun
                && flowRun.OpenMember(Adversarial)?.IsRecorded == true
                && flowRun.OpenMember(Conformance)?.SessionId is not null,
            "the first member's answer and the second member's session are recorded");
        SessionTokens tokens = daemon.Services.GetRequiredService<SessionTokens>();
        string TokenOf(string agent) => Assert.Single(scripted.Spawns, s => s.Agent == agent).Access?.Token ?? throw new InvalidOperationException("No access.");

        Assert.Null(await tokens.ResolveAsync(TokenOf("reviewer-adversarial"), None));
        Principal? running = await tokens.ResolveAsync(TokenOf("reviewer-conformance"), None);
        Assert.Equal(flowRunId, running?.Session?.FlowRunId);
        Assert.False(conformance.Released);

        conformance.Release();
        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");
        Assert.Equal("reviewed", ended.Outcome);
        Assert.Null(await tokens.ResolveAsync(TokenOf("reviewer-conformance"), None));

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_members_session_records_only_on_its_own_visit_and_moves_routes_or_ends_nothing()
    {
        using var temp = new TemporaryHome();
        var executor = new GatedExecutor(new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["build"] = [Scripts.Answer("done", 1)],
            ["reviewer-adversarial"] = [Review("clean", 2)],
            ["reviewer-conformance"] = [Review("clean", 3)],
        }))
        {
            FreeCollects = 1,
        };
        await using RunningDaemon daemon = await StartAsync(temp, executor);
        using var client = new DaemonClient(temp.Home);
        Guid flowRunId = await StartAsync(daemon, client, Reviewing());
        await executor.Holding.WaitAsync(TestPatience.Bound);
        FlowRunService flowRuns = daemon.Services.GetRequiredService<FlowRunService>();
        FlowRun? flowRun = null;
        await FlowRunDriver.UntilAsync(
            async () => (flowRun = await flowRuns.ShowAsync(Principal.LocalOwner, Project, flowRunId, None)) is { } read
                && read.OpenMember(Adversarial)?.SessionId is not null
                && read.OpenMember(Conformance)?.SessionId is not null,
            "both members' sessions are recorded");
        FlowRunStepEntry sibling = flowRun?.OpenMember(Conformance) ?? throw new InvalidOperationException("No sibling.");
        FlowRunStepEntry member = flowRun?.OpenMember(Adversarial) ?? throw new InvalidOperationException("No member.");
        Guid launch = member.LaunchId ?? throw new InvalidOperationException("No launch.");
        var principal = new Principal($"session:{launch}", Role.Agent, new SessionBinding(Project, flowRunId, launch));
        SessionAccess access = Assert.Single(executor.Inner.Spawns, s => s.Agent == "reviewer-adversarial").Access ?? throw new InvalidOperationException("No access.");
        Assert.Equal(principal, await daemon.Services.GetRequiredService<SessionTokens>().ResolveAsync(access.Token, None));
        JsonElement clean = JsonDocument.Parse("""{"verdict":"clean"}""").RootElement.Clone();
        Measurement spend = Scripts.Usage(1);

        string rule = $"its launch is recorded on the visit of step '{Adversarial}', so it records nothing on step '{Conformance}'.";
        DomainException answer = await Assert.ThrowsAsync<DomainException>(() => flowRuns.RecordAnswerAsync(
            principal, Project, flowRunId, Conformance, "reviewer-conformance", Ids.New(), "hash", SoftwareAgents.ReviewerConformance.Model, clean, spend, null, null, None));
        DomainException spawn = await Assert.ThrowsAsync<DomainException>(() => flowRuns.SpawnedAsync(
            principal, Project, flowRunId, Conformance, "hash", SoftwareAgents.ReviewerConformance.Model, [], None));
        DomainException session = await Assert.ThrowsAsync<DomainException>(() => flowRuns.SessionOpenedAsync(principal, Project, flowRunId, Conformance, Ids.New(), None));
        DomainException usage = await Assert.ThrowsAsync<DomainException>(() => flowRuns.RecordUsageAsync(
            principal, Project, flowRunId, Conformance, "reviewer-conformance", Ids.New(), spend, None));
        DomainException respawn = await Assert.ThrowsAsync<DomainException>(() => flowRuns.RespawnAsync(principal, Project, flowRunId, Conformance, None));

        Assert.All([answer, spawn, session, usage, respawn], refused => Assert.EndsWith(rule, refused.Message, StringComparison.Ordinal));

        // Moving, routing, or ending the flow run is the daemon's own: a member's session is refused each, whatever it names.
        string bound = SessionScope.BoundRule(new SessionBinding(Project, flowRunId, launch));
        (Func<Task> Write, string Refusal)[] daemonsOwn =
        [
            (() => flowRuns.StartStepAsync(principal, Project, flowRunId, "fix", None), "it moves its flow run to no step."),
            (() => flowRuns.StartStepAsync(principal, Project, flowRunId, "reviews", None), "it moves its flow run to no step."),
            (() => flowRuns.EndAsync(principal, Project, flowRunId, "reviewed", null, None), "it ends no flow run, its own included."),
            (() => flowRuns.RecordResultAsync(principal, Project, flowRunId, "reviews", "open-pr", clean, None),
                "it records no system step's result, since a session is an agent step's."),
            (() => flowRuns.DispatchedAsync(principal, Project, flowRunId, "reviews", None),
                "it records no system step's dispatch, since a session is an agent step's."),
            (() => flowRuns.RecordOutcomeAsync(principal, Project, flowRunId, Ids.New(), new SystemStepAnswer.Done(clean), None),
                "it records no dispatch's outcome, since a session is an agent step's and a dispatch a system step's."),
            (() => flowRuns.EnterMembersAsync(principal, Project, flowRunId, None), "it enters no group's members."),
            (() => flowRuns.JoinAsync(principal, Project, flowRunId, None), "it joins no group's answers."),
            (() => flowRuns.UnansweredAsync(principal, Project, flowRunId, Conformance, "reviewer-conformance", "Not mine.", spend, null, null, null, None),
                "it records no member's end without an answer."),
            (() => flowRuns.UnansweredAsync(principal, Project, flowRunId, Adversarial, "reviewer-adversarial", "Nor my own.", spend, null, null, null, None),
                "it records no member's end without an answer."),
        ];
        int recorded = await EventCountAsync(daemon, flowRunId);
        foreach ((Func<Task> write, string refusal) in daemonsOwn)
        {
            DomainException refused = await Assert.ThrowsAsync<DomainException>(write);
            Assert.Equal($"{bound}; {refusal}", refused.Message);
        }

        // a refused write appends nothing
        Assert.Equal(recorded, await EventCountAsync(daemon, flowRunId));
        // the sibling's visit still holds its own launch and session, and nothing the forged writes named
        FlowRun? after = await flowRuns.ShowAsync(Principal.LocalOwner, Project, flowRunId, None);
        Assert.Equal((sibling.LaunchId, sibling.SessionId), (after?.OpenMember(Conformance)?.LaunchId, after?.OpenMember(Conformance)?.SessionId));

        executor.Open();
        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");
        Assert.Equal("reviewed", ended.Outcome);
        // the member's token stopped resolving once its visit no longer expected its launch
        Assert.Null(await daemon.Services.GetRequiredService<SessionTokens>().ResolveAsync(access.Token, None));

        await daemon.StopAsync(None);
    }

    private static async Task<int> EventCountAsync(RunningDaemon daemon, Guid flowRunId)
    {
        await using IQuerySession session = daemon.Services.GetRequiredService<IDocumentStore>().QuerySession(Project);
        return (await session.Events.FetchStreamAsync(flowRunId, token: None)).Count;
    }

    /// <summary>
    /// Records <paramref name="flow"/> as published in the project's scope directly, as a ledger import records a peer's
    /// definition, so a flow drafting would refuse is held all the same.
    /// </summary>
    private static async Task StoreUnvalidatedAsync(IDocumentStore store, Flow flow)
    {
        Guid id = Ids.New();
        DateTimeOffset at = DateTimeOffset.UnixEpoch;
        var drafted = new DefinitionDrafted(
            id, DefinitionKind.Flow, flow.Name, DefinitionScope.Project, Project, 1, Flow.CanonicalJson(flow), flow.Hash, null, "owner", at);
        await using IDocumentSession session = store.LightweightSession(Project);
        session.Events.StartStream<Definition>(id, drafted, new DefinitionPublished(id, "owner", at));
        await session.SaveChangesAsync(None);
    }

    /// <summary>
    /// Holds every event recorded for a group visit or a member visit to the check a build without groups makes of a
    /// peer's line (<c>LedgerImport</c>): its type must be one that build has, and that build's type of it must write
    /// its data back member for member. Each such event fails one of the two, so that build refuses it; every other
    /// event of the flow run passes both, so it reads as it did.
    /// </summary>
    private static void AssertRefusedByABuildWithoutGroups(RunningDaemon daemon, IReadOnlyList<IEvent> events)
    {
        IDocumentStore store = daemon.Services.GetRequiredService<IDocumentStore>();
        int refused = 0;
        foreach (IEvent recorded in events)
        {
            string data = store.Options.Serializer.ToJson(recorded.Data);
            bool stored = BaseBuild.Types.TryGetValue(recorded.EventTypeName, out Type? type)
                && JsonNode.DeepEquals(JsonNode.Parse(data), JsonNode.Parse(store.Options.Serializer.ToJson(store.Options.Serializer.FromJson(type, data))));
            bool ofGroup = recorded.Data switch
            {
                GroupStepStarted or GroupMembersEntered or GroupJoined or AgentStepUnanswered => true,
                FlowRunStarted started => started.FirstStepMembers is not null,
                AgentStepSpawned { Group: not null } or AgentStepRespawned { Group: not null } or AgentStepSessionOpened { Group: not null }
                    or AgentStepAnswered { Group: not null } or AgentStepUsageRecorded { Group: not null } => true,
                FlowRunPaused paused => paused.Group is not null,
                FlowRunResumed resumed => resumed.Group is not null,
                _ => false,
            };

            Assert.True(ofGroup != stored, $"{recorded.EventTypeName} {data}: of a group {ofGroup}, stored by a build without groups {stored}.");
            refused += ofGroup ? 1 : 0;
        }

        Assert.True(refused > 0, "The flow run recorded nothing for a group.");
    }

    private static Task<RunningDaemon> StartAsync(TemporaryHome temp, IAgentExecutor executor) =>
        StartAsync(temp, new DaemonOptions { Executor = executor });

    private static async Task<RunningDaemon> StartAsync(TemporaryHome temp, DaemonOptions options)
    {
        RunningDaemon daemon = await Daemons.StartAsync(temp.Home, options, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await Publishing.TypeAsync(daemon, Project, Source);
        return daemon;
    }

    private static async Task<Guid> StartAsync(RunningDaemon daemon, DaemonClient client, Flow flow)
    {
        Guid parcelId = (await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, Source.Name, "Review a change", null), None)).Id;
        await Publishing.FlowAsync(daemon, Project, flow);
        return (await FlowRunDriver.StartAsync(client, Project, parcelId, flow.Name)).Id;
    }

    /// <summary>
    /// The flow run event types the base commit's build has, by the name the store records each under, each as that
    /// build wrote it: the ones this change gave a member are copied here as they were, and the rest are unchanged.
    /// </summary>
    private static class BaseBuild
    {
        public static readonly IReadOnlyDictionary<string, Type> Types = new Dictionary<string, Type>(StringComparer.Ordinal)
        {
            ["flow_run_started"] = typeof(FlowRunStartedBefore),
            ["step_started"] = typeof(StepStarted),
            ["agent_step_answered"] = typeof(AgentStepAnsweredBefore),
            ["agent_step_respawned"] = typeof(AgentStepRespawnedBefore),
            ["agent_step_session_opened"] = typeof(AgentStepSessionOpenedBefore),
            ["agent_step_spawned"] = typeof(AgentStepSpawnedBefore),
            ["agent_step_usage_recorded"] = typeof(AgentStepUsageRecordedBefore),
            ["flow_run_ended"] = typeof(FlowRunEnded),
            ["flow_run_paused"] = typeof(FlowRunPausedBefore),
            ["flow_run_resumed"] = typeof(FlowRunResumedBefore),
            ["flow_run_stopped"] = typeof(FlowRunStopped),
            ["system_step_completed"] = typeof(SystemStepCompleted),
            ["system_step_dispatched"] = typeof(SystemStepDispatched),
        };
    }

    private sealed record FlowRunStartedBefore(
        Guid FlowRunId, Guid ParcelId, string FlowName, int FlowVersion, string FlowHash, string StartedBy, string FirstStep,
        StepKind FirstStepKind, string FirstStepPerformer, DateTimeOffset StartedAt, Guid? ParentFlowRunId = null, Guid? RootFlowRunId = null, int Depth = 0);

    private sealed record AgentStepAnsweredBefore(
        Guid FlowRunId, string Step, string Agent, string AgentHash, ModelSpec Model, JsonElement Answer, Measurement Measurement,
        DateTimeOffset AnsweredAt, string? PromptHash = null, string? TranscriptHash = null);

    private sealed record AgentStepRespawnedBefore(Guid FlowRunId, string Step, string Agent, DateTimeOffset RespawnedAt);

    private sealed record AgentStepSessionOpenedBefore(Guid FlowRunId, string Step, Guid SessionId, DateTimeOffset OpenedAt);

    private sealed record AgentStepSpawnedBefore(
        Guid FlowRunId, string Step, string Agent, string? AgentHash, ModelSpec? Model, DateTimeOffset SpawnedAt, Guid? LaunchId = null,
        IReadOnlyList<LaunchedSkill>? Skills = null);

    private sealed record AgentStepUsageRecordedBefore(Guid FlowRunId, string Step, string Agent, Guid SessionId, Measurement Usage, DateTimeOffset RecordedAt);

    private sealed record FlowRunPausedBefore(
        Guid FlowRunId, string Reason, string Lever, string PausedBy, DateTimeOffset PausedAt, Measurement? Usage = null, Guid? DispatchId = null,
        string? PromptHash = null, string? TranscriptHash = null);

    private sealed record FlowRunResumedBefore(Guid FlowRunId, string ResumedBy, string Note, DateTimeOffset ResumedAt, string? Answer = null);
}
