using System.Globalization;
using Coanda.Cli;
using Coanda.Modules.Software;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Sdk.Commands;
using Coanda.Daemon.Executors;
using Coanda.Tests.Daemon.Commands;

namespace Coanda.Tests.Daemon.FlowRuns;

/// <summary>
/// The shipped build flow's fix step is spawned with the latest gates result and review findings
/// recorded on its flow run, so it acts on what routed it there, and with nothing older, followed by the
/// project's decisions and lessons. All three reviewers run on every pass of the reviews group, so a fix after a
/// review sees the three reviews of that pass.
/// </summary>
public sealed class FixContextFlowRunTests
{
    private const string Project = "alpha";
    private static readonly CancellationToken None = CancellationToken.None;

    private static ScriptEntry Review(string verdict, string finding, int ordinal) => new(
        $$"""{"verdict":"{{verdict}}","findings":[{"title":"{{finding}}"}]}""",
        $"/transcripts/review-{ordinal}.jsonl",
        Scripts.Usage(ordinal));

    /// <summary>The line the fix step's context holds for <paramref name="step"/>'s visit numbered <paramref name="visit"/> on <paramref name="flowRun"/>.</summary>
    private static string SourceLine(FlowRunView flowRun, string step, int visit)
    {
        FlowRunStepView recorded = flowRun.Steps.Where(s => s.Step == step).ElementAt(visit - 1);
        string document = recorded.Answer?.GetRawText() ?? recorded.Result?.GetRawText() ?? "missing";
        string at = recorded.RecordedAt?.ToString("O", CultureInfo.InvariantCulture) ?? "missing";
        return $"Source {Fences.Inline(step)}: visit {visit}, recorded {at}: {Fences.Inline(document)}";
    }

    /// <summary>
    /// The lines the fix step's context closes with after its step sources, on a project the record module is off for,
    /// as it is for every project by default.
    /// </summary>
    private static readonly string[] RecordOff =
    [
        "Source open parcels of type `decision`: type `decision` is not present in this project",
        "Source open parcels of type `lesson`: type `lesson` is not present in this project",
    ];

