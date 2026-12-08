using Coanda.Cli;
using Coanda.Core;
using Coanda.Core.Agents;
using Coanda.Core.Definitions;
using Coanda.Core.FlowRuns;
using Coanda.Core.FlowRuns.Events;
using Coanda.Core.Flows;
using Coanda.Core.Registry;
using Coanda.Daemon;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Definitions;
using Coanda.Daemon.Executors;
using Coanda.Daemon.FlowRuns;
using Coanda.Daemon.Projects;
using Coanda.Tests.Daemon.Modules;
using Fisher;
using JasperFx.Events;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Daemon.FlowRuns;

/// <summary>
/// The retry of a missing or invalid answer resumes an agent step's session only while every skill its
/// launch recorded still has the content hash the launch recorded; otherwise the session is stopped
/// and the flow run pauses for a person to perform the step again, for a session this daemon
/// launched and for one a restarted daemon reattached.
/// </summary>
public sealed class SkillRetryTests : IDisposable
{
    private const string Project = "alpha";
    private const string Step = "write";
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>One agent step by the writer, which ends the flow run.</summary>
    private static readonly Flow OneAgentStep = new()
    {
        Name = "write",
        Accepts = ["task"],
        Outcome = "written",
        Budget = 10m,
        SpawnCap = 3,
        Steps =
        [
            new FlowStep
            {
                Name = Step,
                Agent = "writer",
                AnswerSchema = "build",
                Transitions = [new FlowTransition { Field = "verdict", Value = FlowValue.Of("done"), VisitCap = 1, Target = Flow.End }],
            },
        ],
    };

    private readonly TemporaryHome temp = new();
    private readonly StandInModuleDirectory docs = StandInModuleDirectory.Write("docs", "1.0.0");
    private readonly StandInModuleDirectory lint = StandInModuleDirectory.Write("lint", "2.0.0");
    private readonly string greet;
    private readonly string check;

    public SkillRetryTests()
    {
        greet = docs.WriteSkill("greet", "Say hello.", ("scripts/run.sh", "echo hi"));
        check = lint.WriteSkill("check", "Check it.", ("notes.md", "Look closely."));
    }

    private static AgentDefinition Writer => SoftwareAgents.Build with { Name = "writer", Skills = ["greet", "check"] };

    public void Dispose()
    {
        docs.Dispose();
        lint.Dispose();
        temp.Dispose();
    }

    [Theory]
    [InlineData("edited")]
    [InlineData("added")]
    [InlineData("removed")]
    public async Task A_retry_onto_changed_skills_pauses_naming_every_changed_skill_and_a_resume_performs_the_step_again_on_the_current_content(string change)
    {
        var executor = new GatedExecutor(new ScriptedExecutor(Answers()));
        await using RunningDaemon daemon = await StartAsync(executor, docs, lint);
        using var client = new DaemonClient(temp.Home);
        Guid flowRunId = await StartFlowRunAsync(client, "Changed skills");
        await executor.Holding.WaitAsync(TestPatience.Bound);
        string launchedGreet = FolderHash.Of(greet);
        string launchedCheck = FolderHash.Of(check);

        Change(greet, change, "scripts/run.sh");
        Change(check, change, "notes.md");
        executor.Open();
        FlowRunView paused = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "paused");

        SessionHandle session = Assert.Single(executor.Inner.Spawns).Handle;
        Assert.Equal(
            $"Step '{Step}' did not resume the session agent 'writer' was launched in (session {Ids.Short(session.Id)}) to retry its missing or invalid answer, "
                + "because the content of the skill 'greet' of module 'docs' no longer matches what the launch recorded; "
                + "and the content of the skill 'check' of module 'lint' no longer matches what the launch recorded; "
                + "the session was stopped, and performing the step again gives a new session each skill's current content.",
            paused.PauseReason);
        Assert.Equal(FlowRunLevers.PerformAgain(Step), paused.Lever);
        // no resumed process was started, the session was stopped, and the first attempt's usage is recorded
        Assert.Empty(executor.Inner.Resumes);
        Assert.Equal([session], executor.Inner.Stops);
        Assert.Equal(Scripts.Usage(4), paused.PauseUsage);
        Assert.Equal(1, paused.Spawns);

