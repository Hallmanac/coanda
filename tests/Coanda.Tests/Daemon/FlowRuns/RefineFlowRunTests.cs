using System.Text.Json;
using Coanda.Cli;
using Coanda.Cli.Commands;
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
/// The shipped refine flow on the scripted executor and command runner, started by hand on a task in refine:
/// it checks the task's repo out read-only, runs the confined refine agent with the task's objective,
/// criteria, non-goals, and origin, and ends with the outcome <c>refined</c> on a <c>ready</c> answer or
/// <c>needs-work</c> on a <c>not-ready</c> one, leaving the task open at refine with its brief as it was.
/// A person's own move to build after that flow run has ended starts the build flow.
/// </summary>
public sealed class RefineFlowRunTests
{
    private const string Project = "alpha";
    private static readonly CancellationToken None = CancellationToken.None;

    private const string Ready = """{"verdict":"ready","summary":"Every file the task cites exists, and each criterion can be checked as written."}""";
    private const string NotReady = """{"verdict":"not-ready","summary":"The second criterion names no behaviour a reader could check."}""";

    private static ScriptedExecutor Refining(string answer) => new(new Dictionary<string, IReadOnlyList<ScriptEntry>>
    {
        ["refine"] = [new ScriptEntry(answer, "/transcripts/1.jsonl", Scripts.Usage(1))],
    });

