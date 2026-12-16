using System.Text.Json;
using Coanda.Cli;
using Coanda.Cli.Commands;
using Coanda.Core;
using Coanda.Core.FlowRuns.Events;
using Coanda.Core.Parcels;
using Coanda.Core.Registry;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Executors;
using Coanda.Daemon.Projects;
using Coanda.Daemon.SystemSteps;
using Coanda.Tests.Daemon.Commands;
using Fisher;
using JasperFx.Events;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Daemon.FlowRuns;

/// <summary>
/// The shipped refine flow on the scripted executor and command runner, started by hand on a task in refine, which
/// the test daemon's task type does not start at creation (<see cref="SoftwareModules.WithoutTriggers"/>; the
/// shipped binding's start is <see cref="RefineOnCreationTests"/>'s subject):
/// it checks the task's repo out read-only, runs the confined refine agent with the task's objective,
/// criteria, non-goals, and origin, runs the confined challenger after a <c>ready</c> answer, and then
/// pauses at the person's step whatever the verdicts were. The person's <c>finish</c> ends the flow run with
/// <c>refined</c>, leaving the task open at refine with its fields as they stand, and <c>recheck</c> checks the
/// primary branch out again and runs the refine step again on the task's current fields. A person's own move to build after the flow run has ended
/// starts the build flow, and the same move during the pause is refused.
/// </summary>
public sealed class RefineFlowRunTests
{
    private const string Project = "alpha";
    private static readonly CancellationToken None = CancellationToken.None;

    private const string Ready = """{"verdict":"ready","summary":"Every file the task cites exists, and each criterion can be checked as written."}""";
    private const string NotReady = """{"verdict":"not-ready","summary":"The second criterion names no behaviour a reader could check."}""";
    private const string Clean = """{"verdict":"clean","summary":"No recorded decision conflicts with the task, and its non-goals bound it."}""";

    private static ScriptEntry Answering(string answer, int transcript) => new(answer, $"/transcripts/{transcript}.jsonl", Scripts.Usage(1));

    private static ScriptedExecutor Refining(string answer) => new(new Dictionary<string, IReadOnlyList<ScriptEntry>>
    {
        ["refine"] = [Answering(answer, 1)],
        ["challenger"] = [Answering(Clean, 2)],
    });

