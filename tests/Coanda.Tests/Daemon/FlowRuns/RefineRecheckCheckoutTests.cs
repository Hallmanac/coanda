using Coanda.Cli;
using Coanda.Core.Parcels;
using Coanda.Core.Registry;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Executors;
using Coanda.Daemon.Projects;
using Coanda.Modules.Software;
using Coanda.Modules.Software.Repositories;
using Coanda.Sdk.Commands;
using Coanda.Sdk.Repositories;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Daemon.FlowRuns;

/// <summary>
/// The shipped refine flow's recheck with real git, against local bare repositories standing in for the
/// project's remotes and the clones the daemon made at registration: the recheck goes through the checkout
/// step again, whose later visit checks the primary branch out as it stands when the recheck runs, so the
/// refine step's second spawn reads the code a person waited for rather than the commit the run started on.
/// </summary>
public sealed class RefineRecheckCheckoutTests
{
    private const string Project = "alpha";
    private const string Branch = RegisteredProjects.Branch;
    private static readonly CancellationToken None = CancellationToken.None;

    private const string Ready = """{"verdict":"ready","summary":"Every file the task cites exists."}""";
    private const string NotReady = """{"verdict":"not-ready","summary":"The task cites a file the code does not hold yet."}""";
    private const string Clean = """{"verdict":"clean","summary":"No recorded decision conflicts with the task."}""";

