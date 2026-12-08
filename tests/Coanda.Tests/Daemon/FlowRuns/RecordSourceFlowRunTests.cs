using Coanda.Cli;
using Coanda.Core.Parcels;
using Coanda.Core.Registry;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Executors;
using Coanda.Daemon.Projects;
using Coanda.Modules.Software;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Daemon.FlowRuns;

/// <summary>
/// The discover step of the shipped discovery flow and the build, conformance-review, and fix steps of the
/// shipped build flow read the project's open decisions and lessons after every source they read before, from
/// the record module as <see cref="ModuleComposition"/> composes it: where the module is on, each step's context
/// lists a recorded decision with its claim and a recorded lesson with its text, and where it is hosted but off,
/// each says the two types are not present in the project, and both flow runs go the way they go without them.
/// </summary>
public sealed class RecordSourceFlowRunTests
{
    private const string Project = "alpha";
    private static readonly CancellationToken None = CancellationToken.None;

    private const string Claim = "Seal every class unless something inherits from it.";
    private const string Lesson = "A rebase keeps what both sides added to a count.";

    /// <summary>The labels of the sources each step read before it read the record, in the order it declares them.</summary>
    private static readonly Dictionary<string, string[]> EarlierSources = new(StringComparer.Ordinal)
    {
        ["discovery"] = ["Source `derive-parcels`:", "Source flow `discovery` step `discover`:"],
        ["build"] = [],
        ["reviewer-conformance"] = [],
        ["reviewer-security"] = [],
        ["fix"] = ["Source `gates`:", "Source `adversarial-review`:", "Source `conformance-review`:", "Source `security-review`:"],
    };

    /// <summary>The steps the build flow run visits on <see cref="Executor"/>'s answers, which pass through build, conformance-review, security-review, and fix.</summary>
    private static readonly string[] BuildPath =
    [
        "worktree", "build", "gates", "review-diff", "reviews", "adversarial-review", "conformance-review", "security-review", "fix",
        "gates", "review-diff", "reviews", "adversarial-review", "conformance-review", "security-review", "open-pr", "move-to-review",
    ];

    /// <summary>
    /// An executor whose discovery agent carries the idea forward, and whose conformance reviewer answers not-clean
    /// once, so the build flow run visits fix before the reviews pass.
    /// </summary>
    private static ScriptedExecutor Executor() => new(new Dictionary<string, IReadOnlyList<ScriptEntry>>
    {
        ["discovery"] = [new ScriptEntry("""{"verdict":"carry-forward","summary":"Still open."}""", "/transcripts/discovery.jsonl", Scripts.Usage(1))],
        ["build"] = [Scripts.Answer("done", 1)],
        ["reviewer-adversarial"] = [Scripts.Answer("clean", 2), Scripts.Answer("clean", 5)],
        ["reviewer-conformance"] =
        [
            new ScriptEntry("""{"verdict":"not-clean","findings":[{"title":"A criterion is unmet."}]}""", "/transcripts/conformance.jsonl", Scripts.Usage(3)),
            Scripts.Answer("clean", 6),
        ],
        ["reviewer-security"] = [Scripts.Answer("clean", 7), Scripts.Answer("clean", 8)],
        ["fix"] = [Scripts.Answer("done", 4)],
    });

