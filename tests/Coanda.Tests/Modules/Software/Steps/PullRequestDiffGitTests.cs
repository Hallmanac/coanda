using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Coanda.Core.Parcels;
using Coanda.Core.Registry;
using Coanda.Daemon.FlowRuns;
using Coanda.Daemon.Modules;
using Coanda.Daemon.SystemSteps;
using Coanda.Modules.Software;
using Coanda.Modules.Software.Repositories;
using Coanda.Modules.Software.Steps;
using Coanda.Sdk.Commands;
using Coanda.Sdk.Contract;
using Coanda.Sdk.Repositories;
using Coanda.Tests.Daemon;
using Coanda.Tests.Daemon.Commands;
using Coanda.Tests.Daemon.FlowRuns;
using Coanda.Tests.Modules.Software.GitHub;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Modules.Software.Steps;

/// <summary>
/// The pull request diff step against real git and the fake GitHub. A local bare repository under the
/// node's temporary home stands in for the remote: a working repository beside it pushes the primary
/// branch there, and the pull request's head to <c>refs/pull/17/head</c>, as GitHub keeps it, so no test
/// creates a branch on any remote but that local one. The pull request's history is a commit, a side commit,
/// and a merge of the side, forked from the primary branch's first commit, which has moved on since. The
/// clone is a bare repository at the path where the core keeps it, whose fetch refspec maps every branch
/// to a remote-tracking ref, and whose configuration holds hooks and a required filter driver that leave a
/// mark when git runs them, and every diff and log setting the step must not be steered by. The daemon
/// runs on the scripted runner; the step runs in a fresh module whose git is real and whose <c>gh</c>
/// prints a token without running.
/// </summary>
public sealed class PullRequestDiffGitTests : IAsyncLifetime
{
    private const string Project = SoftwareNode.Project;
    private const string Primary = RegisteredProjects.Branch;
    private const string Step = "pull-request-diff";
    private const int Number = 17;
    private const string Elsewhere = "aaaabbbbccccddddeeeeffff0000111122223333";
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly ProcessCommandRunner Runner = new();

    /// <summary>The variables the tests' own git commands run with: git's own, and an identity for their commits.</summary>
    private static readonly IReadOnlyDictionary<string, string> Variables = new Dictionary<string, string>(Git.Environment)
    {
        ["GIT_AUTHOR_NAME"] = "Ada Lovelace",
        ["GIT_AUTHOR_EMAIL"] = "ada@example.com",
        ["GIT_COMMITTER_NAME"] = "Ada Lovelace",
        ["GIT_COMMITTER_EMAIL"] = "ada@example.com",
    };

    private readonly FakeGitHub github = new();
    private readonly Recorder recorder = new();
    private SoftwareNode node = null!;
    private SoftwareModule module = null!;
    private string remote = null!;
    private string pusher = null!;
    private string clone = null!;
    private string marks = null!;
    private string first = null!;
    private string feature = null!;
    private string side = null!;
    private string merge = null!;
    private int minutes;

    /// <summary>What GitHub reports of the pull request: its state, base branch, head commit, and head repository.</summary>
    private (string State, string Base, string Head, string? Repository) reported;