    /// <summary>
    /// An executor whose refine agent answers not-ready and then ready, and whose challenger answers clean, and
    /// whose first collect passes at once, so the first pass reaches the person's step and the recheck's refine
    /// spawn is held until the test opens the gate.
    /// </summary>
    private static GatedExecutor Rechecking() => new(new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
    {
        ["refine"] =
        [
            new ScriptEntry(NotReady, "/transcripts/1.jsonl", Scripts.Usage(1)),
            new ScriptEntry(Ready, "/transcripts/2.jsonl", Scripts.Usage(1)),
        ],
        ["challenger"] = [new ScriptEntry(Clean, "/transcripts/3.jsonl", Scripts.Usage(1))],
    }))
    {
        FreeCollects = 1,
    };

    [Fact]
    public async Task A_recheck_after_a_commit_lands_on_the_primary_branch_checks_that_commit_out_for_the_second_refine_spawn()
    {
        using var temp = new TemporaryHome();
        string remote = await RemoteAsync(temp, RegisteredProjects.Repo, ("AGENTS.md", "how the work is done\n"), ("docs/old.md", "the old design\n"));
        string pusher = PusherOf(temp, RegisteredProjects.Repo);
        string first = await GitAsync(pusher, "rev-parse", "HEAD");

        GatedExecutor executor = Rechecking();
        await using RunningDaemon daemon = await Daemons.StartAsync(
            temp.Home, new DaemonOptions { Executor = executor, CommandRunner = new ProcessCommandRunner() }, None);
        await daemon.Services.GetRequiredService<ProjectService>().AddAsync(Principal.LocalOwner, Project, [remote], RegisteredProjects.Settings, None);
        using var client = new DaemonClient(temp.Home);
        ParcelView task = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "task", "Read the new design", null), None);

        FlowRunView paused = await DecidingAsync(client, task.Id);
        string workPath = temp.Home.FlowRunWorkPath(Project, paused.Id);
        Assert.Equal(first, paused.Steps[0].Result.GetValueOrDefault().GetProperty("head").GetString());
        Assert.True(File.Exists(Path.Combine(workPath, "docs", "old.md")));

        // a fix lands on the primary branch while the person waits at the pause: it adds a file and deletes one
        await File.WriteAllTextAsync(Path.Combine(pusher, "docs", "new.md"), "the new design\n", None);
        await GitAsync(pusher, "rm", "--quiet", "--", "docs/old.md");
        await GitAsync(pusher, "add", "--", ".");
        await GitAsync(pusher, "-c", "commit.gpgsign=false", "commit", "--quiet", "-m", "The fix");
        string second = await GitAsync(pusher, "rev-parse", "HEAD");
        await GitAsync(pusher, "push", "--quiet", remote, $"HEAD:refs/heads/{Branch}");
        Assert.NotEqual(first, second);

        await FlowRunDriver.ResumeAsync(client, Project, paused.Id, null, "recheck");
        await executor.Holding.WaitAsync(TestPatience.Bound);

        // while the second refine spawn runs, its work path holds the new commit's files on a detached head
        FlowRunView working = await FlowRunDriver.ShowAsync(client, Project, paused.Id);
        Assert.Equal("refine", working.CurrentStep);
        Assert.Equal(["checkout", "refine", "decide", "checkout"], working.Steps.Select(s => s.Step).Take(4));
        Assert.Equal(
            [first, second],
            working.Steps.Where(s => s.Step == "checkout").Select(s => s.Result.GetValueOrDefault().GetProperty("head").GetString()));
        Assert.Equal(second, await GitAsync(workPath, "rev-parse", "HEAD"));
        Assert.False((await TryGitAsync(workPath, "symbolic-ref", "--quiet", "HEAD")).Succeeded, "HEAD is detached");
        Assert.Equal("the new design\n", (await File.ReadAllTextAsync(Path.Combine(workPath, "docs", "new.md"), None)).ReplaceLineEndings("\n"));
        Assert.False(File.Exists(Path.Combine(workPath, "docs", "old.md")), "the deleted file is gone");
        Assert.True(File.Exists(Path.Combine(workPath, "AGENTS.md")));
        Assert.Equal(string.Empty, await GitAsync(workPath, "status", "--porcelain", "--untracked-files=all"));
        Assert.Equal(string.Empty, await GitAsync(temp.Home.ProjectClonePath(Project), "for-each-ref", "refs/heads/"));

        await FinishAsync(client, executor, paused.Id);
        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_recheck_after_a_person_names_another_repo_checks_that_repo_out_and_removes_the_earlier_repos_worktree()
    {
        const string api = "api";
        const string web = "web";
        using var temp = new TemporaryHome();
        string apiRemote = await RemoteAsync(temp, api, ("API.md", "the api\n"));
        string webRemote = await RemoteAsync(temp, web, ("WEB.md", "the web\n"));
        string apiCommit = await GitAsync(PusherOf(temp, api), "rev-parse", "HEAD");
        string webCommit = await GitAsync(PusherOf(temp, web), "rev-parse", "HEAD");

        GatedExecutor executor = Rechecking();
        await using RunningDaemon daemon = await Daemons.StartAsync(
            temp.Home, new DaemonOptions { Executor = executor, CommandRunner = new ProcessCommandRunner() }, None);
        await daemon.Services.GetRequiredService<ProjectService>().AddAsync(
            Principal.LocalOwner,
            Project,
            [apiRemote, webRemote],
            [RegisteredProjects.Setting(SoftwareSettings.PrimaryBranch, new Dictionary<string, string> { [api] = Branch, [web] = Branch })],
            None);
        string apiClone = temp.Home.ProjectClonePath(Project, api);
        string webClone = temp.Home.ProjectClonePath(Project, web);
        using var client = new DaemonClient(temp.Home);
        ParcelView task = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "task", "Read one repo, then the other", null), None);
        await SetReposAsync(client, task.Id, web);

        FlowRunView paused = await DecidingAsync(client, task.Id);
        string workPath = temp.Home.FlowRunWorkPath(Project, paused.Id);
        Assert.Equal(webCommit, await GitAsync(workPath, "rev-parse", "HEAD"));
        Assert.True(await ListsAsync(webClone, workPath));

        // the person names the other repo during the pause, and asks for the check again
        await SetReposAsync(client, task.Id, api);
        await FlowRunDriver.ResumeAsync(client, Project, paused.Id, null, "recheck");
        await executor.Holding.WaitAsync(TestPatience.Bound);

        FlowRunView working = await FlowRunDriver.ShowAsync(client, Project, paused.Id);
        Assert.Equal("refine", working.CurrentStep);
        Assert.Equal(apiCommit, working.Steps.Last(s => s.Step == "checkout").Result.GetValueOrDefault().GetProperty("head").GetString());
        Assert.Equal(apiCommit, await GitAsync(workPath, "rev-parse", "HEAD"));
        Assert.False((await TryGitAsync(workPath, "symbolic-ref", "--quiet", "HEAD")).Succeeded, "HEAD is detached");
        Assert.True(File.Exists(Path.Combine(workPath, "API.md")));
        Assert.False(File.Exists(Path.Combine(workPath, "WEB.md")), "the earlier repo's files are gone");
        Assert.True(await ListsAsync(apiClone, workPath));
        Assert.False(await ListsAsync(webClone, workPath), "the earlier repo's clone no longer lists the work path");
        Assert.Equal(string.Empty, await GitAsync(workPath, "status", "--porcelain", "--untracked-files=all"));

        await FinishAsync(client, executor, paused.Id);
        await daemon.StopAsync(None);
    }

    /// <summary>Starts the refine flow on the task by hand and waits for it to pause at the person's step.</summary>
    private static async Task<FlowRunView> DecidingAsync(DaemonClient client, Guid taskId)
    {
        FlowRunView started = await FlowRunDriver.StartAsync(client, Project, taskId, "refine");
        FlowRunView paused = await FlowRunDriver.UntilAsync(client, Project, started.Id, "paused");
        Assert.Equal("decide", paused.CurrentStep);
        Assert.Equal(["checkout", "refine", "decide"], paused.Steps.Select(s => s.Step));
        return paused;
    }

    /// <summary>Lets the held refine spawn answer, waits for the pause the recheck ends at, and finishes the flow run.</summary>
    private static async Task FinishAsync(DaemonClient client, GatedExecutor executor, Guid flowRunId)
    {
        executor.Open();
        await FlowRunDriver.UntilAsync(
            async () => await FlowRunDriver.ShowAsync(client, Project, flowRunId) is { Status: "paused", CurrentStep: "decide", Steps.Count: 7 },
            "the recheck runs both agent steps and pauses at the person's step again");
        await FlowRunDriver.ResumeAsync(client, Project, flowRunId, null, "finish");
        Assert.Equal("refined", (await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended")).Outcome);
    }

    private static Task<ParcelView> SetReposAsync(DaemonClient client, Guid taskId, string repo) =>
        client.PostAsync<ParcelView>("/parcels/set-field", new ParcelSetFieldRequest(Project, taskId, SoftwareSettings.ReposField, FieldValue.OfItems(repo)), None);

    private static async Task<bool> ListsAsync(string clone, string workPath) =>
        ListedWorktree.Parse(await GitAsync(clone, "worktree", "list", "--porcelain")).Any(w => RealPath.Same(w.Path, workPath));

    private static string PusherOf(TemporaryHome temp, string repo) => Path.Combine(temp.Home.Path, "pushers", repo);

    /// <summary>
    /// Makes a bare repository standing in for the remote of <paramref name="repo"/>, and pushes to its primary
    /// branch one commit holding <paramref name="files"/> from a repository at <see cref="PusherOf"/>.
    /// </summary>
    private static async Task<string> RemoteAsync(TemporaryHome temp, string repo, params (string Path, string Text)[] files)
    {
        string remote = Path.Combine(temp.Home.Path, "remotes", Project, $"{repo}.git");
        string pusher = PusherOf(temp, repo);
        Directory.CreateDirectory(remote);
        Directory.CreateDirectory(pusher);
        await GitAsync(remote, "init", "--bare", "--quiet");
        await GitAsync(pusher, "init", "--quiet");
        await GitAsync(pusher, "checkout", "--quiet", "-b", Branch);
        foreach ((string path, string text) in files)
        {
            string full = Path.Combine(pusher, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full) ?? pusher);
            await File.WriteAllTextAsync(full, text, None);
        }

        await GitAsync(pusher, "add", "--", ".");
        await GitAsync(pusher, "-c", "commit.gpgsign=false", "commit", "--quiet", "-m", "The code");
        await GitAsync(pusher, "push", "--quiet", remote, $"HEAD:refs/heads/{Branch}");
        return remote;
    }

    /// <summary>The variables the test's own git commands run with: git's own, and an identity for its commits.</summary>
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