    [Fact]
    public async Task Each_fix_spawn_carries_the_latest_gates_result_and_review_findings_and_nothing_older()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["build"] = [Scripts.Answer("done", 1)],
            ["reviewer-adversarial"] =
            [
                Review("not-clean", "The first finding.", 2),
                Review("not-clean", "The second finding.", 4),
                Review("clean", "Nothing left.", 6),
            ],
            ["fix"] = [Scripts.Answer("done", 3), Scripts.Answer("done", 5)],
            ["reviewer-conformance"] =
            [
                Review("clean", "Conforms at first.", 7),
                Review("clean", "Conforms again.", 8),
                Review("clean", "Conforms.", 9),
            ],
            ["reviewer-security"] =
            [
                Review("clean", "Nothing bears on security.", 10),
                Review("clean", "Still nothing.", 11),
                Review("clean", "Safe.", 12),
            ],
        });
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        using var client = new DaemonClient(temp.Home);
        ParcelView parcel = await FlowRunDriver.TaskAtBuildAsync(client, Project, "Fix what the reviews found");

        FlowRunView flowRun = await FlowRunDriver.UntilAsync(client, Project, (await FlowRunDriver.BoundAsync(client, Project, parcel.Id)).Id, "ended");

        Assert.Equal(
            [
                "worktree", "build", "gates", "review-diff", "reviews", "adversarial-review", "conformance-review", "security-review", "fix",
                "gates", "review-diff", "reviews", "adversarial-review", "conformance-review", "security-review", "fix",
                "gates", "review-diff", "reviews", "adversarial-review", "conformance-review", "security-review", "open-pr", "move-to-review",
            ],
            flowRun.Steps.Select(s => s.Step));
        string[][] fixes = [.. executor.Spawns.Where(s => s.Agent == "fix").Select(s => s.Context.Split('\n'))];
        Assert.Equal(2, fixes.Length);

        Assert.Equal(
            [SourceLine(flowRun, "gates", 1), SourceLine(flowRun, "adversarial-review", 1), SourceLine(flowRun, "conformance-review", 1), SourceLine(flowRun, "security-review", 1)],
            fixes[0][^6..^2]);
        Assert.Contains("""{"verdict":"done",""", fixes[0][^6], StringComparison.Ordinal);
        Assert.EndsWith("""`{"verdict":"not-clean","findings":[{"title":"The first finding."}]}`""", fixes[0][^5], StringComparison.Ordinal);
        Assert.EndsWith("""`{"verdict":"clean","findings":[{"title":"Conforms at first."}]}`""", fixes[0][^4], StringComparison.Ordinal);
        Assert.EndsWith("""`{"verdict":"clean","findings":[{"title":"Nothing bears on security."}]}`""", fixes[0][^3], StringComparison.Ordinal);

        Assert.Equal(
            [SourceLine(flowRun, "gates", 2), SourceLine(flowRun, "adversarial-review", 2), SourceLine(flowRun, "conformance-review", 2), SourceLine(flowRun, "security-review", 2)],
            fixes[1][^6..^2]);
        Assert.EndsWith("""`{"verdict":"not-clean","findings":[{"title":"The second finding."}]}`""", fixes[1][^5], StringComparison.Ordinal);
        Assert.EndsWith("""`{"verdict":"clean","findings":[{"title":"Conforms again."}]}`""", fixes[1][^4], StringComparison.Ordinal);
        Assert.EndsWith("""`{"verdict":"clean","findings":[{"title":"Still nothing."}]}`""", fixes[1][^3], StringComparison.Ordinal);
        Assert.All(fixes, f => Assert.Equal(RecordOff, f[^2..]));
        string second = string.Join('\n', fixes[1]);
        Assert.DoesNotContain("visit 1,", second, StringComparison.Ordinal);
        Assert.DoesNotContain("The first finding.", second, StringComparison.Ordinal);
        Assert.DoesNotContain("Conforms at first.", second, StringComparison.Ordinal);
        Assert.DoesNotContain("Nothing bears on security.", second, StringComparison.Ordinal);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_fix_after_both_reviewers_object_on_one_pass_carries_both_reviews_findings_from_that_pass()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["build"] = [Scripts.Answer("done", 1)],
            ["reviewer-adversarial"] =
            [
                Review("not-clean", "The adversarial finding.", 2),
                Review("clean", "Nothing left to break.", 5),
            ],
            ["reviewer-conformance"] =
            [
                Review("not-clean", "The conformance finding.", 3),
                Review("clean", "Conforms now.", 6),
            ],
            ["reviewer-security"] =
            [
                Review("clean", "Nothing bears on security.", 7),
                Review("clean", "Still nothing.", 8),
            ],
            ["fix"] = [Scripts.Answer("done", 4)],
        });
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        using var client = new DaemonClient(temp.Home);
        ParcelView parcel = await FlowRunDriver.TaskAtBuildAsync(client, Project, "Fix what both reviews found");

        FlowRunView flowRun = await FlowRunDriver.UntilAsync(client, Project, (await FlowRunDriver.BoundAsync(client, Project, parcel.Id)).Id, "ended");

        // the three reviewers ran on both passes, each recorded under its own step name inside the group's visit
        Assert.Equal(
            [
                "worktree", "build", "gates", "review-diff", "reviews", "adversarial-review", "conformance-review", "security-review", "fix",
                "gates", "review-diff", "reviews", "adversarial-review", "conformance-review", "security-review", "open-pr", "move-to-review",
            ],
            flowRun.Steps.Select(s => s.Step));
        // the reviews group's members spawn at the same time, so each pass's three may spawn in any order
        string[] agents = [.. executor.Spawns.Select(s => s.Agent)];
        Assert.Equal(8, agents.Length);
        Assert.Equal(
            ["build", "reviewer-adversarial", "reviewer-conformance", "reviewer-security", "fix", "reviewer-adversarial", "reviewer-conformance", "reviewer-security"],
            [agents[0], .. agents[1..4].Order(StringComparer.Ordinal), agents[4], .. agents[5..].Order(StringComparer.Ordinal)]);
        Assert.Equal("pr-opened", flowRun.Outcome);
        Assert.Equal("move-to-review", flowRun.Steps[^1].Step);
        Assert.Single(flowRun.Steps, s => s.Step == "fix");

        string[] fix = executor.Spawns.Single(s => s.Agent == "fix").Context.Split('\n');
        Assert.Equal(
            [SourceLine(flowRun, "gates", 1), SourceLine(flowRun, "adversarial-review", 1), SourceLine(flowRun, "conformance-review", 1), SourceLine(flowRun, "security-review", 1)],
            fix[^6..^2]);
        Assert.StartsWith("Source `adversarial-review`: visit 1,", fix[^5], StringComparison.Ordinal);
        Assert.EndsWith("""`{"verdict":"not-clean","findings":[{"title":"The adversarial finding."}]}`""", fix[^5], StringComparison.Ordinal);
        Assert.StartsWith("Source `conformance-review`: visit 1,", fix[^4], StringComparison.Ordinal);
        Assert.EndsWith("""`{"verdict":"not-clean","findings":[{"title":"The conformance finding."}]}`""", fix[^4], StringComparison.Ordinal);
        Assert.DoesNotContain("has not run", string.Join('\n', fix[^5..^2]), StringComparison.Ordinal);
        Assert.Equal(RecordOff, fix[^2..]);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_security_finding_alone_on_the_first_pass_reaches_the_one_fix_and_the_flow_run_opens_the_pull_request_once_all_three_are_clean()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["build"] = [Scripts.Answer("done", 1)],
            ["reviewer-adversarial"] =
            [
                Review("clean", "Nothing to break.", 2),
                Review("clean", "Still nothing to break.", 6),
            ],
            ["reviewer-conformance"] =
            [
                Review("clean", "Conforms.", 3),
                Review("clean", "Conforms still.", 7),
            ],
            ["reviewer-security"] =
            [
                Review("not-clean", "A path built from the request escapes the work path.", 4),
                Review("clean", "Nothing bears on security now.", 8),
            ],
            ["fix"] = [Scripts.Answer("done", 5)],
        });
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        using var client = new DaemonClient(temp.Home);
        ParcelView parcel = await FlowRunDriver.TaskAtBuildAsync(client, Project, "Fix what the security review found");

        FlowRunView flowRun = await FlowRunDriver.UntilAsync(client, Project, (await FlowRunDriver.BoundAsync(client, Project, parcel.Id)).Id, "ended");

        Assert.Equal(
            [
                "worktree", "build", "gates", "review-diff", "reviews", "adversarial-review", "conformance-review", "security-review", "fix",
                "gates", "review-diff", "reviews", "adversarial-review", "conformance-review", "security-review", "open-pr", "move-to-review",
            ],
            flowRun.Steps.Select(s => s.Step));
        Assert.Single(flowRun.Steps, s => s.Step == "fix");
        Assert.Equal("pr-opened", flowRun.Outcome);
        Assert.Equal("move-to-review", flowRun.Steps[^1].Step);
        Assert.Contains(flowRun.Steps, s => s.Step == "open-pr" && s.Result?.GetProperty("verdict").GetString() == "opened");

        string[] fix = executor.Spawns.Single(s => s.Agent == "fix").Context.Split('\n');
        Assert.Equal(SourceLine(flowRun, "security-review", 1), fix[^3]);
        Assert.StartsWith("Source `security-review`: visit 1,", fix[^3], StringComparison.Ordinal);
        Assert.EndsWith("""`{"verdict":"not-clean","findings":[{"title":"A path built from the request escapes the work path."}]}`""", fix[^3], StringComparison.Ordinal);
        Assert.Equal(RecordOff, fix[^2..]);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_fix_spawned_after_failing_gates_carries_the_failed_result_with_its_reason_and_no_review()
    {
        using var temp = new TemporaryHome();
        var runner = new ScriptedCommandRunner();
        int tests = 0;
        runner.On(
            c => c.IsShell(SoftwareSettings.DefaultTest),
            (_, _) => Task.FromResult(Interlocked.Increment(ref tests) == 1
                ? new CommandResult(1, "Failed ParserTests.ReadsEmpty\n", string.Empty, "Failed ParserTests.ReadsEmpty\n")
                : ScriptedCommandRunner.Ok()));
        Dictionary<string, IReadOnlyList<ScriptEntry>> script = Scripts.CleanBuild();
        script["fix"] = [Scripts.Answer("done", 4)];
        var executor = new ScriptedExecutor(script);
        await using RunningDaemon daemon = await Daemons.StartAsync(
            temp.Home, new DaemonOptions { Executor = executor, CommandRunner = runner }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        using var client = new DaemonClient(temp.Home);
        ParcelView parcel = await FlowRunDriver.TaskAtBuildAsync(client, Project, "Fix what the tests found");

        FlowRunView flowRun = await FlowRunDriver.UntilAsync(client, Project, (await FlowRunDriver.BoundAsync(client, Project, parcel.Id)).Id, "ended");

        Assert.Equal(["worktree", "build", "gates", "fix", "gates"], flowRun.Steps.Select(s => s.Step).Take(5));
        string[] fix = executor.Spawns.Single(s => s.Agent == "fix").Context.Split('\n');
        Assert.Equal(
            [
                SourceLine(flowRun, "gates", 1),
                "Source `adversarial-review`: has not run on this flow run yet",
                "Source `conformance-review`: has not run on this flow run yet",
                "Source `security-review`: has not run on this flow run yet",
            ],
            fix[^6..^2]);
        Assert.Contains("\"verdict\":\"failed\"", fix[^6], StringComparison.Ordinal);
        Assert.Equal(RecordOff, fix[^2..]);
        Assert.Contains("\"reason\":\"The test command 'dotnet test' exited with code 1. The last 1 lines of its output:\\nFailed ParserTests.ReadsEmpty\"", fix[^6], StringComparison.Ordinal);

        await daemon.StopAsync(None);
    }
}