    public async Task InitializeAsync()
    {
        node = await SoftwareNode.StartAsync(github: github);
        module = node.FreshModule(recorder);
        remote = Path.Combine(node.Home.Path, "remotes", Project, $"{RegisteredProjects.Repo}.git");
        pusher = Path.Combine(node.Home.Path, "pusher");
        clone = node.Home.RepoClonePath(Project, RegisteredProjects.Repo);
        marks = Path.Combine(node.Home.Path, "marks");

        Directory.CreateDirectory(remote);
        Directory.CreateDirectory(pusher);
        Directory.CreateDirectory(clone);
        Directory.CreateDirectory(marks);
        await GitAsync(remote, "init", "--bare", "--quiet");
        await GitAsync(pusher, "init", "--quiet");
        await GitAsync(pusher, "checkout", "--quiet", "-b", Primary);
        await File.WriteAllTextAsync(Path.Combine(pusher, ".gitattributes"), "*.txt filter=marking\n", None);
        first = await CommitAsync("base.txt", "the base\n", "The base");
        await GitAsync(pusher, "push", "--quiet", remote, $"HEAD:refs/heads/{Primary}");

        await GitAsync(pusher, "checkout", "--quiet", "-b", "feature");
        feature = await CommitAsync("feature.txt", "the feature\n", "Add the feature\n\nIt does the thing, with élán.\n\n    commit indented in the message");
        await GitAsync(pusher, "checkout", "--quiet", "-b", "side");
        side = await CommitAsync("side.txt", "the side\n", "Add the side");
        await GitAsync(pusher, "checkout", "--quiet", "feature");
        await GitAsync(pusher, With(minutes++), "merge", "--quiet", "--no-ff", "-m", "Merge the side", "side");
        merge = await GitAsync(pusher, "rev-parse", "HEAD");
        await GitAsync(pusher, "push", "--quiet", remote, $"HEAD:refs/pull/{Number}/head");

        // The primary branch moves on after the fork, so its change is in no correct diff of the pull request.
        await GitAsync(pusher, "checkout", "--quiet", Primary);
        await CommitAsync("base.txt", "the base, moved on\n", "Move the base on");
        await GitAsync(pusher, "push", "--quiet", remote, $"HEAD:refs/heads/{Primary}");
        await GitAsync(pusher, "checkout", "--quiet", "feature");

        await GitAsync(clone, "init", "--bare", "--quiet");
        await GitAsync(clone, "remote", "add", Git.Remote, remote);
        await GitAsync(clone, "config", "--replace-all", $"remote.{Git.Remote}.fetch", $"+refs/heads/*:refs/remotes/{Git.Remote}/*");
        await GitAsync(clone, "config", "filter.marking.smudge", Marking("smudge") + " && cat");
        await GitAsync(clone, "config", "filter.marking.clean", Marking("clean") + " && cat");
        await GitAsync(clone, "config", "filter.marking.process", Marking("process") + " && exit 1");
        await GitAsync(clone, "config", "filter.marking.required", "true");
        foreach (string hook in new[] { "post-checkout", "reference-transaction", "post-index-change" })
        {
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

        // Every setting that would change what the diff's headers or the log's records read.
        string mailmap = Path.Combine(node.Home.Path, "mailmap");
        await File.WriteAllTextAsync(mailmap, "Mapped Name <mapped@example.com> Ada Lovelace <ada@example.com>\n", None);
        foreach ((string key, string value) in new[]
        {
            ("diff.noprefix", "true"), ("diff.mnemonicPrefix", "true"), ("diff.external", "false"), ("color.ui", "always"),
            ("log.showSignature", "true"), ("log.mailmap", "true"), ("mailmap.file", mailmap), ("i18n.logOutputEncoding", "ISO-8859-1"),
            ("log.decorate", "full"), ("log.date", "relative"),
        })
        {
            await GitAsync(clone, "config", key, value);
        }

        reported = ("open", Primary, merge, "example/repo");
        github.On(r => r.IsPullRequestRead, _ => FakeGitHub.Json(HttpStatusCode.OK, PullRequest()));
    }

    public async Task DisposeAsync()
    {
        await module.DisposeAsync();
        await node.DisposeAsync();
    }

    [Fact]
    public async Task An_open_pull_request_in_the_parcels_repository_is_checked_out_detached_at_its_head_with_its_diff_and_log_beside_it()
    {
        (Guid parcel, Guid flowRun, string work) = await AtStepAsync();

        JsonElement result = Done(await DispatchAsync(parcel, flowRun));

        Assert.Equal(Number, result.GetProperty("pull-request").GetInt32());
        Assert.Equal(merge, result.GetProperty("head").GetString());
        Assert.Equal(first, result.GetProperty("base").GetString());
        Assert.Equal(merge, await GitAsync(work, "rev-parse", "HEAD"));
        Assert.False((await TryGitAsync(work, "symbolic-ref", "--quiet", "HEAD")).Succeeded, "HEAD is detached");
        ListedWorktree listed = Assert.Single(await ListedAsync(), w => RealPath.Same(w.Path, work));
        Assert.Equal((merge, null, null), (listed.Head, listed.Branch, listed.Locked));
        Assert.Equal("the feature\n", (await File.ReadAllTextAsync(Path.Combine(work, "feature.txt"), None)).ReplaceLineEndings("\n"));
        Assert.Equal(string.Empty, await GitAsync(clone, "for-each-ref", "refs/heads/"));
        Assert.Empty(Directory.EnumerateFiles(marks));

        string diff = Read(work, PullRequestDiffStep.DiffFileName);
        Assert.Equal(
            await GitAsync(pusher, "-c", "diff.noprefix=false", "diff", "--no-color", "--no-ext-diff", "--no-textconv", first, merge),
            diff.TrimEnd('\n'));
        Assert.Contains("diff --git a/feature.txt b/feature.txt", diff, StringComparison.Ordinal);
        Assert.Contains("+++ b/side.txt", diff, StringComparison.Ordinal);
        // the primary branch's move after the fork is no part of the pull request
        Assert.DoesNotContain("base.txt", diff, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b[", diff, StringComparison.Ordinal);

        Assert.Equal(
            Record(merge, 3, "Merge the side") + Record(side, 2, "Add the side")
                + Record(feature, 1, "Add the feature", string.Empty, "It does the thing, with élán.", string.Empty, "    commit indented in the message"),
            Read(work, PullRequestDiffStep.LogFileName));
    }

    [Fact]
    public async Task Every_git_command_runs_with_replacement_objects_hooks_and_the_fsmonitor_off_and_the_file_write_with_no_filter_and_no_symbolic_links()
    {
        (Guid parcel, Guid flowRun, _) = await AtStepAsync();

        Done(await DispatchAsync(parcel, flowRun));

        IReadOnlyList<CommandLine> commands = recorder.Git;
        Assert.Contains(commands, c => c.IsGit("fetch"));
        Assert.Contains(commands, c => c.IsGit("diff"));
        Assert.Contains(commands, c => c.IsGit("log"));
        Assert.All(commands, Guarded);
        IReadOnlyDictionary<string, string> write = Settings(Assert.Single(commands, c => c.IsGit("read-tree")));
        Assert.Equal(
            [string.Empty, string.Empty, string.Empty, "false"],
            new[] { "clean", "smudge", "process", "required" }.Select(v => write[$"filter.marking.{v}"]));
        Assert.Equal("false", write["core.symlinks"]);
        Assert.Empty(Directory.EnumerateFiles(marks));
    }

    [Fact]
    public async Task A_replace_ref_in_the_clone_mapping_the_head_to_another_commit_changes_neither_the_diff_the_checkout_nor_the_log()
    {
        // Another commit on the pull request's fork point, with a different change to the same file, which the clone holds and maps the head to.
        await GitAsync(pusher, "checkout", "--quiet", "-b", "replacement", first);
        string replacement = await CommitAsync("feature.txt", "the replacement\n", "Add the replacement");
        await GitAsync(pusher, "push", "--quiet", remote, $"{replacement}:refs/heads/replacement");
        await GitAsync(pusher, "checkout", "--quiet", "feature");
        await GitAsync(clone, "fetch", "--quiet", Git.Remote);
        await GitAsync(clone, "update-ref", $"refs/replace/{merge}", replacement);

        // git run without the guards reads the replacement under the head's id
        string replaced = await UnguardedGitAsync(clone, "log", "--format=%s", "-1", merge);
        Assert.Equal("Add the replacement", replaced);
        (Guid parcel, Guid flowRun, string work) = await AtStepAsync();

        JsonElement result = Done(await DispatchAsync(parcel, flowRun));

        Assert.Equal(merge, result.GetProperty("head").GetString());
        string diff = Read(work, PullRequestDiffStep.DiffFileName);
        Assert.Contains("+the feature", diff, StringComparison.Ordinal);
        Assert.Contains("+++ b/side.txt", diff, StringComparison.Ordinal);
        Assert.DoesNotContain("the replacement", diff, StringComparison.Ordinal);
        Assert.Equal("the feature\n", (await File.ReadAllTextAsync(Path.Combine(work, "feature.txt"), None)).ReplaceLineEndings("\n"));
        Assert.True(File.Exists(Path.Combine(work, "side.txt")));
        string log = Read(work, PullRequestDiffStep.LogFileName);
        Assert.Contains($"commit {merge}\n", log, StringComparison.Ordinal);
        Assert.Contains("    Merge the side\n", log, StringComparison.Ordinal);
        Assert.Contains("    Add the feature\n", log, StringComparison.Ordinal);
        Assert.DoesNotContain("Add the replacement", log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_graft_in_the_clone_giving_the_base_branch_the_head_as_a_parent_changes_neither_the_diff_nor_the_log()
    {
        // A graft line keeps the base branch's tip under its own id but adds the pull request's head to its parents.
        await GitAsync(clone, "fetch", "--quiet", Git.Remote, $"refs/pull/{Number}/head", $"+refs/heads/*:refs/remotes/{Git.Remote}/*");
        string onto = await GitAsync(clone, "rev-parse", $"refs/remotes/{Git.Remote}/{Primary}");
        string[] parents = (await GitAsync(clone, "rev-parse", $"{onto}^@")).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        Directory.CreateDirectory(Path.Combine(clone, "info"));
        await File.WriteAllTextAsync(Path.Combine(clone, "info", "grafts"), string.Join(' ', [onto, .. parents, merge]) + "\n", None);

        // git run without the guards finds the head itself as the merge base, so its diff and log would be empty
        Assert.Equal(merge, await UnguardedGitAsync(clone, "merge-base", merge, onto));
        (Guid parcel, Guid flowRun, string work) = await AtStepAsync();

        JsonElement result = Done(await DispatchAsync(parcel, flowRun));

        Assert.Equal(merge, result.GetProperty("head").GetString());
        Assert.Equal(first, result.GetProperty("base").GetString());
        string diff = Read(work, PullRequestDiffStep.DiffFileName);
        Assert.Contains("+the feature", diff, StringComparison.Ordinal);
        Assert.Contains("+++ b/side.txt", diff, StringComparison.Ordinal);
        string log = Read(work, PullRequestDiffStep.LogFileName);
        Assert.Contains($"commit {merge}\n", log, StringComparison.Ordinal);
        Assert.Contains("    Add the feature\n", log, StringComparison.Ordinal);
        Assert.Contains("    Add the side\n", log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_head_is_fetched_by_the_pull_requests_ref_into_a_namespace_of_its_own_moving_no_remote_tracking_ref_or_branch()
    {
        // a base other than the primary branch, which the clone's refspec would otherwise map to a remote-tracking ref
        await GitAsync(pusher, "push", "--quiet", remote, $"{first}:refs/heads/release");
        reported = reported with { Base = "release" };
        (Guid parcel, Guid flowRun, _) = await AtStepAsync();

        JsonElement result = Done(await DispatchAsync(parcel, flowRun));

        Assert.Equal(first, result.GetProperty("base").GetString());
        CommandLine fetch = Assert.Single(recorder.Git, c => c.IsGit("fetch"));
        Assert.Contains($"+refs/pull/{Number}/head:{ProjectClones.PullRequestRefsOf(Number)}/head", fetch.Arguments);
        Assert.DoesNotContain(fetch.Arguments, a => a.Contains("feature", StringComparison.Ordinal));
        Assert.Equal(
            [$"{ProjectClones.PullRequestRefsOf(Number)}/base", $"{ProjectClones.PullRequestRefsOf(Number)}/head"],
            (await GitAsync(clone, "for-each-ref", "--format=%(refname)")).Split('\n'));
        Assert.False(File.Exists(Path.Combine(clone, "FETCH_HEAD")));
    }

    [Theory]
    [InlineData("someone/repo")]
    [InlineData("example/repo-fork")]
    [InlineData(null)]
    public async Task A_head_in_another_repository_pauses_with_the_stop_lever_before_anything_is_fetched_or_added(string? repository)
    {
        reported = reported with { Repository = repository };
        (Guid parcel, Guid flowRun, string work) = await AtStepAsync();

        SystemStepAnswer.Paused paused = Paused(await DispatchAsync(parcel, flowRun));

        Assert.StartsWith($"Step '{Step}' refused pull request #{Number} in example/repo: its head is ", paused.Reason, StringComparison.Ordinal);
        Assert.Contains(repository ?? "a repository GitHub reports as absent", paused.Reason, StringComparison.Ordinal);
        Assert.Equal(Levers.HeadElsewhere(Step), paused.Lever);
        Assert.StartsWith("Stop the flow run", paused.Lever, StringComparison.Ordinal);
        Assert.Empty(recorder.Git);
        Assert.False(Directory.Exists(work));
    }

    [Fact]
    public async Task A_head_repository_that_differs_only_in_letter_case_is_the_parcels_own()
    {
        reported = reported with { Repository = "Example/REPO" };
        (Guid parcel, Guid flowRun, _) = await AtStepAsync();

        Assert.Equal(merge, Done(await DispatchAsync(parcel, flowRun)).GetProperty("head").GetString());
    }

    [Theory]
    [InlineData("closed", "pull request #17 in example/repo is closed, not open")]
    [InlineData("bad;name", "base branch whose name the step does not act on")]
    public async Task A_pull_request_the_step_does_not_check_out_pauses_with_the_perform_again_lever_before_any_fetch(string what, string reason)
    {
        reported = what == "closed"
            ? reported with { State = "closed" }
            : reported with { Base = what };
        (Guid parcel, Guid flowRun, _) = await AtStepAsync();

        Assert.Contains(reason, PausedToPerformAgain(await DispatchAsync(parcel, flowRun)), StringComparison.Ordinal);
        Assert.DoesNotContain(recorder.Git, c => c.IsGit("fetch") || c.IsGit("worktree", "add"));
    }

    [Theory]
    [InlineData(null, "the parcel's pull-request field has no value")]
    [InlineData("abc", "holds 'abc', which is no pull request number")]
    [InlineData("0", "holds '0', which is no pull request number")]
    [InlineData("-3", "holds '-3', which is no pull request number")]
    public async Task A_pull_request_field_with_no_positive_number_pauses_before_github_is_asked_or_anything_fetched(string? value, string reason)
    {
        (Guid parcel, Guid flowRun, _) = await AtStepAsync(value);

        Assert.Contains(reason, PausedToPerformAgain(await DispatchAsync(parcel, flowRun)), StringComparison.Ordinal);
        Assert.Empty(github.Requests);
        Assert.Empty(recorder.Git);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "GitHub knows no pull request #17 in example/repo")]
    [InlineData(HttpStatusCode.InternalServerError, "status 500")]
    public async Task A_github_request_that_fails_pauses_with_the_perform_again_lever_before_any_fetch(HttpStatusCode status, string reason)
    {
        github.Refuse(r => r.IsPullRequestRead, status, "Not Found");
        (Guid parcel, Guid flowRun, _) = await AtStepAsync();

        Assert.Contains(reason, PausedToPerformAgain(await DispatchAsync(parcel, flowRun)), StringComparison.Ordinal);
        Assert.Empty(recorder.Git);
    }

    [Fact]
    public async Task A_remote_that_is_no_github_repository_pauses_before_github_is_asked_or_anything_fetched()
    {
        const string other = "elsewhere";
        await node.Projects.AddAsync(Principal.LocalOwner, other, ["git@gitlab.example:team/repo.git"], RegisteredProjects.Settings, None);
        await Publishing.FlowAsync(node.Daemon, other, SoftwareNode.Steps);
        Parcel parcel = await node.TaskAsync("Review elsewhere", other);
        await node.Parcels.SetFieldAsync(Principal.LocalOwner, other, parcel.Id, TaskFields.PullRequest, FieldValue.OfReference("17", FakeGitHub.Url), None);
        Guid flowRun = (await node.HeldAsync(parcel.Id, Step, other)).FlowRunId;

        SystemStepAnswer outcome = await node.DispatchAsync(SoftwareSteps.PullRequestDiff, parcel.Id, flowRun, project: other, module: module);

        Assert.Contains("is not a github.com repository", PausedToPerformAgain(outcome), StringComparison.Ordinal);
        Assert.Empty(github.Requests);
        Assert.Empty(recorder.Git);
    }

    [Fact]
    public async Task A_credential_profile_that_yields_no_token_pauses_with_the_lever_the_gated_merge_gives()
    {
        Directory.CreateDirectory(Path.Combine(node.Home.ModuleAreaOf(SoftwareSteps.Module), "work"));
        await node.Services.GetRequiredService<ModuleSettingsService>().SelectProfileAsync(Principal.LocalOwner, Project, SoftwareSteps.Module, "work", None);
        string tokenPath = Path.Combine(node.Home.ModuleAreaOf(SoftwareSteps.Module), "work", SoftwareSettings.GitHubTokenFile);
        (Guid parcel, Guid flowRun, _) = await AtStepAsync();

        SystemStepAnswer.Paused paused = Paused(await DispatchAsync(parcel, flowRun));

        Assert.StartsWith($"Step '{Step}' checked nothing out: no GitHub token is available, because the credential profile 'work' yields no GitHub token", paused.Reason, StringComparison.Ordinal);
        Assert.Equal(Levers.SelectProfile(Step, Project, tokenPath), paused.Lever);
        Assert.Empty(github.Requests);
        Assert.Empty(recorder.Git);
    }

    [Fact]
    public async Task A_fetched_head_other_than_the_one_github_reported_pauses_and_leaves_no_checkout_or_file_where_an_earlier_performance_left_them()
    {
        (Guid parcel, Guid flowRun, string work) = await AtStepAsync();
        Done(await DispatchAsync(parcel, flowRun));
        Assert.True(File.Exists(Path.Combine(work, ".coanda", PullRequestDiffStep.LogFileName)));
        reported = reported with { Head = Elsewhere };

        string reason = PausedToPerformAgain(await DispatchAsync(parcel, flowRun));

        Assert.Contains($"pull request #{Number} moved after it was inspected: GitHub reported its head as {Elsewhere}, and refs/pull/{Number}/head fetched as {merge}", reason, StringComparison.Ordinal);
        await NothingAtAsync(work);
    }

    [Fact]
    public async Task A_head_that_tracks_coanda_in_another_letter_case_is_refused_and_leaves_no_checkout_or_file()
    {
        Directory.CreateDirectory(Path.Combine(pusher, ".Coanda"));
        string tracking = await PushHeadAsync(Path.Combine(".Coanda", "notes.md"), "not the daemon's\n");
        reported = reported with { Head = tracking };
        (Guid parcel, Guid flowRun, string work) = await AtStepAsync();

        string reason = PausedToPerformAgain(await DispatchAsync(parcel, flowRun));

        Assert.Contains($"Commit {tracking} of pull request #{Number}'s head tracks .coanda", reason, StringComparison.Ordinal);
        Assert.Contains(".Coanda/notes.md", reason, StringComparison.Ordinal);
        await NothingAtAsync(work);
    }

    [Fact]
    public async Task A_diff_larger_than_the_runner_keeps_pauses_and_leaves_neither_file()
    {
        string big = await PushHeadAsync("big.dat", new string('x', 80) + "\n" + string.Concat(Enumerable.Repeat(new string('y', 99) + "\n", 11_000)));
        reported = reported with { Head = big };
        (Guid parcel, Guid flowRun, string work) = await AtStepAsync();

        string reason = PausedToPerformAgain(await DispatchAsync(parcel, flowRun));

        Assert.Contains("wrote more output than the daemon keeps", reason, StringComparison.Ordinal);
        NoFileAt(work);
    }

    [Fact]
    public async Task A_file_that_cannot_be_written_pauses_and_leaves_neither_file()
    {
        (Guid parcel, Guid flowRun, string work) = await AtStepAsync();
        // something takes the log's path while the log is produced, so its write fails after the diff's succeeded
        recorder.Before = c =>
        {
            if (c.IsGit("log"))
            {
                Directory.CreateDirectory(Path.Combine(work, ".coanda", PullRequestDiffStep.LogFileName));
            }
        };

        string reason = PausedToPerformAgain(await DispatchAsync(parcel, flowRun));

        Assert.Contains($"could not write {PullRequestDiffStep.DiffPath} and {PullRequestDiffStep.LogPath}", reason, StringComparison.Ordinal);
        NoFileAt(work);
    }

    [Fact]
    public async Task Performed_again_after_the_pull_request_moved_the_checkout_and_both_files_describe_the_head_github_reports_now()
    {
        (Guid parcel, Guid flowRun, string work) = await AtStepAsync();
        Done(await DispatchAsync(parcel, flowRun));
        string later = await PushHeadAsync("later.txt", "pushed after the first review\n");
        reported = reported with { Head = later };

        JsonElement again = Done(await DispatchAsync(parcel, flowRun));

        Assert.Equal(later, again.GetProperty("head").GetString());
        Assert.Equal(later, await GitAsync(work, "rev-parse", "HEAD"));
        Assert.True(File.Exists(Path.Combine(work, "later.txt")));
        Assert.Contains("+++ b/later.txt", Read(work, PullRequestDiffStep.DiffFileName), StringComparison.Ordinal);
        Assert.StartsWith($"commit {later}\n", Read(work, PullRequestDiffStep.LogFileName), StringComparison.Ordinal);
        Assert.Single(await ListedAsync(), w => !w.Bare);
    }

    [Fact]
    public async Task Performed_again_at_the_same_head_it_writes_the_checkout_afresh_whatever_the_work_path_was_left_holding()
    {
        (Guid parcel, Guid flowRun, string work) = await AtStepAsync();
        Done(await DispatchAsync(parcel, flowRun));
        string[] tracked = (await GitAsync(clone, "ls-tree", "-r", "--name-only", merge)).Split('\n');
        Assert.Contains("feature.txt", tracked);
        Assert.Contains("side.txt", tracked);
        Dictionary<string, byte[]> written = tracked.ToDictionary(
            f => f, f => File.ReadAllBytes(Path.Combine(work, f)), StringComparer.Ordinal);
        await File.WriteAllTextAsync(Path.Combine(work, "feature.txt"), "changed after the first performance\n", None);
        await File.WriteAllTextAsync(Path.Combine(work, "untracked.txt"), "added after the first performance\n", None);
        File.Delete(Path.Combine(work, ".coanda", PullRequestDiffStep.LogFileName));
        string outside = Path.Combine(node.Home.Path, "outside.txt");
        await File.WriteAllTextAsync(outside, "outside the work path\n", None);
        if (!OperatingSystem.IsWindows())
        {
            File.Delete(Path.Combine(work, "side.txt"));
            File.CreateSymbolicLink(Path.Combine(work, "side.txt"), outside);
        }

        int before = recorder.Git.Count;

        Assert.Equal(merge, Done(await DispatchAsync(parcel, flowRun)).GetProperty("head").GetString());

        Assert.All(tracked, f => Assert.Equal(written[f], File.ReadAllBytes(Path.Combine(work, f))));
        string[] entries = [.. Directory.EnumerateFileSystemEntries(work, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })];
        Assert.DoesNotContain(entries, e => new FileInfo(e).LinkTarget is not null);
        string[] expected = [.. tracked, ".git", $".coanda/{PullRequestDiffStep.DiffFileName}", $".coanda/{PullRequestDiffStep.LogFileName}"];
        Assert.Equal(
            expected.Order(StringComparer.Ordinal),
            entries.Where(File.Exists).Select(e => Path.GetRelativePath(work, e).Replace('\\', '/')).Order(StringComparer.Ordinal),
            StringComparer.Ordinal);
        Assert.Contains("+the feature", Read(work, PullRequestDiffStep.DiffFileName), StringComparison.Ordinal);
        Assert.StartsWith($"commit {merge}\n", Read(work, PullRequestDiffStep.LogFileName), StringComparison.Ordinal);
        Assert.Equal("outside the work path\n", await File.ReadAllTextAsync(outside, None));
        Assert.Single(await ListedAsync(), w => !w.Bare);
        IReadOnlyList<CommandLine> again = [.. recorder.Git.Skip(before)];
        Assert.Contains(again, c => c.IsGit("worktree", "remove"));
        Assert.Contains(again, c => c.IsGit("worktree", "add"));
        Assert.All(again, Guarded);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Performed_again_after_a_stopped_removal_left_part_of_the_checkout_it_writes_the_checkout_afresh(bool pruned)
    {
        (Guid parcel, Guid flowRun, string work) = await AtStepAsync();
        Done(await DispatchAsync(parcel, flowRun));
        // A removal stopped once git deleted the worktree's .git file leaves the rest of the directory, and an
        // entry git lists as prunable until a later prune drops it.
        File.Delete(Path.Combine(work, ".git"));
        await File.WriteAllTextAsync(Path.Combine(work, "untracked.txt"), "left by the stopped removal\n", None);
        if (pruned)
        {
            await GitAsync(clone, "worktree", "prune");
            Assert.DoesNotContain(await ListedAsync(), w => RealPath.Same(w.Path, work));
        }

        Assert.Equal(merge, Done(await DispatchAsync(parcel, flowRun)).GetProperty("head").GetString());

        Assert.Equal(merge, await GitAsync(work, "rev-parse", "HEAD"));
        Assert.False(File.Exists(Path.Combine(work, "untracked.txt")));
        Assert.Contains("+the feature", Read(work, PullRequestDiffStep.DiffFileName), StringComparison.Ordinal);
        Assert.StartsWith($"commit {merge}\n", Read(work, PullRequestDiffStep.LogFileName), StringComparison.Ordinal);
        Assert.Single(await ListedAsync(), w => !w.Bare);
    }

    [Fact]
    public async Task A_symbolic_link_the_head_tracks_is_written_as_a_plain_file_holding_its_target_and_the_work_path_holds_no_link()
    {
        string outside = Path.Combine(node.Home.Path, "outside.txt");
        await File.WriteAllTextAsync(outside, "outside the work path\n", None);
        // The link is made in the index alone, so no platform need be able to make one on disk.
        string held = Path.Combine(node.Home.Path, "link-target");
        await File.WriteAllTextAsync(held, outside.Replace('\\', '/'), None);
        string blob = await GitAsync(pusher, "hash-object", "-w", held);
        await GitAsync(pusher, "update-index", "--add", "--cacheinfo", $"120000,{blob},escape");
        await GitAsync(pusher, With(minutes++), "-c", "commit.gpgsign=false", "commit", "--quiet", "-m", "Add a link out");
        string linked = await GitAsync(pusher, "rev-parse", "HEAD");
        await GitAsync(pusher, "push", "--quiet", remote, $"HEAD:refs/pull/{Number}/head");
        Assert.Equal("120000", (await GitAsync(pusher, "ls-tree", linked, "escape")).Split(' ')[0]);
        reported = reported with { Head = linked };
        (Guid parcel, Guid flowRun, string work) = await AtStepAsync();

        Done(await DispatchAsync(parcel, flowRun));

        var written = new FileInfo(Path.Combine(work, "escape"));
        Assert.True(written.Exists);
        Assert.Null(written.LinkTarget);
        Assert.Equal(await GitAsync(pusher, "cat-file", "blob", blob), await File.ReadAllTextAsync(written.FullName, None));
        Assert.DoesNotContain(
            Directory.EnumerateFileSystemEntries(work, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }),
            p => new FileInfo(p).LinkTarget is not null);
    }

    [Fact]
    public async Task The_end_of_the_flow_run_removes_the_checkout_from_the_work_path_and_the_clones_worktree_list()
    {
        (Guid parcel, Guid flowRun, string work) = await AtStepAsync();
        Done(await DispatchAsync(parcel, flowRun));
        await node.StopAsync(flowRun);

        await module.FeedAsync(new FeedDelivery([new FeedEvent.FlowRunEnded(Project, 1, flowRun)]), None);

        Assert.False(Directory.Exists(work));
        Assert.DoesNotContain(await ListedAsync(), w => RealPath.Same(w.Path, work));
    }

    [Fact]
    public async Task The_removal_at_the_end_of_the_flow_run_runs_with_no_hook_and_the_fsmonitor_off()
    {
        (Guid parcel, Guid flowRun, string work) = await AtStepAsync();
        Done(await DispatchAsync(parcel, flowRun));
        await node.StopAsync(flowRun);
        int before = recorder.Git.Count;

        await module.FeedAsync(new FeedDelivery([new FeedEvent.FlowRunEnded(Project, 1, flowRun)]), None);

        Assert.False(Directory.Exists(work));
        Guarded(Assert.Single(recorder.Git.Skip(before), c => c.IsGit("worktree", "remove")));
        Assert.Empty(Directory.EnumerateFiles(marks));
    }

    /// <summary>
    /// Asserts that <paramref name="command"/> runs with replacement objects, grafts, and the commit-graph off,
    /// <c>core.hooksPath</c> under the clone's <c>HEAD</c>, the hook events turned off, and <c>core.fsmonitor</c> off.
    /// </summary>
    private void Guarded(CommandLine command)
    {
        IReadOnlyDictionary<string, string> settings = Settings(command);
        Assert.Equal("1", command.Environment["GIT_NO_REPLACE_OBJECTS"]);
        Assert.Equal("false", settings["core.useReplaceRefs"]);
        Assert.Equal("/dev/null", command.Environment["GIT_GRAFT_FILE"]);
        Assert.Equal("false", settings["core.commitGraph"]);
        Assert.Equal("false", settings["gc.writeCommitGraph"]);
        Assert.Equal("false", settings["fetch.writeCommitGraph"]);
        Assert.Equal("0", command.Environment["GIT_TEST_COMMIT_GRAPH"]);
        Assert.Equal(Path.Combine(clone, "HEAD", "hooks"), settings["core.hooksPath"]);
        Assert.All(new[] { "reference-transaction", "post-checkout", "post-index-change", "pre-auto-gc" }, e => Assert.Equal("false", settings[$"hook.{e}.enabled"]));
        Assert.Equal("false", settings["core.fsmonitor"]);
    }

    /// <summary>The pull request as GitHub reads it, from <see cref="reported"/>.</summary>
    private JsonObject PullRequest() => new()
    {
        ["number"] = Number,
        ["state"] = reported.State,
        ["merged"] = false,
        ["merge_commit_sha"] = null,
        ["mergeable"] = true,
        ["base"] = new JsonObject { ["ref"] = reported.Base, ["sha"] = first },
        ["head"] = new JsonObject
        {
            ["ref"] = "feature",
            ["sha"] = reported.Head,
            ["repo"] = reported.Repository is { } repository ? new JsonObject { ["full_name"] = repository } : null,
        },
    };

    /// <summary>The log's record of <paramref name="commit"/>, made at the minute <paramref name="minute"/>, with the message lines <paramref name="message"/>.</summary>
    private static string Record(string commit, int minute, params string[] message) =>
        $"commit {commit}\nauthor Ada Lovelace <ada@example.com>\ndate {When(minute):yyyy-MM-ddTHH:mm:ss}+02:00\n\n"
        + string.Concat(message.Select(l => $"    {l}\n")) + "\n";

    /// <summary>The time a commit made at <paramref name="minute"/> is dated, in a zone two hours east, which every git prints the same way in strict ISO 8601.</summary>
    private static DateTimeOffset When(int minute) => new DateTimeOffset(2026, 1, 2, 3, 0, 0, TimeSpan.FromHours(2)).AddMinutes(minute);

    /// <summary>The first argument to <see cref="GitAsync"/> that dates the commit it makes at <paramref name="minute"/>.</summary>
    private static string With(int minute) => $"--date-minute={minute}";

    /// <summary>The work path holds no checkout, no worktree entry, and neither file.</summary>
    private async Task NothingAtAsync(string work)
    {
        NoFileAt(work);
        Assert.False(Directory.Exists(work));
        Assert.DoesNotContain(await ListedAsync(), w => RealPath.Same(w.Path, work));
    }

    private static void NoFileAt(string work)
    {
        Assert.False(File.Exists(Path.Combine(work, ".coanda", PullRequestDiffStep.DiffFileName)));
        Assert.False(File.Exists(Path.Combine(work, ".coanda", PullRequestDiffStep.LogFileName)));
    }

    private static string Read(string work, string file) =>
        File.ReadAllText(Path.Combine(work, ".coanda", file)).ReplaceLineEndings("\n");

    /// <summary>A shell command that leaves a file named <paramref name="name"/> in the marks directory.</summary>
    private string Marking(string name) => $"touch '{Path.Combine(marks, name).Replace('\\', '/')}'";

    /// <summary>A task naming pull request <see cref="Number"/>, a flow run on it sitting in the step, and that flow run's work path.</summary>
    private Task<(Guid Parcel, Guid FlowRun, string Work)> AtStepAsync() => AtStepAsync(Number.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary><see cref="AtStepAsync()"/>, with the task's pull-request field holding <paramref name="pullRequest"/>, or no value when it is null.</summary>
    private async Task<(Guid Parcel, Guid FlowRun, string Work)> AtStepAsync(string? pullRequest)
    {
        Parcel parcel = await node.TaskAsync("Review the pull request");
        if (pullRequest is not null)
        {
            await node.Parcels.SetFieldAsync(Principal.LocalOwner, Project, parcel.Id, TaskFields.PullRequest, FieldValue.OfReference(pullRequest, FakeGitHub.Url), None);
        }

        Guid flowRun = (await node.HeldAsync(parcel.Id, Step)).FlowRunId;
        return (parcel.Id, flowRun, node.Home.FlowRunWorkPath(Project, flowRun));
    }

    private Task<SystemStepAnswer> DispatchAsync(Guid parcel, Guid flowRun) =>
        node.DispatchAsync(SoftwareSteps.PullRequestDiff, parcel, flowRun, module: module);

    /// <summary>Commits <paramref name="content"/> as <paramref name="file"/> on the pusher's branch, dated at the next minute, returning the commit.</summary>
    private async Task<string> CommitAsync(string file, string content, string message)
    {
        await File.WriteAllTextAsync(Path.Combine(pusher, file), content, None);
        await GitAsync(pusher, "add", "--", file);
        await GitAsync(pusher, With(minutes++), "-c", "commit.gpgsign=false", "commit", "--quiet", "-m", message);
        return await GitAsync(pusher, "rev-parse", "HEAD");
    }

    /// <summary>Commits <paramref name="content"/> as <paramref name="file"/> on the pull request's head and pushes it to <c>refs/pull/17/head</c>, returning the commit.</summary>
    private async Task<string> PushHeadAsync(string file, string content)
    {
        string commit = await CommitAsync(file, content, $"Add {file.Replace('\\', '/')}");
        await GitAsync(pusher, "push", "--quiet", "--force", remote, $"HEAD:refs/pull/{Number}/head");
        return commit;
    }

    /// <summary>The worktrees the clone lists.</summary>
    private async Task<IReadOnlyList<ListedWorktree>> ListedAsync() =>
        ListedWorktree.Parse(await GitAsync(clone, "worktree", "list", "--porcelain"));

    /// <summary>The settings a command gives git through <c>GIT_CONFIG_COUNT</c>, by key, a later one winning.</summary>
    private static Dictionary<string, string> Settings(CommandLine command)
    {
        int count = command.Environment.TryGetValue("GIT_CONFIG_COUNT", out string? given) ? int.Parse(given, System.Globalization.CultureInfo.InvariantCulture) : 0;
        var settings = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < count; i++)
        {
            settings[command.Environment[$"GIT_CONFIG_KEY_{i}"]] = command.Environment[$"GIT_CONFIG_VALUE_{i}"];
        }

        return settings;
    }

    /// <summary>
    /// Runs git in <paramref name="directory"/> and returns its trimmed output; a failure fails the test. A
    /// first argument <c>--date-minute=&lt;n&gt;</c> dates the commit it makes at that minute.
    /// </summary>
    private static async Task<string> GitAsync(string directory, params string[] arguments)
    {
        CommandResult result = await TryGitAsync(directory, arguments);
        Assert.True(result.Succeeded, $"git {string.Join(' ', arguments)} exited with code {result.ExitCode}: {result.StandardError}");
        return result.StandardOutput.Trim();
    }

    private static Task<CommandResult> TryGitAsync(string directory, params string[] arguments)
    {
        Dictionary<string, string> variables = new(Variables);
        if (arguments is [string dated, .. string[] rest] && dated.StartsWith("--date-minute=", StringComparison.Ordinal))
        {
            string when = When(int.Parse(dated["--date-minute=".Length..], System.Globalization.CultureInfo.InvariantCulture)).ToString("yyyy-MM-ddTHH:mm:sszzz", System.Globalization.CultureInfo.InvariantCulture);
            variables["GIT_AUTHOR_DATE"] = when;
            variables["GIT_COMMITTER_DATE"] = when;
            arguments = rest;
        }

        return Runner.RunAsync(new CommandLine("git", arguments, directory, variables) { Limit = Git.Limit }, None);
    }

    /// <summary>
    /// Runs git as <see cref="GitAsync"/> does, but with none of <c>GIT_NO_REPLACE_OBJECTS</c>, <c>GIT_GRAFT_FILE</c>,
    /// and the settings given through <c>GIT_CONFIG_COUNT</c>, so a replace ref or graft the repository holds takes effect.
    /// </summary>
    private static async Task<string> UnguardedGitAsync(string directory, params string[] arguments)
    {
        Dictionary<string, string> variables = Variables
            .Where(v => v.Key is not ("GIT_NO_REPLACE_OBJECTS" or "GIT_GRAFT_FILE") && !v.Key.StartsWith("GIT_CONFIG_", StringComparison.Ordinal))
            .ToDictionary(StringComparer.Ordinal);
        CommandResult result = await Runner.RunAsync(new CommandLine("git", arguments, directory, variables) { Limit = Git.Limit }, None);
        Assert.True(result.Succeeded, $"git {string.Join(' ', arguments)} exited with code {result.ExitCode}: {result.StandardError}");
        return result.StandardOutput.Trim();
    }

    private static JsonElement Done(SystemStepAnswer outcome)
    {
        JsonElement result = Assert.IsType<SystemStepAnswer.Done>(outcome).Result;
        Assert.Equal("done", result.GetProperty("verdict").GetString());
        Assert.Equal(SoftwareSteps.PullRequestDiff, result.GetProperty("systemStep").GetString());
        return result;
    }

    private static SystemStepAnswer.Paused Paused(SystemStepAnswer outcome) => Assert.IsType<SystemStepAnswer.Paused>(outcome);

    private static string PausedToPerformAgain(SystemStepAnswer outcome)
    {
        SystemStepAnswer.Paused paused = Paused(outcome);
        Assert.StartsWith($"Step '{Step}' ", paused.Reason, StringComparison.Ordinal);
        Assert.Equal(FlowRunLevers.PerformAgain(Step), paused.Lever);
        return paused.Reason;
    }

    /// <summary>
    /// The module's command runner: real git, recorded, with an action run before each git command when one
    /// is set, and a <c>gh</c> that prints the scripted token without running.
    /// </summary>
    private sealed class Recorder : ICommandRunner
    {
        private readonly List<CommandLine> commands = [];

        public Action<CommandLine>? Before { get; set; }

        /// <summary>The git commands the module has run.</summary>
        public IReadOnlyList<CommandLine> Git
        {
            get
            {
                lock (commands)
                {
                    return [.. commands.Where(c => c.Program == "git")];
                }
            }
        }

        public Task<CommandResult> RunAsync(CommandLine command, CancellationToken cancellationToken)
        {
            lock (commands)
            {
                commands.Add(command);
            }

            if (command.Program == "gh")
            {
                return Task.FromResult(ScriptedCommandRunner.Ok(ScriptedCommandRunner.GitHubToken + "\n"));
            }

            Before?.Invoke(command);
            return Runner.RunAsync(command, cancellationToken);
        }
    }
}
