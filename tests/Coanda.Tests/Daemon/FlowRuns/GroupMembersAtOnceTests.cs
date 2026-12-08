using System.Globalization;
using System.Text.Json.Nodes;
using Coanda.Cli;
using Coanda.Core.Agents;
using Coanda.Core.FlowRuns;
using Coanda.Core.Flows;
using Coanda.Core.Registry;
using Coanda.Core.Types;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Executors;
using Coanda.Daemon.FlowRuns;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Daemon.FlowRuns;

/// <summary>
/// The members of a group step running at the same time on the scripted executor, which holds each agent's collects
/// open until the test releases them: every member's session is launched before any answers, each in a session
/// folder of its own, under an equal share of the budget; a member that ends early leaves its siblings running; a
/// pause, a stop, or a member's own pause ends every member and keeps each one's spend on its own visit; and a
/// restart reattaches every member still running.
/// </summary>
public sealed class GroupMembersAtOnceTests
{
    private const string Project = "alpha";
    private const string Adversarial = "adversarial-review";
    private const string Conformance = "conformance-review";
    private const string Third = "third-look";
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>The type the flows run on: the task type's unowned fields, bound to no flow.</summary>
    private static readonly ParcelType Source = SoftwareTypes.UnownedTask with { Name = "source", FlowBindings = [] };

    private static FlowTransition On(string field, string value, string target, int cap = 2, string? outcome = null) =>
        new() { Field = field, Value = FlowValue.Of(value), VisitCap = cap, Target = target, Outcome = outcome };

    private static FlowStep Member(string name, string agent, string schema = "review") => new() { Name = name, Agent = agent, AnswerSchema = schema };