    /// <summary>Starts a daemon whose agents answer as <paramref name="executor"/> scripts them, in a project with one repo.</summary>
    private static async Task<(RunningDaemon Daemon, DaemonClient Client)> StartAsync(TemporaryHome temp, ScriptedExecutor executor)
    {
        RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor, CommandRunner = new ScriptedCommandRunner() }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        return (daemon, new DaemonClient(temp.Home));
    }

    /// <summary>Adds a task, which enters refine and, under the test daemon's task type, starts no flow run, and sets its objective and criteria.</summary>
    private static async Task<ParcelView> BriefedTaskAsync(DaemonClient client)
    {
        ParcelView task = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "task", "Give the parcel type named fields", null), None);
        Assert.Equal("refine", task.Stage);
        Assert.Empty(await FlowRunDriver.OfParcelAsync(client, Project, task.Id));
        return await client.BriefAsync(Project, task.Id, pullRequest: false, None);
    }

    /// <summary>
    /// Starts the refine flow on the task by hand, as <c>coa flow start refine --parcel</c> does, and waits for it
    /// to pause at the person's step, failing if it pauses anywhere else.
    /// </summary>
    private static async Task<FlowRunView> DecidingAsync(DaemonClient client, Guid taskId)
    {
        FlowRunView started = await FlowRunDriver.StartAsync(client, Project, taskId, "refine");
        Assert.Equal(("refine", SoftwareFlows.Refine.Hash), (started.FlowName, started.FlowHash));
        return await AtDecideAsync(client, started.Id);
    }

    /// <summary>Waits for the refine flow run <paramref name="flowRunId"/> to pause at the person's step.</summary>
    private static async Task<FlowRunView> AtDecideAsync(DaemonClient client, Guid flowRunId)
    {
        FlowRunView paused = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "paused");
        Assert.Equal("decide", paused.CurrentStep);
        return paused;
    }

    /// <summary>Answers the person's step with <c>finish</c> and waits for the flow run to end.</summary>
    private static async Task<FlowRunView> FinishedAsync(DaemonClient client, Guid flowRunId)
    {
        await FlowRunDriver.ResumeAsync(client, Project, flowRunId, null, "finish");
        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");
        Assert.Equal("refined", ended.Outcome);
        return ended;
    }

    private static Task<ParcelView> ShowAsync(DaemonClient client, Guid taskId) =>
        client.GetAsync<ParcelView>($"/parcels/{taskId}?project={Project}", None);

    /// <summary>The task as the refine flow run leaves it: open at refine, holding the brief it was given and nothing of the agents'.</summary>
    private static void AssertLeftAsWritten(ParcelView task)
    {
        Assert.Equal(("refine", null, null), (task.Stage, task.Resolution, task.LiveFlowRunId));
        Assert.Equal(TaskFields.ObjectiveValue, task.Fields.Single(f => f.Name == TaskFields.Objective).Value);
        Assert.Equal(TaskFields.CriteriaValue.Items, task.Fields.Single(f => f.Name == TaskFields.Criteria).Value?.Items);
        Assert.Null(task.Fields.Single(f => f.Name == TaskFields.NonGoals).Value);
    }

    [Fact]
    public async Task A_ready_and_clean_refine_flow_run_pauses_for_a_person_that_attention_lists_and_a_move_to_build_publishes_only_after_the_ending_answer()
    {
        using var temp = new TemporaryHome();
        ScriptedExecutor executor = Refining(Ready);
        (RunningDaemon daemon, DaemonClient client) = await StartAsync(temp, executor);
        await using (daemon)
        using (client)
        {
            ParcelView task = await BriefedTaskAsync(client);

            FlowRunView paused = await DecidingAsync(client, task.Id);

            Assert.Equal(["checkout", "refine", "challenge", "decide"], paused.Steps.Select(s => s.Step));
            Assert.Equal(ScriptedCommandRunner.PrimaryHead, paused.Steps[0].Result.GetValueOrDefault().GetProperty("head").GetString());
            Assert.Equal("ready", paused.Steps[1].Answer.GetValueOrDefault().GetProperty("verdict").GetString());
            Assert.Equal("clean", paused.Steps[2].Answer.GetValueOrDefault().GetProperty("verdict").GetString());

            // the pause is a person's step that attention lists, with the step's lever
            List<AttentionView> attention = await client.GetAsync<List<AttentionView>>($"/attention?project={Project}", None);
            AttentionView listed = Assert.Single(attention, a => a.FlowRunId == paused.Id);
            Assert.Equal(("refine", "decide", task.Id), (listed.FlowName, listed.Step, listed.ParcelId));
            Assert.Equal(SoftwareFlows.Refine.Step("decide")!.Arguments["lever"].GetString(), listed.Lever);

            // the confined refine agent ran in the checkout, with the task's brief and its origin in its context
            Assert.Equal(["refine", "challenger"], executor.Spawns.Select(s => s.Agent));
            ScriptedSpawn spawn = executor.Spawns[0];
            Assert.Equal(temp.Home.FlowRunWorkPath(Project, paused.Id), spawn.WorkingDirectory);
            string[] context = spawn.Context.Split('\n');
            Assert.Contains($"{ContextAssembler.FieldLabel} `objective`: {Fences.Inline(TaskFields.ObjectiveValue.Text ?? string.Empty)}", context);
            Assert.Contains($"{ContextAssembler.FieldLabel} `criteria`:", context);
            Assert.All(TaskFields.CriteriaValue.Items ?? [], item => Assert.Contains($"- {Fences.Inline(item)}", context));
            Assert.Contains($"{ContextAssembler.FieldLabel} `non-goals`: {ContextAssembler.NotSet}", context);
            Assert.Contains("Source origin: this parcel records no origin", context);

            // and the challenger in the same checkout, with the same fields, the origin, the refiner's answer, and the record
            ScriptedSpawn challenger = executor.Spawns[1];
            Assert.Equal(spawn.WorkingDirectory, challenger.WorkingDirectory);
            string[] challenged = challenger.Context.Split('\n');
            Assert.Contains($"{ContextAssembler.FieldLabel} `objective`: {Fences.Inline(TaskFields.ObjectiveValue.Text ?? string.Empty)}", challenged);
            Assert.Contains($"{ContextAssembler.FieldLabel} `non-goals`: {ContextAssembler.NotSet}", challenged);
            Assert.Contains("Source origin: this parcel records no origin", challenged);
            string refined = Assert.Single(challenged, line => line.StartsWith($"{ContextAssembler.SourceLabel} `refine`: visit 1, recorded ", StringComparison.Ordinal));
            Assert.Contains("Every file the task cites exists", refined, StringComparison.Ordinal);
            Assert.Contains(challenged, line => line.StartsWith($"{ContextAssembler.SourceLabel} open parcels of type `decision`:", StringComparison.Ordinal));
            Assert.Contains(challenged, line => line.StartsWith($"{ContextAssembler.SourceLabel} open parcels of type `lesson`:", StringComparison.Ordinal));

            await using (IQuerySession session = daemon.Services.GetRequiredService<IDocumentStore>().QuerySession(Project))
            {
                IReadOnlyList<IEvent> stream = await session.Events.FetchStreamAsync(paused.Id, token: None);
                Assert.Equal(
                    [("refine", "refine", SoftwareAgents.Refine.Hash), ("challenge", "challenger", SoftwareAgents.Challenger.Hash)],
                    stream.Select(e => e.Data).OfType<AgentStepSpawned>().Select(s => (s.Step, s.Agent, s.AgentHash)));
            }

            // the person's move to build during the pause is refused, and the task stays at refine
            DomainException refused = await Assert.ThrowsAsync<DomainException>(
                () => client.PostAsync<ParcelView>("/parcels/move", new ParcelMoveRequest(Project, task.Id, "build"), None));
            Assert.Contains("only that flow run moves it", refused.Message, StringComparison.Ordinal);
            Assert.Equal("refine", (await ShowAsync(client, task.Id)).Stage);

            FlowRunView ended = await FinishedAsync(client, paused.Id);
            Assert.Equal(["checkout", "refine", "challenge", "decide"], ended.Steps.Select(s => s.Step));
            AssertLeftAsWritten(await ShowAsync(client, task.Id));
            Assert.Equal(2, executor.Spawns.Count);

            // the person's own move to build, made after the refine flow run has ended, passes the required-fields gate and starts the build flow
            ParcelView moved = await client.PostAsync<ParcelView>("/parcels/move", new ParcelMoveRequest(Project, task.Id, "build"), None);
            Assert.Equal("build", moved.Stage);
            FlowRunView? build = null;
            await FlowRunDriver.UntilAsync(
                async () =>
                {
                    build = (await FlowRunDriver.OfParcelAsync(client, Project, task.Id)).SingleOrDefault(f => f.FlowName == "build");
                    return build is not null;
                },
                "the move to build starts the build flow");
            Assert.NotNull(build);
            Assert.Equal(SoftwareFlows.Build.Hash, build.FlowHash);
            Assert.StartsWith("binding:task/build/build:entry:", build.StartedBy, StringComparison.Ordinal);
            Assert.Equal(["refine", "build"], (await FlowRunDriver.OfParcelAsync(client, Project, task.Id)).OrderBy(f => f.StartedAt).Select(f => f.FlowName));

            await daemon.StopAsync(None);
        }
    }

    [Fact]
    public async Task A_not_ready_answer_goes_straight_to_the_person_and_the_ending_answer_leaves_the_task_at_refine_as_written()
    {
        using var temp = new TemporaryHome();
        ScriptedExecutor executor = Refining(NotReady);
        (RunningDaemon daemon, DaemonClient client) = await StartAsync(temp, executor);
        await using (daemon)
        using (client)
        {
            ParcelView task = await BriefedTaskAsync(client);

            FlowRunView paused = await DecidingAsync(client, task.Id);

            // the challenger does not run on a task the refiner found not ready
            Assert.Equal(["checkout", "refine", "decide"], paused.Steps.Select(s => s.Step));
            Assert.Equal(["refine"], executor.Spawns.Select(s => s.Agent));

            FlowRunView ended = await FinishedAsync(client, paused.Id);
            Assert.Contains($"{"Outcome",-8}refined", FlowRunRendering.Show(ended));
            AssertLeftAsWritten(await ShowAsync(client, task.Id));
            Assert.Single(await FlowRunDriver.OfParcelAsync(client, Project, task.Id));

            await daemon.StopAsync(None);
        }
    }

    [Fact]
    public async Task A_person_who_revises_the_task_during_the_pause_and_answers_recheck_has_both_agent_steps_run_again_on_the_current_fields()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["refine"] = [Answering(NotReady, 1), Answering(Ready, 2)],
            ["challenger"] = [Answering(Clean, 3)],
        });
        (RunningDaemon daemon, DaemonClient client) = await StartAsync(temp, executor);
        await using (daemon)
        using (client)
        {
            ParcelView task = await BriefedTaskAsync(client);
            FlowRunView paused = await DecidingAsync(client, task.Id);

            // a person's set-field is not refused under the paused flow run
            FieldValue nonGoals = FieldValue.OfItems("No migration of existing parcels.");
            await client.PostAsync<ParcelView>("/parcels/set-field", new ParcelSetFieldRequest(Project, task.Id, TaskFields.NonGoals, nonGoals), None);
            await FlowRunDriver.ResumeAsync(client, Project, paused.Id, null, "recheck");

            string[] twice = ["checkout", "refine", "decide", "checkout", "refine", "challenge", "decide"];
            FlowRunView? again = null;
            await FlowRunDriver.UntilAsync(
                async () =>
                {
                    again = await FlowRunDriver.ShowAsync(client, Project, paused.Id);
                    return again is { Status: "paused", CurrentStep: "decide" } && again.Steps.Count == twice.Length;
                },
                "the recheck runs both agent steps and pauses at the person's step again");
            Assert.NotNull(again);
            Assert.Equal(twice, again.Steps.Select(s => s.Step));
            Assert.Equal(["refine", "refine", "challenger"], executor.Spawns.Select(s => s.Agent));
            foreach (ScriptedSpawn spawn in executor.Spawns.Skip(1))
            {
                // each check names the agent, spawn.Agent, as its reason
                Assert.Contains($"- {Fences.Inline("No migration of existing parcels.")}", spawn.Context.Split('\n'));
            }

            await FinishedAsync(client, paused.Id);
            ParcelView finished = await ShowAsync(client, task.Id);
            Assert.Equal(("refine", null, null), (finished.Stage, finished.Resolution, finished.LiveFlowRunId));
            Assert.Equal(nonGoals.Items, finished.Fields.Single(f => f.Name == TaskFields.NonGoals).Value?.Items);

            await daemon.StopAsync(None);
        }
    }

    [Fact]
    public async Task The_refine_agents_context_carries_the_origin_of_a_task_derived_from_an_idea()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["discovery"] =
            [
                new ScriptEntry(
                    """{"verdict":"derive","summary":"One task.","parcels":[{"type":"task","title":"Write the parser","fields":{"objective":{"text":"The parser reads every form."},"criteria":{"items":["A test parses each form."]},"non-goals":{"items":["No pretty printer."]}}}]}""",
                    "/transcripts/1.jsonl",
                    Scripts.Usage(1)),
            ],
            ["refine"] = [Answering(Ready, 2)],
            ["challenger"] = [Answering(Clean, 3)],
        });
        (RunningDaemon daemon, DaemonClient client) = await StartAsync(temp, executor);
        await using (daemon)
        using (client)
        {
            ParcelView idea = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "idea", "Split the work", null), None);
            await client.PostAsync<ParcelView>("/parcels/move", new ParcelMoveRequest(Project, idea.Id, "discovery"), None);
            FlowRunView discovery = await FlowRunDriver.BoundAsync(client, Project, idea.Id);
            await FlowRunDriver.UntilAsync(client, Project, discovery.Id, "paused");
            await FlowRunDriver.ResumeAsync(client, Project, discovery.Id, null, "pursue");
            FlowRunView derived = await FlowRunDriver.UntilAsync(client, Project, discovery.Id, "ended");
            JsonElement result = derived.Steps[^1].Result ?? throw new InvalidOperationException("The derive-parcels step recorded no result.");
            Guid taskId = Guid.Parse(result.GetProperty(DeriveParcelsSystemStep.ParcelIdsMember)[0].GetString() ?? string.Empty);

            FlowRunView paused = await DecidingAsync(client, taskId);
            await FinishedAsync(client, paused.Id);

            foreach (string agent in new[] { "refine", "challenger" })
            {
                // each check names the agent as its reason
                string[] context = executor.Spawns.Single(s => s.Agent == agent).Context.Split('\n');
                Assert.Contains(context, line => line.StartsWith($"Source origin parcel: parcel {idea.Id}, type `idea`", StringComparison.Ordinal));
                Assert.Contains($"Source origin flow run: flow run {discovery.Id} of flow `discovery`", context);
                Assert.Contains($"{ContextAssembler.FieldLabel} `objective`: {Fences.Inline("The parser reads every form.")}", context);
                Assert.Contains($"{ContextAssembler.FieldLabel} `non-goals`:", context);
                Assert.Contains($"- {Fences.Inline("No pretty printer.")}", context);
            }

            ParcelView task = await ShowAsync(client, taskId);
            Assert.Equal(("refine", null), (task.Stage, task.Resolution));

            await daemon.StopAsync(None);
        }
    }

    [Fact]
    public async Task A_refine_flow_run_in_a_project_without_a_repo_pauses_at_its_checkout_and_spawns_no_agent()
    {
        using var temp = new TemporaryHome();
        ScriptedExecutor executor = Refining(Ready);
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor, CommandRunner = new ScriptedCommandRunner() }, None);
        await daemon.Services.GetRequiredService<ProjectService>().AddAsync(Principal.LocalOwner, Project, null, [], None);
        using var client = new DaemonClient(temp.Home);
        ParcelView task = await BriefedTaskAsync(client);

        FlowRunView started = await FlowRunDriver.StartAsync(client, Project, task.Id, "refine");
        FlowRunView paused = await FlowRunDriver.UntilAsync(client, Project, started.Id, "paused");

        Assert.Equal("checkout", paused.CurrentStep);
        Assert.Empty(executor.Spawns);
        Assert.Equal("refine", (await ShowAsync(client, task.Id)).Stage);

        await daemon.StopAsync(None);
    }
}