    [Fact]
    public async Task Where_the_record_module_is_on_each_step_lists_the_recorded_decision_and_lesson_after_its_earlier_sources()
    {
        using var temp = new TemporaryHome();
        ScriptedExecutor executor = Executor();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await SetModulesAsync(daemon, SoftwareSteps.Module, ModuleComposition.RecordModule);
        using var client = new DaemonClient(temp.Home);
        ParcelView decision = await RecordedAsync(client, "decision", "Sealed classes", "claim", Claim);
        ParcelView lesson = await RecordedAsync(client, "lesson", "Counts on rebase", "lesson", Lesson);

        // The record module's distill-on-build-end trigger starts the distill flow run when the build flow run ends, and
        // the trigger loop runs on its own, so the distill agent's spawn may land before or after the spawns are read.
        // This test's subject is the record sources, and DistillTriggerTests holds the trigger itself, so the count and
        // order leave the distill agent out by name rather than wait for its flow run.
        await RunBothFlowsAsync(client, executor, leftOut: ["distill"]);

        string[] record =
        [
            "Source open parcels of type `decision`:",
            $"- parcel {decision.Id}, stage `recorded`, title `Sealed classes`",
            $"  - field `claim`: `{Claim}`",
            "Source open parcels of type `lesson`:",
            $"- parcel {lesson.Id}, stage `recorded`, title `Counts on rebase`",
            $"  - field `lesson`: `{Lesson}`",
        ];
        AssertEachStepClosesWith(executor, record);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task Where_the_record_module_is_hosted_but_off_each_step_says_the_types_are_not_present_and_the_flow_runs_go_as_before()
    {
        using var temp = new TemporaryHome();
        ScriptedExecutor executor = Executor();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await SetModulesAsync(daemon, SoftwareSteps.Module);
        using var client = new DaemonClient(temp.Home);

        // every spawn the executor recorded is counted, with no agent left out
        await RunBothFlowsAsync(client, executor, leftOut: []);

        AssertEachStepClosesWith(
            executor,
            [
                "Source open parcels of type `decision`: type `decision` is not present in this project",
                "Source open parcels of type `lesson`: type `lesson` is not present in this project",
            ]);

        await daemon.StopAsync(None);
    }

    private static Task SetModulesAsync(RunningDaemon daemon, params string[] modules) =>
        daemon.Services.GetRequiredService<ProjectService>().SetModulesAsync(Principal.LocalOwner, Project, modules, None);

    /// <summary>Adds a parcel of <paramref name="type"/> at its stage <c>recorded</c> and sets its <paramref name="field"/> to <paramref name="text"/>.</summary>
    private static async Task<ParcelView> RecordedAsync(DaemonClient client, string type, string title, string field, string text)
    {
        ParcelView added = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, type, title, "recorded"), None);
        Assert.Equal("recorded", added.Stage);
        return await client.PostAsync<ParcelView>("/parcels/set-field", new ParcelSetFieldRequest(Project, added.Id, field, FieldValue.OfText(text)), None);
    }

    /// <summary>
    /// Runs the shipped discovery flow on a new idea and the shipped build flow on a new task, each to its end, and
    /// holds each to the steps it visits and the outcome it ends with on <see cref="Executor"/>'s answers, and the
    /// executor's spawns, apart from those of the agents named in <paramref name="leftOut"/>, to the nine the two flow runs make.
    /// </summary>
    private static async Task RunBothFlowsAsync(DaemonClient client, ScriptedExecutor executor, string[] leftOut)
    {
        ParcelView idea = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "idea", "Weigh the record", null), None);
        await client.PostAsync<ParcelView>("/parcels/move", new ParcelMoveRequest(Project, idea.Id, "discovery"), None);
        FlowRunView discovery = await FlowRunDriver.UntilAsync(client, Project, (await FlowRunDriver.BoundAsync(client, Project, idea.Id)).Id, "ended");
        Assert.Equal(("discovery", SoftwareFlows.Discovery.Hash), (discovery.FlowName, discovery.FlowHash));
        Assert.Equal(["checkout", "discover"], discovery.Steps.Select(s => s.Step));
        Assert.Equal("carried-forward", discovery.Outcome);

        ParcelView task = await FlowRunDriver.TaskAtBuildAsync(client, Project, "Build with the record");
        FlowRunView build = await FlowRunDriver.UntilAsync(client, Project, (await FlowRunDriver.BoundAsync(client, Project, task.Id)).Id, "ended");
        Assert.Equal(("build", SoftwareFlows.Build.Hash), (build.FlowName, build.FlowHash));
        Assert.Equal(BuildPath, build.Steps.Select(s => s.Step));
        Assert.Equal("pr-opened", build.Outcome);

        // the reviews group's members spawn at the same time, so each pass's three may spawn in any order
        string[] agents = [.. executor.Spawns.Select(s => s.Agent).Where(a => !leftOut.Contains(a, StringComparer.Ordinal))];
        Assert.Equal(9, agents.Length);
        Assert.Equal(
            ["discovery", "build", "reviewer-adversarial", "reviewer-conformance", "reviewer-security", "fix", "reviewer-adversarial", "reviewer-conformance", "reviewer-security"],
            [.. agents[..2], .. agents[2..5].Order(StringComparer.Ordinal), agents[5], .. agents[6..].Order(StringComparer.Ordinal)]);
    }

    /// <summary>
    /// Holds the context of every spawn of the discovery, build, conformance reviewer, security reviewer, and fix agents to closing with
    /// <paramref name="record"/>, right after the lines of the sources its step read before it read the record.
    /// </summary>
    private static void AssertEachStepClosesWith(ScriptedExecutor executor, string[] record)
    {
        ScriptedSpawn[] spawns = [.. executor.Spawns.Where(s => EarlierSources.ContainsKey(s.Agent))];
        // the conformance and security reviewers spawn at the same time on each pass, so each pass's two may spawn in either order
        string[] agents = [.. spawns.Select(s => s.Agent)];
        Assert.Equal(
            ["discovery", "build", "reviewer-conformance", "reviewer-security", "fix", "reviewer-conformance", "reviewer-security"],
            [.. agents[..2], .. agents[2..4].Order(StringComparer.Ordinal), agents[4], .. agents[5..].Order(StringComparer.Ordinal)]);
        foreach (ScriptedSpawn spawn in spawns)
        {
            string[] lines = spawn.Context.Split('\n');
            string[] earlier = EarlierSources[spawn.Agent];
            // each check names the agent, spawn.Agent, as its reason
            Assert.True(lines.Length >= earlier.Length + record.Length, spawn.Agent);
            Assert.Equal(record, lines[^record.Length..]);
            string[] before = lines[^(earlier.Length + record.Length)..^record.Length];
            Assert.All(earlier.Zip(before), pair => Assert.StartsWith(pair.First, pair.Second, StringComparison.Ordinal));
            Assert.Equal(earlier.Length + 2, lines.Count(line => line.StartsWith("Source ", StringComparison.Ordinal)));
        }
    }
}