    /// <summary>A build, then a group of the two shipped reviewers joined on their verdict; alike and clean ends as reviewed, mixed goes to the fix.</summary>
    private static Flow Reviewing() => new()
    {
        Name = "reviewing",
        Accepts = [Source.Name],
        Outcome = "reviewed",
        Budget = 10m,
        SpawnCap = 8,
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
            new FlowStep { Name = "fix", Agent = "fix", AnswerSchema = "fix", Transitions = [On("verdict", "done", Flow.End, outcome: "fixed")] },
        ],
    };

    /// <summary>A group of three members, the third the discovery agent, that the flow run starts at; any join ends it.</summary>
    private static Flow ThreeMembers(decimal budget) => new()
    {
        Name = "three",
        Accepts = [Source.Name],
        Outcome = "alike",
        Budget = budget,
        SpawnCap = 8,
        Steps =
        [
            new FlowStep
            {
                Name = "reviews",
                Members = [Adversarial, Conformance, Third],
                Join = "verdict",
                Transitions = [On("settled", "mixed", Flow.End, outcome: "mixed"), On("settled", "alike", Flow.End)],
            },
            Member(Adversarial, "reviewer-adversarial"),
            Member(Conformance, "reviewer-conformance"),
            Member(Third, "discovery", "discovery"),
        ],
    };

    /// <summary>A group of the two shipped reviewers that the flow run starts at; any join ends it.</summary>
    private static Flow Pair() => new()
    {
        Name = "pair",
        Accepts = [Source.Name],
        Outcome = "alike",
        Budget = 10m,
        SpawnCap = 8,
        Steps =
        [
            new FlowStep
            {
                Name = "reviews",
                Members = [Adversarial, Conformance],
                Join = "verdict",
                Transitions = [On("settled", "mixed", Flow.End, outcome: "mixed"), On("settled", "alike", Flow.End)],
            },
            Member(Adversarial, "reviewer-adversarial"),
            Member(Conformance, "reviewer-conformance"),
        ],
    };

    private static ScriptEntry Review(string verdict, int ordinal) => Scripts.Answer(verdict, ordinal);

    private static ScriptEntry NoAnswer(int ordinal) => new("not an answer", $"/transcripts/{ordinal}.jsonl", Scripts.Usage(ordinal));

    private static ScriptEntry Costing(string? answer, decimal cost) =>
        new(answer, "/transcripts/costing.jsonl", new Measurement(100, cost, 1, TimeSpan.FromSeconds(1)));

    [Fact]
    public async Task Both_members_run_at_once_in_folders_of_their_own_and_answers_released_together_record_what_answers_one_after_the_other_record()
    {
        FlowRunView together = await RunReviewsAsync(releaseTogether: true);
        FlowRunView apart = await RunReviewsAsync(releaseTogether: false);

        // both answers released at the same moment were both recorded, and the group joined and routed as it does
        // when one answer arrives after the other
        Assert.Equal("fixed", together.Outcome);
        Assert.Equal(apart.Outcome, together.Outcome);
        Assert.Equal(apart.Steps.Select(s => s.Step), together.Steps.Select(s => s.Step));
        Assert.Equal(["build", "reviews", Adversarial, Conformance, "fix"], together.Steps.Select(s => s.Step));
        foreach (int member in new[] { 2, 3 })
        {
            Assert.Equal(apart.Steps[member].Answer?.GetRawText(), together.Steps[member].Answer?.GetRawText());
            Assert.Equal(apart.Steps[member].Cost, together.Steps[member].Cost);
        }

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(apart.Steps[1].Result?.GetRawText() ?? "null"), JsonNode.Parse(together.Steps[1].Result?.GetRawText() ?? "null")));
        Assert.Equal("mixed", together.Steps[1].Result?.GetProperty("settled").GetString());
    }

    /// <summary>
    /// Runs <see cref="Reviewing"/> with both reviewers' collects held until both sessions run at once, then releases
    /// them together, or the adversarial one first and the conformance one once the first answer is recorded.
    /// </summary>
    private static async Task<FlowRunView> RunReviewsAsync(bool releaseTogether)
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["build"] = [Scripts.Answer("done", 1)],
            ["reviewer-adversarial"] = [Review("clean", 2)],
            ["reviewer-conformance"] = [Review("not-clean", 3)],
            ["fix"] = [Scripts.Answer("done", 4)],
        });
        ScriptedHold adversarial = executor.Hold("reviewer-adversarial");
        ScriptedHold conformance = executor.Hold("reviewer-conformance");
        await using RunningDaemon daemon = await StartAsync(temp, executor);
        using var client = new DaemonClient(temp.Home);
        Guid flowRunId = await StartAsync(daemon, client, Reviewing());
        FlowRunService flowRuns = daemon.Services.GetRequiredService<FlowRunService>();

        // both sessions are running at once: each was launched and recorded, and neither has answered
        await TestPatience.WithinAsync(patience => Task.WhenAll(adversarial.WaitingAsync(1, patience), conformance.WaitingAsync(1, patience)));
        FlowRun running = await flowRuns.ShowAsync(Principal.LocalOwner, Project, flowRunId, None) ?? throw new InvalidOperationException("No flow run.");
        Assert.All([running.OpenMember(Adversarial), running.OpenMember(Conformance)], member =>
        {
            Assert.NotNull(member?.SessionId);
            Assert.False(member?.IsRecorded);
        });

        // each member's session files are in a folder of its own under the work path, written with its own context
        string workPath = temp.Home.FlowRunWorkPath(Project, flowRunId);
        ScriptedSpawn first = Assert.Single(executor.Spawns, s => s.Agent == "reviewer-adversarial");
        ScriptedSpawn second = Assert.Single(executor.Spawns, s => s.Agent == "reviewer-conformance");
        Assert.Equal(SessionFolder.Root, Assert.Single(executor.Spawns, s => s.Agent == "build").Folder);
        Assert.Equal(".coanda/members/2/1-adversarial-review", first.Folder.RelativePath);
        Assert.Equal(".coanda/members/2/2-conformance-review", second.Folder.RelativePath);
        foreach (ScriptedSpawn spawn in new[] { first, second })
        {
            Assert.Equal(spawn.Context, await File.ReadAllTextAsync(Path.Combine(spawn.Folder.PathIn(workPath), "prompt.md"), None));
            Assert.True(File.Exists(Path.Combine(spawn.Folder.PathIn(workPath), "parcel.md")));
        }

        if (releaseTogether)
        {
            adversarial.Release();
            conformance.Release();
        }
        else
        {
            adversarial.Release();
            await FlowRunDriver.UntilAsync(
                async () => (await flowRuns.ShowAsync(Principal.LocalOwner, Project, flowRunId, None))?.OpenMember(Adversarial)?.IsRecorded == true,
                "the first answer is recorded");
            Assert.Single(conformance.Waiting);
            conformance.Release();
        }

        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");

        // the fix, an agent step that is no member, spawned with no member's folder left beside its own files
        Assert.False(Directory.Exists(SessionFolder.MembersRootIn(workPath)));
        await daemon.StopAsync(None);
        return ended;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_member_with_no_answer_leaves_its_running_sibling_to_its_own_answer_and_each_keeps_its_spend(bool noAnswerFirst)
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["build"] = [Scripts.Answer("done", 1)],
            ["reviewer-adversarial"] = [NoAnswer(2), NoAnswer(3)],
            ["reviewer-conformance"] = [Review("clean", 4)],
        });
        ScriptedHold adversarial = executor.Hold("reviewer-adversarial");
        ScriptedHold conformance = executor.Hold("reviewer-conformance");
        await using RunningDaemon daemon = await StartAsync(temp, executor);
        using var client = new DaemonClient(temp.Home);
        Guid flowRunId = await StartAsync(daemon, client, Reviewing());
        FlowRunService flowRuns = daemon.Services.GetRequiredService<FlowRunService>();
        await TestPatience.WithinAsync(patience => Task.WhenAll(adversarial.WaitingAsync(1, patience), conformance.WaitingAsync(1, patience)));

        (ScriptedHold first, string firstMember, ScriptedHold second) = noAnswerFirst
            ? (adversarial, Adversarial, conformance)
            : (conformance, Conformance, adversarial);
        first.Release();
        await FlowRunDriver.UntilAsync(
            async () => (await flowRuns.ShowAsync(Principal.LocalOwner, Project, flowRunId, None))?.OpenMember(firstMember) is { } ended
                && (ended.IsRecorded || ended.UnansweredAt is not null),
            "the first member to end is recorded");

        // the flow run runs on, and the sibling still running was neither stopped nor answered for
        FlowRun between = await flowRuns.ShowAsync(Principal.LocalOwner, Project, flowRunId, None) ?? throw new InvalidOperationException("No flow run.");
        Assert.Equal(FlowRunStatus.Running, between.Status);
        Assert.Single(second.Waiting);
        SessionHandle still = Assert.Single(executor.Spawns, s => s.Agent == second.Agent).Handle;
        Assert.DoesNotContain(still, executor.Stops);

        second.Release();
        FlowRunView paused = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "paused");

        Assert.StartsWith($"Group step 'reviews' has no answer from member '{Adversarial}' (", paused.PauseReason, StringComparison.Ordinal);
        Assert.Equal(FlowRunLevers.MembersAgain("reviews", [Adversarial]), paused.Lever);
        Assert.NotNull(paused.Steps[2].Unanswered);
        Assert.Equal("clean", paused.Steps[3].Answer?.GetProperty("verdict").GetString());
        // each member's usage is on its own visit, whichever ended first
        Assert.Equal(Scripts.Usage(2).CostUsd + Scripts.Usage(3).CostUsd, paused.Steps[2].Cost);
        Assert.Equal(Scripts.Usage(4).CostUsd, paused.Steps[3].Cost);

        await daemon.StopAsync(None);
    }

    [Theory]
    [InlineData("pause")]
    [InlineData("stop")]
    public async Task A_persons_pause_or_stop_ends_both_running_members_and_records_each_ones_spend_on_its_own_visit(string how)
    {
        using var temp = new TemporaryHome();
        (GatedExecutor executor, Measurement spent) = Held();
        await using RunningDaemon daemon = await StartAsync(temp, executor);
        using var client = new DaemonClient(temp.Home);
        Guid flowRunId = await StartAsync(daemon, client, Reviewing());
        FlowRun running = await BothRunningAsync(daemon, executor, flowRunId);

        _ = how == "pause"
            ? await FlowRunDriver.PauseAsync(client, Project, flowRunId, "A person pauses it.")
            : await FlowRunDriver.StopAsync(client, Project, flowRunId, "A person stops it.");

        FlowRunView ended = await BothSpentAsync(client, flowRunId, how == "pause" ? "paused" : "stopped", spent);
        Assert.Equal(how == "pause" ? "A person pauses it." : "A person stops it.", how == "pause" ? ended.PauseReason : ended.StopReason);
        AssertBothStopped(executor, running);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_members_own_pause_ends_its_running_sibling_and_each_ones_spend_is_recorded_on_its_own_visit()
    {
        using var temp = new TemporaryHome();
        (GatedExecutor executor, Measurement spent) = Held();
        await using RunningDaemon daemon = await StartAsync(temp, executor);
        using var client = new DaemonClient(temp.Home);
        Guid flowRunId = await StartAsync(daemon, client, Reviewing());
        FlowRun running = await BothRunningAsync(daemon, executor, flowRunId);

        // the adversarial member's session pauses the flow run, as a session may pause its own
        SessionAccess access = Assert.Single(executor.Inner.Spawns, s => s.Agent == "reviewer-adversarial").Access
            ?? throw new InvalidOperationException("The member was given no access.");
        using var session = new DaemonClient(temp.Home, access.Token);
        await FlowRunDriver.PauseAsync(session, Project, flowRunId, "The member asks for a person.");

        FlowRunView paused = await BothSpentAsync(client, flowRunId, "paused", spent);
        Assert.Equal("The member asks for a person.", paused.PauseReason);
        AssertBothStopped(executor, running);

        await daemon.StopAsync(None);
    }

    /// <summary>A gated executor whose build passes and both reviewers wait at the gate, and whose stop of an attempt in progress reports <c>Spent</c>.</summary>
    private static (GatedExecutor Executor, Measurement Spent) Held()
    {
        Measurement spent = Scripts.Usage(7);
        var executor = new GatedExecutor(new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["build"] = [Scripts.Answer("done", 1)],
            ["reviewer-adversarial"] = [Review("clean", 2)],
            ["reviewer-conformance"] = [Review("clean", 3)],
        }))
        {
            FreeCollects = 1,
            InProgressUsage = spent,
        };
        return (executor, spent);
    }

    /// <summary>Waits until both members' sessions are recorded and both are collecting at the gate, and returns the flow run as it then stands.</summary>
    private static async Task<FlowRun> BothRunningAsync(RunningDaemon daemon, GatedExecutor executor, Guid flowRunId)
    {
        FlowRunService flowRuns = daemon.Services.GetRequiredService<FlowRunService>();
        FlowRun? running = null;
        await FlowRunDriver.UntilAsync(
            async () => executor.CollectsBegun >= 3
                && (running = await flowRuns.ShowAsync(Principal.LocalOwner, Project, flowRunId, None)) is { } read
                && read.OpenMember(Adversarial)?.SessionId is not null
                && read.OpenMember(Conformance)?.SessionId is not null,
            "both members' sessions are recorded and collecting");
        return running ?? throw new InvalidOperationException("No flow run.");
    }

    /// <summary>Waits until the flow run reads <paramref name="status"/> with each member's spend recorded on its own visit, and returns it.</summary>
    private static async Task<FlowRunView> BothSpentAsync(DaemonClient client, Guid flowRunId, string status, Measurement spent)
    {
        FlowRunView? read = null;
        await FlowRunDriver.UntilAsync(
            async () => (read = await FlowRunDriver.ShowAsync(client, Project, flowRunId)).Status == status
                && read.Steps.Count(s => s.Group is not null && s.Cost == spent.CostUsd) == 2,
            $"the flow run is {status} with each member's spend recorded");
        FlowRunView ended = read ?? throw new InvalidOperationException("No flow run.");
        Assert.Equal([Adversarial, Conformance], ended.Steps.Where(s => s.Group is not null).Select(s => s.Step));
        Assert.All(ended.Steps.Where(s => s.Group is not null), member =>
        {
            Assert.Null(member.Answer);
            Assert.Equal(spent.CostUsd, member.Cost);
        });
        return ended;
    }

    private static void AssertBothStopped(GatedExecutor executor, FlowRun running)
    {
        Guid[] sessions = [.. new[] { running.OpenMember(Adversarial), running.OpenMember(Conformance) }.Select(m => m?.SessionId ?? Guid.Empty)];
        Assert.All(sessions, session => Assert.Contains(executor.Inner.Stops, stopped => stopped.Id == session));
    }

    [Fact]
    public async Task A_restart_while_two_members_run_reattaches_both_launches_neither_again_and_leaves_the_answered_member_answered()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["reviewer-adversarial"] = [Review("clean", 1)],
            ["reviewer-conformance"] = [Review("clean", 2)],
            ["discovery"] = [new ScriptEntry("""{"verdict":"carry-forward","summary":"Still open."}""", "/transcripts/3.jsonl", Scripts.Usage(3))],
        });
        ScriptedHold adversarial = executor.Hold("reviewer-adversarial");
        ScriptedHold conformance = executor.Hold("reviewer-conformance");
        Guid flowRunId;
        await using (RunningDaemon first = await StartAsync(temp, executor))
        {
            using var client = new DaemonClient(temp.Home);
            flowRunId = await StartAsync(first, client, ThreeMembers(10m));
            FlowRunService flowRuns = first.Services.GetRequiredService<FlowRunService>();
            await TestPatience.WithinAsync(patience => Task.WhenAll(adversarial.WaitingAsync(1, patience), conformance.WaitingAsync(1, patience)));
            await FlowRunDriver.UntilAsync(
                async () => (await flowRuns.ShowAsync(Principal.LocalOwner, Project, flowRunId, None)) is { } read
                    && read.OpenMember(Third)?.IsRecorded == true
                    && read.OpenMember(Adversarial)?.SessionId is not null
                    && read.OpenMember(Conformance)?.SessionId is not null,
                "two members run and the third has answered");
            await first.StopAsync(None);
        }

        SessionHandle[] running = [.. executor.Spawns.Where(s => s.Agent.StartsWith("reviewer-", StringComparison.Ordinal)).Select(s => s.Handle)];
        await using RunningDaemon second = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, None);
        using var again = new DaemonClient(temp.Home);

        // both running sessions are reattached and collecting again; the start-up sweep stopped neither, and nothing launched
        await TestPatience.WithinAsync(patience => Task.WhenAll(adversarial.WaitingAsync(1, patience), conformance.WaitingAsync(1, patience)));
        Assert.All(running, handle => Assert.Contains(executor.Reattaches, r => r.Handle == handle));
        Assert.All(running, handle => Assert.DoesNotContain(handle, executor.Stops));
        Assert.Equal(3, executor.Spawns.Count);

        adversarial.Release();
        conformance.Release();
        FlowRunView ended = await FlowRunDriver.UntilAsync(again, Project, flowRunId, "ended");

        Assert.Equal("mixed", ended.Outcome);
        Assert.Equal(3, executor.Spawns.Count);
        Assert.Equal(3, ended.Spawns);
        Assert.Equal(["clean", "clean", "carry-forward"], ended.Steps.Skip(1).Select(s => s.Answer?.GetProperty("verdict").GetString()));

        await second.StopAsync(None);
    }

    [Fact]
    public async Task A_pause_before_any_member_launches_ends_the_session_a_member_was_left_running_in()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["reviewer-adversarial"] = [Review("clean", 1)],
        });
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int advances = 0;
        await using RunningDaemon daemon = await Daemons.StartAsync(
            temp.Home,
            new DaemonOptions
            {
                Executor = executor,
                // The first pass waits while the test records what a daemon stop between two members' launches leaves.
                FlowRunAdvancing = (_, token) => Interlocked.Increment(ref advances) == 1 ? held.Task.WaitAsync(token) : Task.CompletedTask,
            },
            None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await Publishing.TypeAsync(daemon, Project, Source);
        using var client = new DaemonClient(temp.Home);

        // the conformance member's agent holds the edit tool, so the pass that launches it pauses before it launches
        Flow pair = new()
        {
            Name = "pair",
            Accepts = [Source.Name],
            Outcome = "alike",
            Budget = 10m,
            SpawnCap = 8,
            Steps =
            [
                new FlowStep
                {
                    Name = "reviews",
                    Members = [Adversarial, Conformance],
                    Join = "verdict",
                    Transitions = [On("settled", "mixed", Flow.End, outcome: "mixed"), On("settled", "alike", Flow.End)],
                },
                Member(Adversarial, "reviewer-adversarial"),
                Member(Conformance, "build", "build"),
            ],
        };
        Guid flowRunId = await StartAsync(daemon, client, pair);

        // the adversarial member launched and its session is recorded; the conformance member has not launched
        FlowRunService flowRuns = daemon.Services.GetRequiredService<FlowRunService>();
        Principal principal = FlowRunAdvancer.PrincipalFor(flowRunId);
        AgentDefinition reviewer = SoftwareAgents.ReviewerAdversarial;
        await flowRuns.EnterMembersAsync(principal, Project, flowRunId, None);
        await flowRuns.SpawnedAsync(principal, Project, flowRunId, Adversarial, reviewer.Hash, reviewer.Model, [], None);
        SessionHandle left = await executor.SpawnAsync(
            reviewer, "context", temp.Home.Path, new SpawnCaps(1m, TimeSpan.FromMinutes(1)), reviewer.ResolveAnswerSchema(), null, null, None);
        await flowRuns.SessionOpenedAsync(principal, Project, flowRunId, Adversarial, left.Id, None);
        held.SetResult();

        FlowRunView paused = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "paused");

        Assert.Equal(FlowRunLevers.EditToolHeld(Conformance, "build"), paused.Lever);

        // the pause is recorded before the session it left unwatched is ended, so the stop follows it
        await FlowRunDriver.UntilAsync(() => Task.FromResult(executor.Stops.Count > 0), "the left session is stopped");
        Assert.Equal([left], executor.Stops);
        Assert.Equal([left], executor.Spawns.Select(s => s.Handle));

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_failure_readying_the_launches_that_the_next_pass_gets_past_leaves_the_left_session_running_and_its_answer_recorded()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["reviewer-adversarial"] = [Review("clean", 1)],
            ["reviewer-conformance"] = [Review("clean", 2)],
        });
        (RunningDaemon daemon, DaemonClient client, Guid flowRunId, SessionHandle left) = await LeftRunningAsync(temp, executor, before => before == 0);
        await using RunningDaemon running = daemon;
        using DaemonClient reading = client;

        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");

        // the failed pass left the session running, so the next pass reattached it and recorded its answer
        Assert.Equal("alike", ended.Outcome);
        FlowRunStepView adversarial = Assert.Single(ended.Steps, s => s.Step == Adversarial);
        Assert.Null(adversarial.Unanswered);
        Assert.Equal("clean", adversarial.Answer?.GetProperty("verdict").GetString());
        Assert.Equal(left, executor.Spawns[0].Handle);
        Assert.Equal(["reviewer-adversarial", "reviewer-conformance"], executor.Spawns.Select(s => s.Handle.Agent));

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_failure_readying_the_launches_that_pauses_the_flow_run_when_it_fails_again_ends_the_left_session()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["reviewer-adversarial"] = [Review("clean", 1)],
        });
        (RunningDaemon daemon, DaemonClient client, Guid flowRunId, SessionHandle left) = await LeftRunningAsync(temp, executor, _ => true);
        await using RunningDaemon running = daemon;
        using DaemonClient reading = client;

        FlowRunView paused = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "paused");

        Assert.Equal(FlowRunLevers.PerformAgain("reviews"), paused.Lever);

        // the pause is recorded before the session it left unwatched is ended, so the stop follows it
        await FlowRunDriver.UntilAsync(() => Task.FromResult(executor.Stops.Count > 0), "the left session is stopped");
        Assert.Equal([left], executor.Stops);
        Assert.Equal([left], executor.Spawns.Select(s => s.Handle));

        await daemon.StopAsync(None);
    }

    [Theory]
    [InlineData("pause", 0)]
    [InlineData("stop", 0)]
    [InlineData("pause", 1)]
    [InlineData("stop", 1)]
    public async Task A_persons_pause_or_stop_during_a_failed_readying_ends_the_left_session(string how, int during)
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["reviewer-adversarial"] = [Review("clean", 1)],
        });
        using var person = new DaemonClient(temp.Home);
        (RunningDaemon daemon, DaemonClient client, Guid flowRunId, SessionHandle left) = await LeftRunningAsync(
            temp,
            executor,
            _ => true,
            async (flowRunId, before) =>
            {
                // the person's pause or stop lands while a readying that fails is still running: the first pass's,
                // or the one the check advances again, whose failure would pause the flow run itself
                if (before == during)
                {
                    _ = how == "pause"
                        ? await FlowRunDriver.PauseAsync(person, Project, flowRunId, "A person pauses it.")
                        : await FlowRunDriver.StopAsync(person, Project, flowRunId, "A person stops it.");
                }
            });
        await using RunningDaemon running = daemon;
        using DaemonClient reading = client;

        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, how == "pause" ? "paused" : "stopped");
        Assert.Equal(how == "pause" ? "A person pauses it." : "A person stops it.", how == "pause" ? ended.PauseReason : ended.StopReason);

        // no pass of a paused or stopped flow run reattaches the session, so the pass after the failure ends it, or,
        // when the failed pass was the check's, the settling of that failure does
        await FlowRunDriver.UntilAsync(() => Task.FromResult(executor.Stops.Count > 0), "the left session is stopped");
        Assert.Equal([left], executor.Stops);
        Assert.Equal([left], executor.Spawns.Select(s => s.Handle));

        await daemon.StopAsync(None);
    }

    /// <summary>
    /// Starts a group of the two reviewers whose first pass waits while the adversarial member is recorded as launched
    /// with its session open and the conformance member not yet launched, as a daemon stop between their launches
    /// leaves them, then lets that pass go on. Each readying of the launches fails as a store failure would while
    /// <paramref name="failing"/> says so, given how many readyings came before it, once <paramref name="readying"/>,
    /// when given, has run with the flow run and that same count.
    /// </summary>
    private static async Task<(RunningDaemon Daemon, DaemonClient Client, Guid FlowRunId, SessionHandle Left)> LeftRunningAsync(
        TemporaryHome temp, ScriptedExecutor executor, Func<int, bool> failing, Func<Guid, int, Task>? readying = null)
    {
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int advances = 0;
        int preparings = 0;
        RunningDaemon daemon = await Daemons.StartAsync(
            temp.Home,
            new DaemonOptions
            {
                Executor = executor,
                FlowRunCheckInterval = TimeSpan.FromMilliseconds(200),
                FlowRunAdvancing = (_, token) => Interlocked.Increment(ref advances) == 1 ? held.Task.WaitAsync(token) : Task.CompletedTask,
                FlowRunLaunchesPreparing = async (id, _) =>
                {
                    int before = Interlocked.Increment(ref preparings) - 1;
                    if (readying is not null)
                    {
                        await readying(id, before);
                    }

                    if (failing(before))
                    {
                        throw new InvalidOperationException("the store failed");
                    }
                },
            },
            None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await Publishing.TypeAsync(daemon, Project, Source);
        var client = new DaemonClient(temp.Home);

        Guid flowRunId = await StartAsync(daemon, client, Pair());

        FlowRunService flowRuns = daemon.Services.GetRequiredService<FlowRunService>();
        Principal principal = FlowRunAdvancer.PrincipalFor(flowRunId);
        AgentDefinition reviewer = SoftwareAgents.ReviewerAdversarial;
        await flowRuns.EnterMembersAsync(principal, Project, flowRunId, None);
        await flowRuns.SpawnedAsync(principal, Project, flowRunId, Adversarial, reviewer.Hash, reviewer.Model, [], None);
        SessionHandle left = await executor.SpawnAsync(
            reviewer, "context", temp.Home.Path, new SpawnCaps(1m, TimeSpan.FromMinutes(1)), reviewer.ResolveAnswerSchema(), null, null, None);
        await flowRuns.SessionOpenedAsync(principal, Project, flowRunId, Adversarial, left.Id, None);
        held.SetResult();
        return (daemon, client, flowRunId, left);
    }

    [Fact]
    public async Task A_store_failure_recording_one_members_answer_leaves_its_running_sibling_to_record_its_own_and_launches_that_sibling_no_more()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["reviewer-adversarial"] = [Review("clean", 1), Review("clean", 3)],
            ["reviewer-conformance"] = [Review("clean", 2)],
        });
        ScriptedHold conformance = executor.Hold("reviewer-conformance");
        var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int recordings = 0;
        await using RunningDaemon daemon = await StartAsync(temp, new DaemonOptions
        {
            Executor = executor,
            FlowRunCheckInterval = TimeSpan.FromMilliseconds(200),
            // the adversarial member's first answer fails to record as a store failure would
            FlowRunAnswerRecording = (_, step, _) => step == Adversarial && Interlocked.Increment(ref recordings) == 1
                ? throw new IOException("the store failed")
                : Task.CompletedTask,
            FlowRunMembersReading = (_, _) =>
            {
                read.TrySetResult();
                return Task.CompletedTask;
            },
        });
        using var client = new DaemonClient(temp.Home);
        Guid flowRunId = await StartAsync(daemon, client, Pair());

        // the failed member's end was read past, and its sibling still runs, unstopped
        await TestPatience.WithinAsync(patience => Task.WhenAll(conformance.WaitingAsync(1, patience), read.Task.WaitAsync(patience)));
        Assert.Equal(1, Volatile.Read(ref recordings));
        SessionHandle still = Assert.Single(executor.Spawns, s => s.Agent == "reviewer-conformance").Handle;
        Assert.DoesNotContain(still, executor.Stops);

        conformance.Release();
        FlowRunView paused = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "paused");

        // the sibling recorded its own answer, and the failed member is unanswered for its recording, not for a restart
        AssertNoRestart(paused);
        Assert.Equal("clean", Assert.Single(paused.Steps, s => s.Step == Conformance).Answer?.GetProperty("verdict").GetString());
        Assert.Contains("before its answer was recorded", Assert.Single(paused.Steps, s => s.Step == Adversarial).Unanswered, StringComparison.Ordinal);
        Assert.Equal(FlowRunLevers.MembersAgain("reviews", [Adversarial]), paused.Lever);

        // the resume runs only the failed member again, so the sibling's spawn is not spent twice
        await FlowRunDriver.ResumeAsync(client, Project, flowRunId, "Try the reviewer again.");
        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");
        Assert.Equal("alike", ended.Outcome);
        Assert.Single(executor.Spawns, s => s.Agent == "reviewer-conformance");
        Assert.Equal(2, executor.Spawns.Count(s => s.Agent == "reviewer-adversarial"));
        AssertNoRestart(ended);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_failed_status_read_after_one_member_ends_leaves_its_running_sibling_to_record_its_own_answer()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["reviewer-adversarial"] = [Review("clean", 1)],
            ["reviewer-conformance"] = [Review("clean", 2)],
        });
        ScriptedHold conformance = executor.Hold("reviewer-conformance");
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads = 0;
        await using RunningDaemon daemon = await StartAsync(temp, new DaemonOptions
        {
            Executor = executor,
            FlowRunCheckInterval = TimeSpan.FromMilliseconds(200),
            // the read of the flow run's status after the first member ends fails as a store failure would
            FlowRunMembersReading = (_, _) =>
            {
                if (Interlocked.Increment(ref reads) == 1)
                {
                    failed.TrySetResult();
                    throw new IOException("the store failed");
                }

                return Task.CompletedTask;
            },
        });
        using var client = new DaemonClient(temp.Home);
        Guid flowRunId = await StartAsync(daemon, client, Pair());

        await TestPatience.WithinAsync(patience => Task.WhenAll(conformance.WaitingAsync(1, patience), failed.Task.WaitAsync(patience)));
        SessionHandle still = Assert.Single(executor.Spawns, s => s.Agent == "reviewer-conformance").Handle;
        Assert.DoesNotContain(still, executor.Stops);

        conformance.Release();
        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");

        // the held member recorded its own answer and was launched once; the check's pass joined both answers
        Assert.Equal("alike", ended.Outcome);
        Assert.Equal(["clean", "clean"], ended.Steps.Where(s => s.Group is not null).Select(s => s.Answer?.GetProperty("verdict").GetString()));
        Assert.Equal(["reviewer-adversarial", "reviewer-conformance"], executor.Spawns.Select(s => s.Agent).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(still, executor.Reattaches.Select(r => r.Handle));
        AssertNoRestart(ended);

        await daemon.StopAsync(None);
    }

    /// <summary>Asserts that no member of <paramref name="flowRun"/> is recorded unanswered, and the flow run is not paused, for a daemon restart.</summary>
    private static void AssertNoRestart(FlowRunView flowRun)
    {
        Assert.All(flowRun.Steps, s => Assert.DoesNotContain("daemon restart", s.Unanswered ?? string.Empty, StringComparison.Ordinal));
        Assert.DoesNotContain("daemon restart", flowRun.PauseReason ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Members_launched_together_share_the_unspent_budget_rounded_down_and_a_resume_shares_it_among_only_the_members_it_runs()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["reviewer-adversarial"] = [Costing("not an answer", 0.05m), Costing("still not one", 0.05m), Costing("""{"verdict":"clean"}""", 0.10m)],
            ["reviewer-conformance"] = [Costing("""{"verdict":"clean"}""", 0.20m)],
            ["discovery"] = [Costing("""{"verdict":"carry-forward"}""", 0.15m)],
        });
        await using RunningDaemon daemon = await StartAsync(temp, executor);
        using var client = new DaemonClient(temp.Home);
        Guid flowRunId = await StartAsync(daemon, client, ThreeMembers(1m));

        FlowRunView paused = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "paused");

        // three members launched together on an unspent budget of $1.00 carry a third of it each, rounded down to the cent
        decimal[] together = [.. executor.Spawns.Select(s => s.Caps.CostCeilingUsd)];
        Assert.Equal([0.33m, 0.33m, 0.33m], together);
        Assert.True(together.Sum() <= 1m);
        Assert.All(together, ceiling => Assert.InRange(1m / 3 - ceiling, 0m, 0.01m));
        Assert.StartsWith($"Group step 'reviews' has no answer from member '{Adversarial}' (", paused.PauseReason, StringComparison.Ordinal);
        Assert.Equal(0.45m, paused.Cost);

        // the resume runs the member with no answer alone, which carries the whole remainder of $0.55
        await FlowRunDriver.ResumeAsync(client, Project, flowRunId, "Try the reviewer again.");
        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");
        Assert.Equal(4, executor.Spawns.Count);
        Assert.Equal("reviewer-adversarial", executor.Spawns[^1].Agent);
        Assert.Equal(0.55m, executor.Spawns[^1].Caps.CostCeilingUsd);
        Assert.Equal("mixed", ended.Outcome);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_budget_whose_share_rounds_down_to_nothing_pauses_on_the_budget_and_launches_no_member()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["reviewer-adversarial"] = [Review("clean", 1)],
            ["reviewer-conformance"] = [Review("clean", 2)],
            ["discovery"] = [Review("clean", 3)],
        });
        await using RunningDaemon daemon = await StartAsync(temp, executor);
        using var client = new DaemonClient(temp.Home);
        Guid flowRunId = await StartAsync(daemon, client, ThreeMembers(0.02m));

        FlowRunView paused = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "paused");

        // $0.02 shared among three members is under a cent each, so the group pauses on its budget rather than
        // launching members the executor would refuse
        Assert.Empty(executor.Spawns);
        Assert.Equal(FlowRunLevers.BudgetReached(), paused.Lever);
        Assert.Contains("less than one cent", paused.PauseReason, StringComparison.Ordinal);

        await daemon.StopAsync(None);
    }

    [Theory]
    [InlineData("1.00", 3, "0.33")]
    [InlineData("0.10", 3, "0.03")]
    [InlineData("9.99", 2, "4.99")]
    [InlineData("0.55", 1, "0.55")]
    [InlineData("0.009", 2, "0.00")]
    public void A_members_ceiling_is_its_equal_share_rounded_down_to_the_cent(string remainder, int members, string ceiling)
    {
        decimal unspent = decimal.Parse(remainder, CultureInfo.InvariantCulture);

        decimal share = FlowRunAdvancer.MemberCeiling(unspent, members);

        Assert.Equal(decimal.Parse(ceiling, CultureInfo.InvariantCulture), share);
        Assert.True(share * members <= unspent);
        Assert.InRange(unspent / members - share, 0m, 0.01m);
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
}