    /// <summary>Starts a daemon whose refine agent answers <paramref name="answer"/>, in a project with one repo.</summary>
    private static async Task<(RunningDaemon Daemon, DaemonClient Client)> StartAsync(TemporaryHome temp, ScriptedExecutor executor)
    {
        RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor, CommandRunner = new ScriptedCommandRunner() }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        return (daemon, new DaemonClient(temp.Home));
    }

    /// <summary>Adds a task, which enters refine and starts no flow run, and sets its objective and criteria.</summary>
    private static async Task<ParcelView> BriefedTaskAsync(DaemonClient client)
    {
        ParcelView task = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "task", "Give the parcel type named fields", null), None);
        Assert.Equal("refine", task.Stage);
        Assert.Empty(await FlowRunDriver.OfParcelAsync(client, Project, task.Id));
        return await client.BriefAsync(Project, task.Id, pullRequest: false, None);
    }

    /// <summary>Starts the refine flow on the task by hand, as <c>coa flow start refine --parcel</c> does, and waits for it to end.</summary>
    private static async Task<FlowRunView> RefinedAsync(DaemonClient client, Guid taskId)
    {
        FlowRunView started = await FlowRunDriver.StartAsync(client, Project, taskId, "refine");
        Assert.Equal(("refine", SoftwareFlows.Refine.Hash), (started.FlowName, started.FlowHash));
        return await FlowRunDriver.UntilAsync(client, Project, started.Id, "ended");
    }

    private static Task<ParcelView> ShowAsync(DaemonClient client, Guid taskId) =>
        client.GetAsync<ParcelView>($"/parcels/{taskId}?project={Project}", None);

    /// <summary>The task as the refine flow run leaves it: open at refine, holding the brief it was given and nothing of the agent's.</summary>
    private static void AssertLeftAsWritten(ParcelView task)
    {
        Assert.Equal(("refine", null, null), (task.Stage, task.Resolution, task.LiveFlowRunId));
        Assert.Equal(TaskFields.ObjectiveValue, task.Fields.Single(f => f.Name == TaskFields.Objective).Value);
        Assert.Equal(TaskFields.CriteriaValue.Items, task.Fields.Single(f => f.Name == TaskFields.Criteria).Value?.Items);
        Assert.Null(task.Fields.Single(f => f.Name == TaskFields.NonGoals).Value);
    }

    [Fact]
    public async Task A_ready_answer_ends_the_refine_flow_run_with_refined_and_a_persons_move_to_build_after_it_passes_the_gate_and_starts_the_build_flow()
    {
        using var temp = new TemporaryHome();
        ScriptedExecutor executor = Refining(Ready);
        (RunningDaemon daemon, DaemonClient client) = await StartAsync(temp, executor);
        await using (daemon)
        using (client)
        {
            ParcelView task = await BriefedTaskAsync(client);

            FlowRunView ended = await RefinedAsync(client, task.Id);

            Assert.Equal("refined", ended.Outcome);
            Assert.Equal(["checkout", "refine"], ended.Steps.Select(s => s.Step));
            Assert.Equal(ScriptedCommandRunner.PrimaryHead, ended.Steps[0].Result.GetValueOrDefault().GetProperty("head").GetString());
            Assert.Equal("ready", ended.Steps[1].Answer.GetValueOrDefault().GetProperty("verdict").GetString());
            AssertLeftAsWritten(await ShowAsync(client, task.Id));

            // the confined refine agent ran in the checkout, with the task's brief and its origin in its context
            ScriptedSpawn spawn = Assert.Single(executor.Spawns);
            Assert.Equal("refine", spawn.Agent);
            Assert.Equal(temp.Home.FlowRunWorkPath(Project, ended.Id), spawn.WorkingDirectory);
            string[] context = spawn.Context.Split('\n');
            Assert.Contains($"{ContextAssembler.FieldLabel} `objective`: {Fences.Inline(TaskFields.ObjectiveValue.Text ?? string.Empty)}", context);
            Assert.Contains($"{ContextAssembler.FieldLabel} `criteria`:", context);
            Assert.All(TaskFields.CriteriaValue.Items ?? [], item => Assert.Contains($"- {Fences.Inline(item)}", context));
            Assert.Contains($"{ContextAssembler.FieldLabel} `non-goals`: {ContextAssembler.NotSet}", context);
            Assert.Contains("Source origin: this parcel records no origin", context);
            await using (IQuerySession session = daemon.Services.GetRequiredService<IDocumentStore>().QuerySession(Project))
            {
                IReadOnlyList<IEvent> stream = await session.Events.FetchStreamAsync(ended.Id, token: None);
                AgentStepSpawned spawned = Assert.Single(stream.Select(e => e.Data).OfType<AgentStepSpawned>());
                Assert.Equal(("refine", "refine", SoftwareAgents.Refine.Hash), (spawned.Step, spawned.Agent, spawned.AgentHash));
            }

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
    public async Task A_not_ready_answer_ends_the_refine_flow_run_with_needs_work_and_leaves_the_task_at_refine_as_written()
    {
        using var temp = new TemporaryHome();
        (RunningDaemon daemon, DaemonClient client) = await StartAsync(temp, Refining(NotReady));
        await using (daemon)
        using (client)
        {
            ParcelView task = await BriefedTaskAsync(client);

            FlowRunView ended = await RefinedAsync(client, task.Id);

            Assert.Equal("needs-work", ended.Outcome);
            Assert.Contains($"{"Outcome",-8}needs-work", FlowRunRendering.Show(ended));
            Assert.Equal(["checkout", "refine"], ended.Steps.Select(s => s.Step));
            AssertLeftAsWritten(await ShowAsync(client, task.Id));
            Assert.Single(await FlowRunDriver.OfParcelAsync(client, Project, task.Id));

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
            ["refine"] = [new ScriptEntry(Ready, "/transcripts/2.jsonl", Scripts.Usage(1))],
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

            FlowRunView ended = await RefinedAsync(client, taskId);

            Assert.Equal("refined", ended.Outcome);
            string[] context = executor.Spawns.Single(s => s.Agent == "refine").Context.Split('\n');
            Assert.Contains(context, line => line.StartsWith($"Source origin parcel: parcel {idea.Id}, type `idea`", StringComparison.Ordinal));
            Assert.Contains($"Source origin flow run: flow run {discovery.Id} of flow `discovery`", context);
            Assert.Contains($"{ContextAssembler.FieldLabel} `objective`: {Fences.Inline("The parser reads every form.")}", context);
            Assert.Contains($"{ContextAssembler.FieldLabel} `non-goals`:", context);
            Assert.Contains($"- {Fences.Inline("No pretty printer.")}", context);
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
