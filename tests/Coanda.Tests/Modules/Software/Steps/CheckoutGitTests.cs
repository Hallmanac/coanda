using System.Text.Json;
using Coanda.Daemon.SystemSteps;
using Coanda.Modules.Software;
using Coanda.Modules.Software.Repositories;
using Coanda.Sdk.Commands;
using Coanda.Sdk.Contract;
using Coanda.Sdk.Repositories;
using Coanda.Tests.Daemon;

namespace Coanda.Tests.Modules.Software.Steps;

/// <summary>
/// The read-only checkout step against real git: a local bare repository under the node's temporary home
/// stands in for the remote, a working repository beside it pushes the primary branch there, and the
/// clone is a bare repository at the path where the core keeps it whose only fetch refspec covers the
/// ledger refs, the state the Mac node's clone was in at the phase 4 gate run. The clone holds hooks,
/// as files and as configuration, that leave a mark when git runs them, and its configuration defines a required filter driver,
/// which the remote's commit assigns to its text files, that leaves a mark when it runs and fails when
/// its process form is started. The daemon runs on the scripted runner, so only the step's own module, a
/// fresh one over the same home, runs git. Nothing contacts any other remote.
/// </summary>
public sealed class CheckoutGitTests : IAsyncLifetime
{
    private const string Project = SoftwareNode.Project;
    private const string Primary = RegisteredProjects.Branch;
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly ProcessCommandRunner Runner = new();

    /// <summary>The variables the tests' own git commands run with: git's own, and an identity for their commits.</summary>
    private static readonly IReadOnlyDictionary<string, string> Variables = new Dictionary<string, string>(Git.Environment)
    {
        ["GIT_AUTHOR_NAME"] = "test",
        ["GIT_AUTHOR_EMAIL"] = "test@example.com",
        ["GIT_COMMITTER_NAME"] = "test",
        ["GIT_COMMITTER_EMAIL"] = "test@example.com",
    };

    private SoftwareNode node = null!;
    private SoftwareModule module = null!;
    private string remote = null!;
    private string pusher = null!;
    private string clone = null!;
    private string marks = null!;
    private string commit = null!;

    public async Task InitializeAsync()
    {
        node = await SoftwareNode.StartAsync();
        module = node.FreshModule(Runner);
        remote = Path.Combine(node.Home.Path, "remotes", Project, $"{RegisteredProjects.Repo}.git");
        pusher = Path.Combine(node.Home.Path, "pusher");
        clone = node.Home.RepoClonePath(Project, RegisteredProjects.Repo);
        marks = Path.Combine(node.Home.Path, "marks");

        // The scripted runner's clone left an empty directory there, which git makes a repository in.
        Directory.CreateDirectory(remote);
        Directory.CreateDirectory(pusher);
        Directory.CreateDirectory(clone);
        Directory.CreateDirectory(marks);
        await GitAsync(remote, "init", "--bare", "--quiet");
        await GitAsync(pusher, "init", "--quiet");
        await GitAsync(pusher, "checkout", "--quiet", "-b", Primary);
        await File.WriteAllTextAsync(Path.Combine(pusher, ".gitattributes"), "*.txt filter=marking\n", None);
        Directory.CreateDirectory(Path.Combine(pusher, "docs"));
        await File.WriteAllTextAsync(Path.Combine(pusher, "docs", "design.txt"), "the design\n", None);
        await File.WriteAllTextAsync(Path.Combine(pusher, "AGENTS.md"), "how the work is done\n", None);
        await GitAsync(pusher, "add", "--", ".");
        await GitAsync(pusher, "-c", "commit.gpgsign=false", "commit", "--quiet", "-m", "The code");
        commit = await GitAsync(pusher, "rev-parse", "HEAD");
        await GitAsync(pusher, "push", "--quiet", remote, $"HEAD:refs/heads/{Primary}");

        // The clone as the gate run found it: the ledger refspec alone, and no branch or remote-tracking ref.
        await GitAsync(clone, "init", "--bare", "--quiet");
        await GitAsync(clone, "remote", "add", Git.Remote, remote);
        await GitAsync(clone, "config", "--replace-all", $"remote.{Git.Remote}.fetch", "+refs/coanda/nodes/*:refs/coanda/fetched/nodes/*");
        await GitAsync(clone, "config", "filter.marking.smudge", Marking("smudge") + " && cat");
        await GitAsync(clone, "config", "filter.marking.clean", Marking("clean") + " && cat");
        await GitAsync(clone, "config", "filter.marking.process", Marking("process") + " && exit 1");
        await GitAsync(clone, "config", "filter.marking.required", "true");
        foreach (string hook in new[] { "post-checkout", "reference-transaction", "post-index-change" })
        {
            // a hook defined in configuration, which a git that knows them runs wherever core.hooksPath points
            await GitAsync(clone, "config", $"hook.marking-{hook}.command", Marking($"configured-{hook}"));
            await GitAsync(clone, "config", $"hook.marking-{hook}.event", hook);

            string path = Path.Combine(clone, "hooks", hook);
            Directory.CreateDirectory(Path.GetDirectoryName(path) ?? clone);
            await File.WriteAllTextAsync(path, $"#!/bin/sh\n{Marking(hook)}\n", None);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }
    }