        await daemon.Services.GetRequiredService<FlowRunService>().ResumeAsync(Principal.LocalOwner, Project, flowRunId, "Take the new skills.", null, None);
        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");

        Assert.Equal(2, ended.Spawns);
        Assert.Equal(2, executor.Inner.Spawns.Count);
        IReadOnlyList<AgentStepSpawned> launches = await LaunchesAsync(daemon, flowRunId);
        Assert.Equal(
            [new LaunchedSkill("greet", "docs", "1.0.0", launchedGreet), new LaunchedSkill("check", "lint", "2.0.0", launchedCheck)],
            launches[0].Skills);
        Assert.Equal(
            [new LaunchedSkill("greet", "docs", "1.0.0", FolderHash.Of(greet)), new LaunchedSkill("check", "lint", "2.0.0", FolderHash.Of(check))],
            launches[1].Skills);
        Assert.NotEqual(launchedGreet, FolderHash.Of(greet));
        Assert.NotEqual(launchedCheck, FolderHash.Of(check));

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_retry_onto_changed_skills_stops_the_session_before_the_flow_run_shows_the_pause()
    {
        Guid flowRunId = Guid.Empty;
        List<string> statusesAtStop = [];
        var executor = new GatedExecutor(new ScriptedExecutor(Answers()))
        {
            BeforeStop = async _ =>
            {
                using var reader = new DaemonClient(temp.Home);
                FlowRunView now = await FlowRunDriver.ShowAsync(reader, Project, flowRunId);
                lock (statusesAtStop)
                {
                    statusesAtStop.Add(now.Status);
                }
            },
        };
        await using RunningDaemon daemon = await StartAsync(executor, docs, lint);
        using var client = new DaemonClient(temp.Home);
        flowRunId = await StartFlowRunAsync(client, "Stopped first");
        await executor.Holding.WaitAsync(TestPatience.Bound);

        Change(greet, "edited", "scripts/run.sh");
        executor.Open();
        await FlowRunDriver.UntilAsync(client, Project, flowRunId, "paused");

        SessionHandle session = Assert.Single(executor.Inner.Spawns).Handle;
        Assert.Equal([session], executor.Inner.Stops);
        Assert.Equal(["running"], statusesAtStop);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_retry_whose_skill_folder_is_gone_pauses_naming_that_skill_alone()
    {
        var executor = new GatedExecutor(new ScriptedExecutor(Answers()));
        await using RunningDaemon daemon = await StartAsync(executor, docs, lint);
        using var client = new DaemonClient(temp.Home);
        Guid flowRunId = await StartFlowRunAsync(client, "Gone skill");
        await executor.Holding.WaitAsync(TestPatience.Bound);

        Directory.Move(check, check + "-aside");
        executor.Open();
        FlowRunView paused = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "paused");

        Assert.Contains(
            "because the folder of the skill 'check' of module 'lint' could not be read to compare its content with what the launch recorded: ",
            paused.PauseReason,
            StringComparison.Ordinal);
        Assert.DoesNotContain("'greet'", paused.PauseReason, StringComparison.Ordinal);
        Assert.Equal(FlowRunLevers.PerformAgain(Step), paused.Lever);
        Assert.Empty(executor.Inner.Resumes);
        Assert.Single(executor.Inner.Stops);
        Assert.Equal(Scripts.Usage(4), paused.PauseUsage);
        Assert.Equal(1, paused.Spawns);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_retry_onto_unchanged_skills_resumes_the_session_as_before()
    {
        var executor = new GatedExecutor(new ScriptedExecutor(Answers()));
        await using RunningDaemon daemon = await StartAsync(executor, docs, lint);
        using var client = new DaemonClient(temp.Home);
        Guid flowRunId = await StartFlowRunAsync(client, "Unchanged skills");
        await executor.Holding.WaitAsync(TestPatience.Bound);

        // rewriting a file with the bytes it held changes nothing the hash covers
        File.WriteAllText(Path.Combine(greet, "SKILL.md"), "Say hello.");
        executor.Open();
        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");

        SessionHandle session = Assert.Single(executor.Inner.Spawns).Handle;
        Assert.Single(executor.Inner.Resumes, r => r.Handle == session);
        Assert.Equal(1, ended.Spawns);
        Assert.Equal(AgentStep.Sum(Scripts.Usage(4), Scripts.Usage(1)), ended.Steps.Single().Measurement);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_session_reattached_by_a_daemon_reading_its_modules_elsewhere_compares_the_folders_its_resume_would_copy()
    {
        var stalled = new GatedExecutor(new ScriptedExecutor(Answers()));
        Guid flowRunId;
        await using (RunningDaemon first = await StartAsync(stalled, docs, lint))
        {
            using var client = new DaemonClient(temp.Home);
            flowRunId = await StartFlowRunAsync(client, "Restarted");
            await stalled.Holding.WaitAsync(TestPatience.Bound);
            await FlowRunDriver.UntilAsync(
                async () => (await VisitAsync(first, flowRunId)).SessionId is not null,
                "the flow run names its agent step's session");
            await first.StopAsync(None);
        }

        SessionHandle issued = Assert.Single(stalled.Inner.Spawns).Handle;
        Assert.Empty(stalled.Inner.Stops);

        // The restarted daemon reads the same modules from another place, where the skills are as launched,
        // while the folder the session's resume would copy changed.
        using StandInModuleDirectory movedDocs = StandInModuleDirectory.Write("docs", "1.0.0");
        using StandInModuleDirectory movedLint = StandInModuleDirectory.Write("lint", "2.0.0");
        string movedGreet = movedDocs.WriteSkill("greet", "Say hello.", ("scripts/run.sh", "echo hi"));
        movedLint.WriteSkill("check", "Check it.", ("notes.md", "Look closely."));
        Assert.Equal(FolderHash.Of(greet), FolderHash.Of(movedGreet));
        File.WriteAllText(Path.Combine(greet, "SKILL.md"), "Changed while no daemon ran.");

        var answering = new GatedExecutor(stalled.Inner);
        answering.Open();
        await using RunningDaemon second = await StartAsync(answering, movedDocs, movedLint, registered: true);
        using var again = new DaemonClient(temp.Home);
        FlowRunView paused = await FlowRunDriver.UntilAsync(again, Project, flowRunId, "paused");

        Assert.Equal(
            $"Step '{Step}' did not resume the session agent 'writer' was launched in (session {Ids.Short(issued.Id)}) to retry its missing or invalid answer, "
                + "because the content of the skill 'greet' of module 'docs' no longer matches what the launch recorded; "
                + "the session was stopped, and performing the step again gives a new session each skill's current content.",
            paused.PauseReason);
        Assert.Equal(FlowRunLevers.PerformAgain(Step), paused.Lever);
        Assert.Single(answering.Inner.Reattaches, r => r.Handle == issued);
        Assert.Empty(answering.Inner.Resumes);
        Assert.Equal([issued], answering.Inner.Stops);
        Assert.Equal(Scripts.Usage(4), paused.PauseUsage);
        Assert.Equal(1, paused.Spawns);

        // performing the step again gives a new session the skills this daemon reads, and records their content
        await second.Services.GetRequiredService<FlowRunService>().ResumeAsync(Principal.LocalOwner, Project, flowRunId, "Take the new skills.", null, None);
        FlowRunView ended = await FlowRunDriver.UntilAsync(again, Project, flowRunId, "ended");
        Assert.Equal(2, ended.Spawns);
        Assert.Equal(
            [new LaunchedSkill("greet", "docs", "1.0.0", FolderHash.Of(movedGreet)), new LaunchedSkill("check", "lint", "2.0.0", FolderHash.Of(check))],
            (await LaunchesAsync(second, flowRunId))[^1].Skills);

        await second.StopAsync(None);
    }

    [Fact]
    public async Task A_members_retry_onto_changed_skills_ends_that_member_alone_as_a_lone_step_would_and_its_sibling_runs_on_to_its_answer()
    {
        var scripted = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["checker"] = [new ScriptEntry(null, "/transcripts/0.jsonl", Scripts.Usage(4)), Scripts.Answer("clean", 1)],
            ["reviewer-conformance"] = [Scripts.Answer("clean", 2)],
        });
        ScriptedHold checker = scripted.Hold("checker");
        ScriptedHold sibling = scripted.Hold("reviewer-conformance");
        await using RunningDaemon daemon = await StartAsync(scripted, docs, lint);
        DefinitionService definitions = daemon.Services.GetRequiredService<DefinitionService>();
        AgentDefinition checking = SoftwareAgents.ReviewerAdversarial with { Name = "checker", Skills = ["greet", "check"] };
        Definition draft = await definitions.DraftAsync(
            Principal.LocalOwner, DefinitionKind.Agent, DefinitionScope.Project, Project, checking.Name, AgentDefinition.CanonicalJson(checking), checking.Hash, null, None);
        await definitions.PublishAsync(Principal.LocalOwner, Project, draft.Id, None);
        await Publishing.FlowAsync(daemon, Project, new Flow
        {
            Name = "check",
            Accepts = ["task"],
            Outcome = "checked",
            Budget = 10m,
            SpawnCap = 4,
            Steps =
            [
                new FlowStep
                {
                    Name = "reviews",
                    Members = ["checker", "plain"],
                    Join = "verdict",
                    Transitions = [new FlowTransition { Field = "verdict", Value = FlowValue.Of("clean"), VisitCap = 1, Target = Flow.End }],
                },
                new FlowStep { Name = "checker", Agent = "checker", AnswerSchema = "review" },
                new FlowStep { Name = "plain", Agent = "reviewer-conformance", AnswerSchema = "review" },
            ],
        });
        using var client = new DaemonClient(temp.Home);
        ParcelView parcel = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "task", "Changed skills in a group", null), None);
        Guid flowRunId = (await FlowRunDriver.StartAsync(client, Project, parcel.Id, "check")).Id;
        await TestPatience.WithinAsync(patience => Task.WhenAll(checker.WaitingAsync(1, patience), sibling.WaitingAsync(1, patience)));

        Change(greet, "edited", "scripts/run.sh");
        checker.Release();
        FlowRunService flowRuns = daemon.Services.GetRequiredService<FlowRunService>();
        await FlowRunDriver.UntilAsync(
            async () => (await flowRuns.ShowAsync(Principal.LocalOwner, Project, flowRunId, None))?.OpenMember("checker")?.UnansweredAt is not null,
            "the member whose skills changed ends with no answer");

        // its session was stopped and not resumed, and its sibling still runs, neither stopped nor answered for
        SessionHandle ended = Assert.Single(scripted.Spawns, s => s.Agent == "checker").Handle;
        SessionHandle running = Assert.Single(scripted.Spawns, s => s.Agent == "reviewer-conformance").Handle;
        Assert.Equal([ended], scripted.Stops);
        Assert.Empty(scripted.Resumes);
        Assert.Equal(FlowRunStatus.Running, (await flowRuns.ShowAsync(Principal.LocalOwner, Project, flowRunId, None))?.Status);
        Assert.Single(sibling.Waiting);

        sibling.Release();
        FlowRunView paused = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "paused");

        string lone = $"Step 'checker' did not resume the session agent 'checker' was launched in (session {Ids.Short(ended.Id)}) to retry its missing or invalid answer, "
            + "because the content of the skill 'greet' of module 'docs' no longer matches what the launch recorded; "
            + "the session was stopped, and performing the step again gives a new session each skill's current content.";
        Assert.Equal($"Group step 'reviews' has no answer from member 'checker' ({lone}).", paused.PauseReason);
        Assert.Equal(lone, paused.Steps[1].Unanswered);
        Assert.Equal(Scripts.Usage(4).CostUsd, paused.Steps[1].Cost);
        Assert.Equal("clean", paused.Steps[2].Answer?.GetProperty("verdict").GetString());
        Assert.Contains(running, scripted.Stops);

        await daemon.StopAsync(None);
    }

    /// <summary>The writer's first answer is missing; every answer after it is valid.</summary>
    private static Dictionary<string, IReadOnlyList<ScriptEntry>> Answers() => new()
    {
        ["writer"] = [new ScriptEntry(null, "/transcripts/0.jsonl", Scripts.Usage(4)), Scripts.Answer("done", 1), Scripts.Answer("done", 2)],
    };

    /// <summary>Changes the skill's folder: edits a file's bytes, adds a file, or removes <paramref name="removable"/>.</summary>
    private static void Change(string folder, string change, string removable)
    {
        switch (change)
        {
            case "edited":
                File.AppendAllText(Path.Combine(folder, "SKILL.md"), " And more.");
                break;
            case "added":
                File.WriteAllText(Path.Combine(folder, "added.md"), "New.");
                break;
            case "removed":
                File.Delete(Path.Combine([folder, .. removable.Split('/')]));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(change), change, "Not a change this test makes.");
        }
    }

    /// <summary>
    /// Starts a daemon reading the two modules, and, unless the project is already
    /// <paramref name="registered"/>, registers it with both switched on and publishes the writer and its flow.
    /// </summary>
    private async Task<RunningDaemon> StartAsync(IAgentExecutor executor, StandInModuleDirectory first, StandInModuleDirectory second, bool registered = false)
    {
        RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor, ModulePaths = [first.Path, second.Path] }, None);
        if (registered)
        {
            return daemon;
        }

        await RegisteredProjects.AddAsync(daemon, Project, None);
        await daemon.Services.GetRequiredService<ProjectService>().SetModulesAsync(Principal.LocalOwner, Project, ["software", "docs", "lint"], None);
        DefinitionService definitions = daemon.Services.GetRequiredService<DefinitionService>();
        Definition draft = await definitions.DraftAsync(
            Principal.LocalOwner, DefinitionKind.Agent, DefinitionScope.Project, Project, Writer.Name,
            AgentDefinition.CanonicalJson(Writer), Writer.Hash, null, None);
        await definitions.PublishAsync(Principal.LocalOwner, Project, draft.Id, None);
        await Publishing.FlowAsync(daemon, Project, OneAgentStep);
        return daemon;
    }

    private static async Task<Guid> StartFlowRunAsync(DaemonClient client, string title)
    {
        ParcelView parcel = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "task", title, null), None);
        return (await FlowRunDriver.StartAsync(client, Project, parcel.Id, "write")).Id;
    }

    /// <summary>The launches the flow run recorded, in order.</summary>
    private static async Task<IReadOnlyList<AgentStepSpawned>> LaunchesAsync(RunningDaemon daemon, Guid flowRunId)
    {
        await using IQuerySession events = daemon.Services.GetRequiredService<IDocumentStore>().QuerySession(Project);
        IReadOnlyList<IEvent> stream = await events.Events.FetchStreamAsync(flowRunId, token: None);
        return [.. stream.Select(e => e.Data).OfType<AgentStepSpawned>()];
    }

    private static async Task<FlowRunStepEntry> VisitAsync(RunningDaemon daemon, Guid flowRunId)
    {
        FlowRun flowRun = await daemon.Services.GetRequiredService<FlowRunService>().ShowAsync(Principal.LocalOwner, Project, flowRunId, None)
            ?? throw new InvalidOperationException("The flow run is gone.");
        return flowRun.Steps[^1];
    }
}
