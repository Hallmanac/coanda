using System.Text.Json;
using Coanda.Cli;
using Coanda.Core.Registry;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Executors;
using Coanda.Daemon.Projects;
using Coanda.Modules.Software.Repositories;
using Coanda.Sdk.Commands;
using Coanda.Sdk.Repositories;
using Coanda.Tests.Daemon.Commands;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Daemon.FlowRuns;

/// <summary>
/// The shipped discovery flow's checkout step through the daemon: its agent step works in a read-only
/// checkout of the primary branch, which the module removes when the flow run ends or a person stops it.
/// The first tests run on the scripted command runner; the last runs real git against a local bare
/// repository standing in for the project's remote and the clone the daemon made at registration.
/// </summary>
public sealed class CheckoutFlowRunTests
{
    private const string Project = "alpha";
    private static readonly CancellationToken None = CancellationToken.None;

    private const string CarryForward = """{"verdict":"carry-forward","summary":"Nothing to derive yet."}""";

    private const string TwoTasks =
        """
        {"verdict":"derive","summary":"Two tasks.","parcels":[
        {"type":"task","title":"One","fields":{"objective":{"text":"One is done."},"criteria":{"items":["One can be seen done."]},"non-goals":{"items":["Not two."]}}},
        {"type":"task","title":"Two","fields":{"objective":{"text":"Two is done."},"criteria":{"items":["Two can be seen done."]},"non-goals":{"items":["Not one."]}}}]}
        """;

    private static ScriptedExecutor Discovering(string answer) => new(new Dictionary<string, IReadOnlyList<ScriptEntry>>
    {
        ["discovery"] = [new ScriptEntry(answer, "/transcripts/1.jsonl", Scripts.Usage(1))],
    });

