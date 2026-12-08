using Coanda.Cli;
using Coanda.Cli.Commands;
using Coanda.Core.Agents;
using Coanda.Core.Definitions;
using Coanda.Core.FlowRuns.Events;
using Coanda.Core.Flows;
using Coanda.Core.Registry;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Definitions;
using Coanda.Daemon.Executors;
using Coanda.Daemon.FlowRuns;
using Coanda.Tests.Daemon.Executors;
using Fisher;
using JasperFx.Events;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Daemon.FlowRuns;

/// <summary>
/// Launches of an agent this node holds an overlay of: the launch runs on the overlay's model and effort and records that
/// model spec beside the published agent's unchanged hash; a cleared overlay leaves the next launch on the published
/// model spec; an overlay set against another vendor pauses the step before any session starts; a group member's launch
/// reads its own agent's overlay; and a session launched under an overlay keeps its model and effort across a daemon
/// restart, whatever became of the overlay since.
/// </summary>
public sealed class AgentOverlayFlowRunTests
{
    private const string Project = "alpha";
    private const string Valid = """{"verdict":"done","summary":"built"}""";
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly Principal Owner = Principal.LocalOwner;
    private static readonly ModelSpec Overlaid = new("claude-code", "claude-opus-5-5", "low");

    [Fact]
    public async Task A_launch_runs_on_the_overlay_records_its_model_spec_beside_the_published_hash_and_after_a_clear_runs_on_the_published_one()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>> { ["build"] = [Scripts.Answer("done", 1), Scripts.Answer("done", 2)] });
        await using RunningDaemon daemon = await StartAsync(temp, executor);
        using var client = new DaemonClient(temp.Home);
        AgentOverlayService overlays = daemon.Services.GetRequiredService<AgentOverlayService>();
        Flow flow = await PublishFlowAsync(daemon, "build");

        await overlays.SetAsync(Owner, Project, "build", Overlaid.Model, Overlaid.Effort, None);
        FlowRunView overlaid = await RunAsync(client, flow, "Under the overlay");

        Assert.Equal(Overlaid, Assert.Single(executor.Spawns).Model);
        FlowRunStepView step = Assert.Single(overlaid.Steps);
        Assert.Equal((SoftwareAgents.Build.Hash, Overlaid), (step.AgentHash, step.Model));
        Assert.Equal(SoftwareAgents.Build.Model, step.Published?.Model);
        IReadOnlyList<object> events = await EventsAsync(daemon, overlaid.Id);
        AgentStepSpawned spawned = Assert.Single(events.OfType<AgentStepSpawned>());
        AgentStepAnswered answered = Assert.Single(events.OfType<AgentStepAnswered>());
        Assert.Equal((SoftwareAgents.Build.Hash, Overlaid), (spawned.AgentHash, spawned.Model));
        Assert.Equal((SoftwareAgents.Build.Hash, Overlaid), (answered.AgentHash, answered.Model));
        Assert.Contains($"    model {Overlaid}  differs from its agent's published model spec {SoftwareAgents.Build.Model}", FlowRunRendering.Show(overlaid));

        await overlays.ClearAsync(Owner, Project, "build", None);
        FlowRunView published = await RunAsync(client, flow, "After the clear");

        Assert.Equal(SoftwareAgents.Build.Model, executor.Spawns[1].Model);
        Assert.Equal((SoftwareAgents.Build.Hash, SoftwareAgents.Build.Model), (published.Steps[0].AgentHash, published.Steps[0].Model));
        Assert.Contains($"    model {SoftwareAgents.Build.Model}", FlowRunRendering.Show(published));
        Assert.DoesNotContain(FlowRunRendering.Show(published), line => line.Contains("differs", StringComparison.Ordinal));

        // the list carries no published model spec, so nothing is marked from it
        FlowRunView listed = Assert.Single(await client.GetAsync<List<FlowRunView>>($"/flow-runs?project={Project}", None), f => f.Id == overlaid.Id);
        Assert.Null(listed.Steps[0].Published);
        Assert.Contains($"    model {Overlaid}", FlowRunRendering.Show(listed));

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task An_overlay_set_naming_the_agent_in_another_case_is_applied_to_its_launch()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>> { ["build"] = [Scripts.Answer("done", 1)] });
        await using RunningDaemon daemon = await StartAsync(temp, executor);
        using var client = new DaemonClient(temp.Home);
        AgentOverlayService overlays = daemon.Services.GetRequiredService<AgentOverlayService>();
        Flow flow = await PublishFlowAsync(daemon, "build");

        await overlays.SetAsync(Owner, Project, "BUILD", Overlaid.Model, Overlaid.Effort, None);
        FlowRunView overlaid = await RunAsync(client, flow, "Named in another case");

        Assert.Equal(Overlaid, Assert.Single(executor.Spawns).Model);
        Assert.Equal((SoftwareAgents.Build.Hash, Overlaid), (overlaid.Steps[0].AgentHash, overlaid.Steps[0].Model));
        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_launch_whose_published_agent_names_another_vendor_than_the_overlay_pauses_before_any_session_starts()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>> { ["outsider"] = [Scripts.Answer("done", 1)] });
        await using RunningDaemon daemon = await StartAsync(temp, executor);
        using var client = new DaemonClient(temp.Home);
        AgentOverlayService overlays = daemon.Services.GetRequiredService<AgentOverlayService>();
        await AgentOverlayTests.PublishAsync(daemon, "outsider", SoftwareAgents.Build.Model);
        await overlays.SetAsync(Owner, Project, "outsider", Overlaid.Model, Overlaid.Effort, None);
        var codex = new ModelSpec("codex", "gpt-5", "high");
        Definition republished = await AgentOverlayTests.PublishAsync(daemon, "outsider", codex);
        Flow flow = await PublishFlowAsync(daemon, "outsider");

        ParcelView parcel = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "task", "Another vendor", null), None);
        FlowRunView started = await FlowRunDriver.StartAsync(client, Project, parcel.Id, flow.Name);
        FlowRunView paused = await FlowRunDriver.UntilAsync(client, Project, started.Id, "paused");

        Assert.Equal(
            $"Step 'build' was not launched: this node's overlay of agent 'outsider' was set against the vendor 'claude-code', and the published agent it launches now (version {republished.ContentHash}) names the vendor 'codex'.",
            paused.PauseReason);
        Assert.Equal(FlowRunLevers.OverlayVendorChanged("build", AgentOverlayService.Commands(Project, "outsider")), paused.Lever);
        Assert.Contains("coa agent overlay set outsider", paused.Lever, StringComparison.Ordinal);
        Assert.Contains("coa agent overlay clear outsider", paused.Lever, StringComparison.Ordinal);
        Assert.Empty(executor.Spawns);
        Assert.Empty((await EventsAsync(daemon, started.Id)).OfType<AgentStepSpawned>());

        // once the overlay is cleared, a resume launches the agent on its published model spec
        await overlays.ClearAsync(Owner, Project, "outsider", None);
        await FlowRunDriver.ResumeAsync(client, Project, started.Id, null);
        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, started.Id, "ended");

        Assert.Equal(codex, Assert.Single(executor.Spawns).Model);
        Assert.Equal(codex, ended.Steps.Single(s => s.AgentHash is not null).Model);
        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_group_members_launch_runs_on_its_own_agents_overlay_and_its_siblings_on_their_published_model_spec()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["reviewer-adversarial"] = [Scripts.Answer("clean", 1)],
            ["reviewer-conformance"] = [Scripts.Answer("clean", 2)],
        });
        await using RunningDaemon daemon = await StartAsync(temp, executor);
        using var client = new DaemonClient(temp.Home);
        await daemon.Services.GetRequiredService<AgentOverlayService>().SetAsync(Owner, Project, "reviewer-adversarial", Overlaid.Model, Overlaid.Effort, None);
        Flow flow = await Publishing.FlowAsync(daemon, Project, new Flow
        {
            Name = "pair",
            Accepts = ["task"],
            Outcome = "alike",
            Budget = 10m,
            SpawnCap = 4,
            Steps =
            [
                new FlowStep
                {
                    Name = "reviews",
                    Members = ["adversarial", "conformance"],
                    Join = "verdict",
                    Transitions =
                    [
                        new FlowTransition { Field = "settled", Value = FlowValue.Of("alike"), VisitCap = 1, Target = Flow.End },
                        new FlowTransition { Field = "settled", Value = FlowValue.Of("mixed"), VisitCap = 1, Target = Flow.End, Outcome = "mixed" },
                    ],
                },
                new FlowStep { Name = "adversarial", Agent = "reviewer-adversarial", AnswerSchema = "review" },
                new FlowStep { Name = "conformance", Agent = "reviewer-conformance", AnswerSchema = "review" },
            ],
        });

        FlowRunView ended = await RunAsync(client, flow, "Two members");

        Assert.Equal(Overlaid, Assert.Single(executor.Spawns, s => s.Agent == "reviewer-adversarial").Model);
        Assert.Equal(SoftwareAgents.ReviewerConformance.Model, Assert.Single(executor.Spawns, s => s.Agent == "reviewer-conformance").Model);
        FlowRunStepView adversarial = ended.Steps.Single(s => s.Step == "adversarial");
        Assert.Equal((SoftwareAgents.ReviewerAdversarial.Hash, Overlaid), (adversarial.AgentHash, adversarial.Model));
        Assert.Contains($"    model {Overlaid}  differs from its agent's published model spec {SoftwareAgents.ReviewerAdversarial.Model}", FlowRunRendering.Show(ended));
        await daemon.StopAsync(None);
    }

    [Theory]
    [InlineData("changed")]
    [InlineData("cleared")]
    public async Task A_session_launched_under_an_overlay_keeps_its_model_and_effort_on_its_retry_after_a_restart_whatever_became_of_the_overlay(string then)
    {
        using var temp = new TemporaryHome();
        using var fake = new FakeClaude(Answer("I am not sure.", waitFor: "release"), Answer(Valid));
        Guid flowRunId;
        await using (RunningDaemon first = await StartAsync(temp, fake.Executor(temp.Home)))
        {
            using var client = new DaemonClient(temp.Home);
            await first.Services.GetRequiredService<AgentOverlayService>().SetAsync(Owner, Project, "build", Overlaid.Model, Overlaid.Effort, None);
            FlowRunService flowRuns = first.Services.GetRequiredService<FlowRunService>();
            ParcelView parcel = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "task", "Across a restart", null), None);
            flowRunId = (await FlowRunDriver.StartAsync(client, Project, parcel.Id, (await PublishFlowAsync(first, "build")).Name)).Id;
            await FlowRunDriver.UntilAsync(
                async () => fake.Starts.Count == 1
                    && (await flowRuns.ShowAsync(Owner, Project, flowRunId, None))?.Current?.SessionId is not null,
                "the flow run names its running session");
            await first.StopAsync(None);
        }

        Assert.Equal((Overlaid.Model, Overlaid.Effort), (fake.Starts[0].After("--model"), fake.Starts[0].After("--effort")));

        await using RunningDaemon second = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = fake.Executor(temp.Home) }, None);
        using var again = new DaemonClient(temp.Home);
        AgentOverlayService overlays = second.Services.GetRequiredService<AgentOverlayService>();
        if (then == "changed")
        {
            await overlays.SetAsync(Owner, Project, "build", "claude-haiku-5-5", "medium", None);
        }
        else
        {
            await overlays.ClearAsync(Owner, Project, "build", None);
        }

        fake.Release();
        FlowRunView ended = await FlowRunDriver.UntilAsync(again, Project, flowRunId, "ended");

        // the retry is a resume of the same session, and runs on the model and effort its launch recorded
        Assert.Equal(2, fake.Starts.Count);
        Assert.Equal(fake.Starts[0].After("--session-id"), fake.Starts[1].After("--resume"));
        Assert.Equal((Overlaid.Model, Overlaid.Effort), (fake.Starts[1].After("--model"), fake.Starts[1].After("--effort")));
        FlowRunStepView step = Assert.Single(ended.Steps);
        Assert.Equal((SoftwareAgents.Build.Hash, Overlaid), (step.AgentHash, step.Model));
        await second.StopAsync(None);
    }

    private static async Task<RunningDaemon> StartAsync(TemporaryHome temp, IAgentExecutor executor)
    {
        RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        return daemon;
    }

    private static async Task<FlowRunView> RunAsync(DaemonClient client, Flow flow, string title)
    {
        ParcelView parcel = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "task", title, null), None);
        FlowRunView started = await FlowRunDriver.StartAsync(client, Project, parcel.Id, flow.Name);
        return await FlowRunDriver.UntilAsync(client, Project, started.Id, "ended");
    }

    private static Task<Flow> PublishFlowAsync(RunningDaemon daemon, string agent) => Publishing.FlowAsync(daemon, Project, new Flow
    {
        Name = $"judge-with-{agent}",
        Accepts = ["task"],
        Outcome = "built",
        Budget = 3m,
        SpawnCap = 2,
        Steps =
        [
            new FlowStep
            {
                Name = "build",
                Agent = agent,
                AnswerSchema = "build",
                Transitions = [new FlowTransition { Field = "verdict", Value = FlowValue.Of("done"), VisitCap = 1, Target = Flow.End }],
            },
        ],
    });

    private static async Task<IReadOnlyList<object>> EventsAsync(RunningDaemon daemon, Guid flowRunId)
    {
        await using IQuerySession session = daemon.Services.GetRequiredService<IDocumentStore>().QuerySession(Project);
        IReadOnlyList<IEvent> stream = await session.Events.FetchStreamAsync(flowRunId, token: None);
        return [.. stream.Select(e => e.Data)];
    }

    private static object Answer(string reply, string? waitFor = null) => new
    {
        reply,
        waitFor,
        totalCost = 0.1m,
        turns = 2,
        durationMs = 1500,
        usage = new { input = 10, output = 20, cacheCreation = 30, cacheRead = 40 },
        sinceLast = new Dictionary<string, object> { ["claude-sonnet-5-5"] = new { input = 10, output = 20, cacheCreation = 30, cacheRead = 40, cost = 0.1m } },
    };
}