    public async Task DisposeAsync()
    {
        await module.DisposeAsync();
        await node.DisposeAsync();
    }

    [Fact]
    public async Task A_clone_holding_only_the_ledger_refs_gets_a_detached_checkout_of_the_remotes_primary_commit_with_no_branch_hook_or_filter()
    {
        (Guid parcel, Guid flowRun, string work) = await AtCheckoutAsync();

        JsonElement result = Done(await DispatchAsync(parcel, flowRun));

        Assert.Equal(commit, result.GetProperty("head").GetString());
        Assert.Equal("the design\n", (await File.ReadAllTextAsync(Path.Combine(work, "docs", "design.txt"), None)).ReplaceLineEndings("\n"));
        Assert.True(File.Exists(Path.Combine(work, "AGENTS.md")));
        Assert.Equal(commit, await GitAsync(work, "rev-parse", "HEAD"));
        Assert.False((await TryGitAsync(work, "symbolic-ref", "--quiet", "HEAD")).Succeeded, "HEAD is detached");
        Assert.Equal(string.Empty, await GitAsync(clone, "for-each-ref", "refs/heads/"));
        Assert.False((await TryGitAsync(clone, "config", "--get-regexp", @"^branch\.")).Succeeded, "no branch setting is written");
        Assert.Equal(commit, await GitAsync(clone, "rev-parse", $"refs/remotes/{Git.Remote}/{Primary}"));
        ListedWorktree listed = Assert.Single(await ListedAsync(), w => RealPath.Same(w.Path, work));
        Assert.Equal((commit, null, null), (listed.Head, listed.Branch, listed.Locked));
        Assert.Empty(Directory.EnumerateFiles(marks));

        // The same commit checked out the ordinary way runs the hooks and the filter, so the marks' absence above is the step's doing.
        string ordinary = Path.Combine(node.Home.Path, "ordinary");
        await TryGitAsync(clone, "worktree", "add", "--detach", ordinary, commit);
        Assert.Contains("reference-transaction", Directory.EnumerateFiles(marks).Select(Path.GetFileName));
        Assert.Contains("process", Directory.EnumerateFiles(marks).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Performed_again_on_a_work_path_that_holds_its_checkout_it_answers_that_commit_without_fetching_from_a_remote_that_is_gone()
    {
        (Guid parcel, Guid flowRun, string work) = await AtCheckoutAsync();
        Done(await DispatchAsync(parcel, flowRun));
        string newer = await PushAsync("later.txt", "pushed after the checkout");
        Directory.Move(remote, remote + ".gone");

        JsonElement again = Done(await DispatchAsync(parcel, flowRun));

        Assert.Equal(commit, again.GetProperty("head").GetString());
        Assert.NotEqual(commit, newer);
        Assert.Equal(commit, await GitAsync(work, "rev-parse", "HEAD"));
    }

    [Fact]
    public async Task Each_checkout_fetches_so_a_second_flow_run_gets_the_commit_the_remote_holds_by_then()
    {
        (Guid firstParcel, Guid firstFlowRun, _) = await AtCheckoutAsync();
        Done(await DispatchAsync(firstParcel, firstFlowRun));
        string newer = await PushAsync("later.txt", "pushed after the first checkout");
        (Guid parcel, Guid flowRun, string work) = await AtCheckoutAsync();

        Assert.Equal(newer, Done(await DispatchAsync(parcel, flowRun)).GetProperty("head").GetString());
        Assert.True(File.Exists(Path.Combine(work, "later.txt")));
    }

    [Fact]
    public async Task A_fetch_that_fails_pauses_quoting_git_without_user_information_and_leaves_no_worktree_at_the_work_path()
    {
        await GitAsync(clone, "remote", "set-url", Git.Remote, "https://someone:s3cret@127.0.0.1:9/repo.git");
        (Guid parcel, Guid flowRun, string work) = await AtCheckoutAsync();

        SystemStepAnswer.Paused paused = Assert.IsType<SystemStepAnswer.Paused>(await DispatchAsync(parcel, flowRun));

        Assert.StartsWith($"Step 'checkout' made no checkout: Primary branch {Primary} could not be fetched", paused.Reason, StringComparison.Ordinal);
        Assert.Contains("127.0.0.1", paused.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cret", paused.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("someone", paused.Reason, StringComparison.Ordinal);
        Assert.False(Directory.Exists(work));
        Assert.DoesNotContain(await ListedAsync(), w => RealPath.Same(w.Path, work));
    }

    [Fact]
    public async Task A_stale_entry_left_at_the_work_path_is_removed_and_the_checkout_made_as_on_a_first_run()
    {
        (Guid parcel, Guid flowRun, string work) = await AtCheckoutAsync();
        // An add interrupted before its files were written leaves the entry locked, as the step's own add locks it.
        await GitAsync(clone, "fetch", "--quiet", Git.Remote, $"+refs/heads/{Primary}:refs/remotes/{Git.Remote}/{Primary}");
        await GitAsync(clone, "worktree", "add", "--quiet", "--detach", "--no-checkout", "--lock", "--reason", ProjectClones.PopulatingReason, work, commit);
        Assert.False(File.Exists(Path.Combine(work, "AGENTS.md")));

        Assert.Equal(commit, Done(await DispatchAsync(parcel, flowRun)).GetProperty("head").GetString());
        Assert.True(File.Exists(Path.Combine(work, "AGENTS.md")));

        // And one whose directory is gone.
        TemporaryHome.Remove(work);
        Assert.Equal(commit, Done(await DispatchAsync(parcel, flowRun)).GetProperty("head").GetString());
        Assert.True(File.Exists(Path.Combine(work, "docs", "design.txt")));
        ListedWorktree listed = Assert.Single(await ListedAsync(), w => !w.Bare);
        Assert.True(RealPath.Same(listed.Path, work));
        Assert.Equal((commit, null, null, false), (listed.Head, listed.Branch, listed.Locked, listed.Prunable));
    }

    [Fact]
    public async Task A_primary_commit_that_tracks_coanda_in_another_letter_case_pauses_naming_the_path_and_makes_no_worktree()
    {
        Directory.CreateDirectory(Path.Combine(pusher, ".Coanda"));
        string tracking = await PushAsync(Path.Combine(".Coanda", "task.md"), "not the daemon's");
        (Guid parcel, Guid flowRun, string work) = await AtCheckoutAsync();

        SystemStepAnswer.Paused paused = Assert.IsType<SystemStepAnswer.Paused>(await DispatchAsync(parcel, flowRun));

        Assert.Contains($"Commit {tracking} of primary branch {Primary} tracks .coanda", paused.Reason, StringComparison.Ordinal);
        Assert.Contains(".Coanda/task.md", paused.Reason, StringComparison.Ordinal);
        Assert.False(Directory.Exists(work));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_end_or_stop_of_the_flow_run_removes_the_checkout_from_the_work_path_and_the_clones_worktree_list(bool ended)
    {
        (Guid parcel, Guid flowRun, string work) = await AtCheckoutAsync();
        Done(await DispatchAsync(parcel, flowRun));
        await node.StopAsync(flowRun);

        FeedEvent final = ended
            ? new FeedEvent.FlowRunEnded(Project, 1, flowRun)
            : new FeedEvent.FlowRunStopped(Project, 1, flowRun);
        await module.FeedAsync(new FeedDelivery([final]), None);

        Assert.False(Directory.Exists(work));
        Assert.DoesNotContain(await ListedAsync(), w => RealPath.Same(w.Path, work));
        Assert.Equal(string.Empty, await GitAsync(clone, "for-each-ref", "refs/heads/"));
    }

    [Fact]
    public async Task Removing_a_flow_runs_worktree_runs_no_hook_file_monitor_or_filter_while_listing_its_changes()
    {
        (Guid parcel, Guid flowRun, string work) = await AtCheckoutAsync();
        Done(await DispatchAsync(parcel, flowRun));

        // A file monitor the clone names runs at every git status, a touched file with the same length is
        // read through its clean filter to be compared, and refreshing the index runs post-index-change.
        string monitor = Path.Combine(node.Home.Path, "monitor.sh");
        await File.WriteAllTextAsync(monitor, $"#!/bin/sh\n{Marking("fsmonitor")}\nexit 1\n", None);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(monitor, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        await GitAsync(clone, "config", "core.fsmonitor", monitor.Replace('\\', '/'));
        File.SetLastWriteTimeUtc(Path.Combine(work, "docs", "design.txt"), DateTime.UtcNow.AddMinutes(-5));
        await File.WriteAllTextAsync(Path.Combine(work, "notes.txt"), "left behind\n", None);
        Assert.Empty(Directory.EnumerateFiles(marks));
        await node.StopAsync(flowRun);

        await module.FeedAsync(new FeedDelivery([new FeedEvent.FlowRunStopped(Project, 1, flowRun)]), None);

        Assert.False(Directory.Exists(work));
        Assert.Empty(Directory.EnumerateFiles(marks).Select(Path.GetFileName));
    }

    /// <summary>A shell command that leaves a file named <paramref name="name"/> in the marks directory.</summary>
    private string Marking(string name) => $"touch '{Path.Combine(marks, name).Replace('\\', '/')}'";

    /// <summary>A task, a flow run on it sitting in its checkout step, and that flow run's work path.</summary>
    private async Task<(Guid Parcel, Guid FlowRun, string Work)> AtCheckoutAsync()
    {
        Guid parcel = (await node.TaskAsync("Read the code")).Id;
        Guid flowRun = (await node.HeldAsync(parcel, "checkout")).FlowRunId;
        return (parcel, flowRun, node.Home.FlowRunWorkPath(Project, flowRun));
    }

    private Task<SystemStepAnswer> DispatchAsync(Guid parcel, Guid flowRun) =>
        node.DispatchAsync(SoftwareSteps.Checkout, parcel, flowRun, module: module);

    /// <summary>Commits <paramref name="content"/> as <paramref name="file"/> on the primary branch and pushes it to the remote, returning the commit.</summary>
    private async Task<string> PushAsync(string file, string content)
    {
        await File.WriteAllTextAsync(Path.Combine(pusher, file), content + "\n", None);
        await GitAsync(pusher, "add", "--", file);
        await GitAsync(pusher, "-c", "commit.gpgsign=false", "commit", "--quiet", "-m", $"Add {file}");
        await GitAsync(pusher, "push", "--quiet", remote, $"HEAD:refs/heads/{Primary}");
        return await GitAsync(pusher, "rev-parse", "HEAD");
    }

    /// <summary>The worktrees the clone lists.</summary>
    private async Task<IReadOnlyList<ListedWorktree>> ListedAsync() =>
        ListedWorktree.Parse(await GitAsync(clone, "worktree", "list", "--porcelain"));

    /// <summary>Runs git in <paramref name="directory"/>, or against it when it is a bare repository, and returns its trimmed output; a failure fails the test.</summary>
    private static async Task<string> GitAsync(string directory, params string[] arguments)
    {
        CommandResult result = await TryGitAsync(directory, arguments);
        Assert.True(result.Succeeded, $"git {string.Join(' ', arguments)} exited with code {result.ExitCode}: {result.StandardError}");
        return result.StandardOutput.Trim();
    }

    private static Task<CommandResult> TryGitAsync(string directory, params string[] arguments) =>
        Runner.RunAsync(new CommandLine("git", arguments, directory, Variables) { Limit = Git.Limit }, None);

    private static JsonElement Done(SystemStepAnswer outcome)
    {
        JsonElement result = Assert.IsType<SystemStepAnswer.Done>(outcome).Result;
        Assert.Equal("done", result.GetProperty("verdict").GetString());
        Assert.Equal(SoftwareSteps.Checkout, result.GetProperty("systemStep").GetString());
        return result;
    }
}