    /// <summary>Adds an idea to the project, moves it into discovery, and gives the discovery flow run it starts.</summary>
    private static async Task<FlowRunView> DiscoveringAsync(DaemonClient client)
    {
        ParcelView idea = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "idea", "Read the code first", null), None);
        await client.PostAsync<ParcelView>("/parcels/move", new ParcelMoveRequest(Project, idea.Id, "discovery"), None);
        return await FlowRunDriver.BoundAsync(client, Project, idea.Id);
    }

    [Fact]
    public async Task An_ended_discovery_flow_runs_checkout_is_removed_and_no_branch_was_ever_made()
    {
        using var temp = new TemporaryHome();
        var runner = new ScriptedCommandRunner();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = Discovering(CarryForward), CommandRunner = runner }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        using var client = new DaemonClient(temp.Home);

        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, (await DiscoveringAsync(client)).Id, "ended");
        string workPath = temp.Home.FlowRunWorkPath(Project, ended.Id);
        string clone = temp.Home.ProjectClonePath(Project);
        await FlowRunDriver.UntilAsync(() => runner.Worktrees(clone).Count == 0, "the ended flow run's checkout is removed");

        Assert.Equal(["checkout", "discover"], ended.Steps.Select(s => s.Step));
        Assert.Equal(ScriptedCommandRunner.PrimaryHead, ended.Steps[0].Result.GetValueOrDefault().GetProperty("head").GetString());
        Assert.Contains($"worktree add --quiet --detach --no-checkout --lock --reason {ProjectClones.PopulatingReason} {workPath} {ScriptedCommandRunner.PrimaryHead}", runner.GitCalls);
        Assert.Contains($"worktree remove --force --force {workPath}", runner.GitCalls);
        Assert.DoesNotContain(runner.GitCalls, c => c.StartsWith("branch", StringComparison.Ordinal) || c.StartsWith("config branch.", StringComparison.Ordinal));

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_discovery_flow_run_in_a_project_with_no_repos_skips_its_checkout_and_runs_its_agent()
    {
        using var temp = new TemporaryHome();
        var runner = new ScriptedCommandRunner();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = Discovering(CarryForward), CommandRunner = runner }, None);
        await daemon.Services.GetRequiredService<ProjectService>().AddAsync(Principal.LocalOwner, Project, null, [], None);
        using var client = new DaemonClient(temp.Home);

        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, (await DiscoveringAsync(client)).Id, "ended");

        Assert.Equal("carried-forward", ended.Outcome);
        Assert.Equal(["checkout", "discover"], ended.Steps.Select(s => s.Step));
        JsonElement skipped = ended.Steps[0].Result.GetValueOrDefault();
        Assert.Equal("done", skipped.GetProperty("verdict").GetString());
        Assert.Contains("has 0 repos", skipped.GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.False(skipped.TryGetProperty("head", out _));
        Assert.DoesNotContain(runner.GitCalls, c => c.StartsWith("worktree add", StringComparison.Ordinal) || c.StartsWith("fetch", StringComparison.Ordinal));

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_discovery_flow_run_waiting_at_its_gate_keeps_its_checkout_and_a_stop_removes_it()
    {
        using var temp = new TemporaryHome();
        var runner = new ScriptedCommandRunner();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = Discovering(TwoTasks), CommandRunner = runner }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        using var client = new DaemonClient(temp.Home);
        FlowRunView paused = await FlowRunDriver.UntilAsync(client, Project, (await DiscoveringAsync(client)).Id, "paused");
        string workPath = temp.Home.FlowRunWorkPath(Project, paused.Id);
        string clone = temp.Home.ProjectClonePath(Project);

        Assert.Equal("gate", paused.CurrentStep);
        await Task.Delay(TimeSpan.FromMilliseconds(200), None);
        // a flow run waiting for a person keeps its checkout
        Assert.Equal([workPath], runner.Worktrees(clone));

        await FlowRunDriver.StopAsync(client, Project, paused.Id, "Not worth pursuing.");
        await FlowRunDriver.UntilAsync(() => runner.Worktrees(clone).Count == 0, "the stopped flow run's checkout is removed");

        Assert.Contains($"worktree remove --force --force {workPath}", runner.GitCalls);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task With_real_git_the_discover_step_works_in_a_detached_checkout_of_the_remotes_primary_commit_and_the_clone_gains_no_branch()
    {
        using var temp = new TemporaryHome();
        string remote = Path.Combine(temp.Home.Path, "remotes", Project, $"{RegisteredProjects.Repo}.git");
        string pusher = Path.Combine(temp.Home.Path, "pusher");
        Directory.CreateDirectory(remote);
        Directory.CreateDirectory(Path.Combine(pusher, "docs"));
        await GitAsync(remote, "init", "--bare", "--quiet");
        await GitAsync(pusher, "init", "--quiet");
        await GitAsync(pusher, "checkout", "--quiet", "-b", RegisteredProjects.Branch);
        await File.WriteAllTextAsync(Path.Combine(pusher, "AGENTS.md"), "how the work is done\n", None);
        await File.WriteAllTextAsync(Path.Combine(pusher, "docs", "design.md"), "the design\n", None);
        await GitAsync(pusher, "add", "--", ".");
        await GitAsync(pusher, "-c", "commit.gpgsign=false", "commit", "--quiet", "-m", "The code");
        string commit = await GitAsync(pusher, "rev-parse", "HEAD");
        await GitAsync(pusher, "push", "--quiet", remote, $"HEAD:refs/heads/{RegisteredProjects.Branch}");

        var executor = new GatedExecutor(Discovering(CarryForward));
        await using RunningDaemon daemon = await Daemons.StartAsync(
            temp.Home, new DaemonOptions { Executor = executor, CommandRunner = new ProcessCommandRunner() }, None);
        await daemon.Services.GetRequiredService<ProjectService>().AddAsync(Principal.LocalOwner, Project, [remote], RegisteredProjects.Settings, None);
        string clone = temp.Home.ProjectClonePath(Project);
        Assert.Equal(string.Empty, await GitAsync(clone, "for-each-ref", "refs/heads/"));
        using var client = new DaemonClient(temp.Home);

        FlowRunView started = await DiscoveringAsync(client);
        await executor.Holding.WaitAsync(TestPatience.Bound);
        string workPath = temp.Home.FlowRunWorkPath(Project, started.Id);

        // while the discover step's session runs, its work path holds the commit's files on a detached head
        Assert.Equal("how the work is done\n", (await File.ReadAllTextAsync(Path.Combine(workPath, "AGENTS.md"), None)).ReplaceLineEndings("\n"));
        Assert.Equal("the design\n", (await File.ReadAllTextAsync(Path.Combine(workPath, "docs", "design.md"), None)).ReplaceLineEndings("\n"));
        Assert.Equal(commit, await GitAsync(workPath, "rev-parse", "HEAD"));
        Assert.False((await TryGitAsync(workPath, "symbolic-ref", "--quiet", "HEAD")).Succeeded, "HEAD is detached");
        Assert.Equal(string.Empty, await GitAsync(clone, "for-each-ref", "refs/heads/"));
        Assert.Equal(string.Empty, await GitAsync(workPath, "status", "--porcelain"));
        FlowRunView working = await FlowRunDriver.ShowAsync(client, Project, started.Id);
        Assert.Equal("discover", working.CurrentStep);
        Assert.Equal(commit, working.Steps[0].Result.GetValueOrDefault().GetProperty("head").GetString());

        executor.Open();
        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, started.Id, "ended");
        Assert.Equal("carried-forward", ended.Outcome);
        // git deletes the work path before the clone's entry for it, so wait for both to be gone
        await FlowRunDriver.UntilAsync(
            async () => !Directory.Exists(workPath)
                && !ListedWorktree.Parse(await GitAsync(clone, "worktree", "list", "--porcelain")).Any(w => RealPath.Same(w.Path, workPath)),
            "the ended flow run's checkout and the clone's entry for it are removed");

        Assert.Equal(string.Empty, await GitAsync(clone, "for-each-ref", "refs/heads/"));
        Assert.False((await TryGitAsync(clone, "config", "--get-regexp", @"^branch\.")).Succeeded, "no branch setting was written");

        await daemon.StopAsync(None);
    }

    /// <summary>The variables the test's own git commands run with: git's own, and an identity for its commit.</summary>
    private static readonly IReadOnlyDictionary<string, string> Variables = new Dictionary<string, string>(Git.Environment)
    {
        ["GIT_AUTHOR_NAME"] = "test",
        ["GIT_AUTHOR_EMAIL"] = "test@example.com",
        ["GIT_COMMITTER_NAME"] = "test",
        ["GIT_COMMITTER_EMAIL"] = "test@example.com",
    };

    private static async Task<string> GitAsync(string directory, params string[] arguments)
    {
        CommandResult result = await TryGitAsync(directory, arguments);
        Assert.True(result.Succeeded, $"git {string.Join(' ', arguments)} exited with code {result.ExitCode}: {result.StandardError}");
        return result.StandardOutput.Trim();
    }

    private static Task<CommandResult> TryGitAsync(string directory, params string[] arguments) =>
        new ProcessCommandRunner().RunAsync(new CommandLine("git", arguments, directory, Variables) { Limit = Git.Limit }, None);
}
