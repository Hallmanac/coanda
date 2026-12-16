using Coanda.Core;
using Coanda.Daemon.Windows;
using Coanda.Modules.Software.Repositories;
using Coanda.Modules.Software.Steps;
using Coanda.Sdk.Commands;
using Coanda.Sdk.Repositories;
using Coanda.Tests.Daemon;
using Microsoft.Extensions.Logging.Abstractions;

namespace Coanda.Tests.Modules.Software.Repositories;

/// <summary>
/// The push's <c>.coanda</c> check and its check of the head it was told to expect, against real git: a local bare repository stands in for the remote, a
/// working repository beside it pushes the primary branch there, and the clone is a bare repository where
/// the core keeps it, holding a remote-tracking ref for the primary branch, with the parcel's branch
/// checked out in a worktree of it at the flow run's work path. Nothing contacts any other remote.
/// </summary>
public sealed class PushCoandaGitTests : IAsyncLifetime
{
    private const string Project = "alpha";
    private const string Repo = "repo";
    private const string Primary = "main";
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

    private readonly TemporaryHome temp = new();
    private readonly Guid parcelId = Ids.New();
    private ProjectClones clones = null!;
    private RepoTarget target = null!;
    private string remote = null!;
    private string pusher = null!;
    private string clone = null!;
    private string work = null!;

    private string Branch => ProjectClones.BranchOf(parcelId);

    public async Task InitializeAsync()
    {
        string home = temp.Home.Path;
        remote = Directory.CreateDirectory(Path.Combine(home, "remote.git")).FullName;
        pusher = Directory.CreateDirectory(Path.Combine(home, "pusher")).FullName;
        clone = Directory.CreateDirectory(RepoLayout.ClonePath(home, Project, Repo)).FullName;
        work = Path.Combine(home, "work");
        target = new RepoTarget(Project, Repo, remote, Primary);
        clones = new ProjectClones(home, Runner, NullLogger<ProjectClones>.Instance);

        await GitAsync(remote, "init", "--bare", "--quiet");
        await GitAsync(pusher, "init", "--quiet");
        await GitAsync(pusher, "checkout", "--quiet", "-b", Primary);
        await CommitAsync(pusher, "README.md", "the code");
        await GitAsync(clone, "init", "--bare", "--quiet");
        await GitAsync(clone, "remote", "add", Git.Remote, remote);
    }

    public Task DisposeAsync()
    {
        temp.Dispose();
        return Task.CompletedTask;
    }

    [Theory]
    [InlineData(".coanda")]
    [InlineData(".COANDA")]
    public async Task A_branch_whose_head_tracks_coanda_in_any_letter_case_is_not_pushed(string name)
    {
        await PrimaryPushedAsync();
        await BranchAsync();
        string head = await CommitAsync(work, $"{name}/x", "not the daemon's");

        Push.TracksCoanda refused = Assert.IsType<Push.TracksCoanda>(await clones.PushAsync(target, parcelId, work, null, None));

        Assert.StartsWith($"Commit {head} of branch {Branch}'s head tracks .coanda", refused.Reason, StringComparison.Ordinal);
        Assert.Contains("so nothing is pushed", refused.Reason, StringComparison.Ordinal);
        Assert.Contains($"It tracks 1 path there: {name}/x.", refused.Reason, StringComparison.Ordinal);
        await NotPushedAsync();
    }

    [Fact]
    public async Task A_branch_where_one_unpushed_commit_adds_coanda_and_a_later_one_removes_it_is_not_pushed()
    {
        await PrimaryPushedAsync();
        await BranchAsync();
        string added = await CommitAsync(work, ".coanda/x", "not the daemon's");
        await GitAsync(work, "rm", "--quiet", "-r", "--cached", "--", ".coanda");
        await GitAsync(work, "-c", "commit.gpgsign=false", "commit", "--quiet", "-m", "Remove .coanda");
        string head = await GitAsync(work, "rev-parse", "HEAD");
        await GitAsync(work, "clean", "-fdxq");

        Push.TracksCoanda refused = Assert.IsType<Push.TracksCoanda>(await clones.PushAsync(target, parcelId, work, null, None));

        Assert.StartsWith($"Commit {added} of the commits a push of branch {Branch}'s head {head} would send tracks .coanda", refused.Reason, StringComparison.Ordinal);
        Assert.Contains(".coanda/x", refused.Reason, StringComparison.Ordinal);
        await NotPushedAsync();
    }

    [Fact]
    public async Task A_branch_tracking_coanda_is_refused_for_that_even_when_the_daemon_has_since_changed_the_tracked_files()
    {
        await PrimaryPushedAsync();
        await BranchAsync();
        string head = await CommitAsync(work, ".coanda/review.diff", "an earlier diff");
        // the daemon rewrites its own file, which git status reports as a change once a commit tracks it
        await File.WriteAllTextAsync(Path.Combine(work, ".coanda", "review.diff"), "a later diff", None);
        Assert.NotEmpty(await GitAsync(work, "status", "--porcelain"));

        Push.TracksCoanda refused = Assert.IsType<Push.TracksCoanda>(await clones.PushAsync(target, parcelId, work, null, None));

        Assert.StartsWith($"Commit {head} of branch {Branch}'s head tracks .coanda", refused.Reason, StringComparison.Ordinal);
        await NotPushedAsync();
    }

    [Fact]
    public async Task A_branch_tracking_nothing_under_coanda_is_pushed_and_its_tracking_ref_and_pushed_record_set()
    {
        await PrimaryPushedAsync();
        await BranchAsync();
        string head = await CommitAsync(work, "src/a.txt", "the change");

        Assert.Equal(new Push.Pushed(head), await clones.PushAsync(target, parcelId, work, null, None));

        Assert.Equal(head, await GitAsync(remote, "rev-parse", $"refs/heads/{Branch}"));
        Assert.Equal(head, await GitAsync(clone, "rev-parse", ProjectClones.TrackingRefOf(Branch)));
        Assert.Equal(head, await GitAsync(clone, "config", ProjectClones.PushedKeyOf(Branch)));
    }

    [Fact]
    public async Task A_branch_built_on_a_commit_the_primary_branchs_origin_tracking_ref_reaches_whose_ancestor_tracks_coanda_is_pushed()
    {
        // The primary branch once tracked .coanda and then stopped; origin's remote-tracking ref for it in the clone reaches both commits.
        await CommitAsync(pusher, ".coanda/x", "someone's");
        await GitAsync(pusher, "rm", "--quiet", "-r", "--cached", "--", ".coanda");
        await GitAsync(pusher, "-c", "commit.gpgsign=false", "commit", "--quiet", "-m", "Remove .coanda");
        await GitAsync(pusher, "clean", "-fdxq");
        await PrimaryPushedAsync();
        await BranchAsync();
        string head = await CommitAsync(work, "src/a.txt", "the change");

        Assert.Equal(new Push.Pushed(head), await clones.PushAsync(target, parcelId, work, null, None));

        Assert.Equal(head, await GitAsync(remote, "rev-parse", $"refs/heads/{Branch}"));
    }

    [Theory]
    [InlineData("other")]
    [InlineData("origin-x")]
    public async Task A_branch_whose_unpushed_commit_tracking_coanda_another_remotes_tracking_ref_reaches_is_not_pushed(string otherRemote)
    {
        await PrimaryPushedAsync();
        await BranchAsync();
        string added = await CommitAsync(work, ".coanda/x", "not the daemon's");
        await GitAsync(work, "rm", "--quiet", "-r", "--", ".coanda");
        await GitAsync(work, "-c", "commit.gpgsign=false", "commit", "--quiet", "-m", "Remove .coanda");
        string head = await GitAsync(work, "rev-parse", "HEAD");
        // A remote-tracking ref under a name other than origin's reaches every commit the push would send.
        await GitAsync(clone, "update-ref", $"refs/remotes/{otherRemote}/{Primary}", head);

        Push.TracksCoanda refused = Assert.IsType<Push.TracksCoanda>(await clones.PushAsync(target, parcelId, work, null, None));

        Assert.StartsWith($"Commit {added} of the commits a push of branch {Branch}'s head {head} would send tracks .coanda", refused.Reason, StringComparison.Ordinal);
        await NotPushedAsync();
    }

    [Fact]
    public async Task A_branch_built_on_a_commit_a_nested_origin_tracking_ref_reaches_whose_ancestor_tracks_coanda_is_pushed()
    {
        await PrimaryPushedAsync();
        // A branch on the remote once tracked .coanda and then stopped; origin's remote-tracking ref for it, two components below origin, reaches both commits.
        const string feature = "feature/x";
        await GitAsync(pusher, "checkout", "--quiet", "-b", feature);
        await CommitAsync(pusher, ".coanda/x", "someone's");
        await GitAsync(pusher, "rm", "--quiet", "-r", "--", ".coanda");
        await GitAsync(pusher, "-c", "commit.gpgsign=false", "commit", "--quiet", "-m", "Remove .coanda");
        await GitAsync(pusher, "push", "--quiet", remote, $"HEAD:refs/heads/{feature}");
        await GitAsync(clone, "fetch", "--quiet", Git.Remote, $"+refs/heads/{feature}:refs/remotes/{Git.Remote}/{feature}");
        await GitAsync(clone, "worktree", "add", "--quiet", "-b", Branch, work, $"refs/remotes/{Git.Remote}/{feature}");
        string head = await CommitAsync(work, "src/a.txt", "the change");

        Assert.Equal(new Push.Pushed(head), await clones.PushAsync(target, parcelId, work, null, None));

        Assert.Equal(head, await GitAsync(remote, "rev-parse", $"refs/heads/{Branch}"));
    }

    [Fact]
    public void The_lever_for_a_long_clone_path_fits_in_what_the_window_carries_of_one_value()
    {
        string longClone = "/" + new string('c', 299);
        string branch = new('b', 20);

        string lever = Levers.CoandaPushed("open-pr", longClone, branch);

        Assert.True(lever.Length <= WindowEntries.LongestValue, $"the lever is {lever.Length} characters long");
        Assert.Contains(longClone, lever, StringComparison.Ordinal);
        Assert.Contains($"git --git-dir=<clone> {string.Join(' ', ProjectClones.UnpushedArguments(branch))} lists", lever, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_branch_whose_head_is_not_the_expected_head_is_not_pushed_and_neither_ref_nor_record_moves()
    {
        await PrimaryPushedAsync();
        await BranchAsync();
        string reviewed = await CommitAsync(work, "src/a.txt", "the reviewed change");
        string later = await CommitAsync(work, "src/b.txt", "a change made after the diff");

        Assert.Equal(new Push.Unexpected(later, reviewed), await clones.PushAsync(target, parcelId, work, reviewed, None));

        await NotPushedAsync();
    }

    [Fact]
    public async Task A_branch_with_a_commit_after_the_expected_head_is_pushed_at_it_after_the_levers_first_recovery()
    {
        await PrimaryPushedAsync();
        await BranchAsync();
        string reviewed = await CommitAsync(work, "src/a.txt", "the reviewed change");
        await CommitAsync(work, "src/b.txt", "a change made after the diff");

        await RecoveredAndPushedAsync(reviewed);
    }

    [Fact]
    public async Task A_work_path_whose_head_was_detached_is_pushed_at_the_expected_head_after_the_levers_first_recovery()
    {
        await PrimaryPushedAsync();
        await BranchAsync();
        await GitAsync(work, "checkout", "--quiet", "--detach");
        string reviewed = await CommitAsync(work, "src/a.txt", "the reviewed change, made on a detached head");

        await RecoveredAndPushedAsync(reviewed);
    }

    [Fact]
    public async Task A_work_path_on_a_branch_a_session_made_is_pushed_at_the_expected_head_after_the_levers_first_recovery()
    {
        await PrimaryPushedAsync();
        await BranchAsync();
        await GitAsync(work, "checkout", "--quiet", "-b", "session/own");
        string reviewed = await CommitAsync(work, "src/a.txt", "the reviewed change, made on the session's branch");

        await RecoveredAndPushedAsync(reviewed);
    }

    [Fact]
    public async Task A_branch_whose_head_is_the_expected_head_is_pushed()
    {
        await PrimaryPushedAsync();
        await BranchAsync();
        string head = await CommitAsync(work, "src/a.txt", "the change");

        Assert.Equal(new Push.Pushed(head), await clones.PushAsync(target, parcelId, work, head, None));

        Assert.Equal(head, await GitAsync(remote, "rev-parse", $"refs/heads/{Branch}"));
    }

    [Fact]
    public async Task A_branch_tracking_coanda_whose_head_is_not_the_expected_head_is_refused_for_coanda()
    {
        await PrimaryPushedAsync();
        await BranchAsync();
        string reviewed = await CommitAsync(work, "src/a.txt", "the reviewed change");
        await CommitAsync(work, ".coanda/x", "not the daemon's");

        Assert.IsType<Push.TracksCoanda>(await clones.PushAsync(target, parcelId, work, reviewed, None));

        await NotPushedAsync();
    }

    /// <summary>
    /// Asserts that a push expecting <paramref name="reviewed"/> pauses and pushes nothing, that the first
    /// recovery <see cref="Levers.ReviewedHeadMoved"/> names is the git command these arguments make, then
    /// runs it in the work path and asserts that the same push now sends <paramref name="reviewed"/>, with the
    /// parcel's branch checked out there and nothing changed in its worktree.
    /// </summary>
    private async Task RecoveredAndPushedAsync(string reviewed)
    {
        Assert.IsType<Push.Unexpected>(await clones.PushAsync(target, parcelId, work, reviewed, None));
        await NotPushedAsync();

        string[] recovery = ["checkout", "-B", Branch, reviewed];
        Assert.Contains($"git -C {work} {string.Join(' ', recovery)}", Levers.ReviewedHeadMoved("open-pr", work, Branch, reviewed, "review-diff"), StringComparison.Ordinal);
        await GitAsync(work, recovery);

        Assert.Equal(new Push.Pushed(reviewed), await clones.PushAsync(target, parcelId, work, reviewed, None));
        Assert.Equal(reviewed, await GitAsync(remote, "rev-parse", $"refs/heads/{Branch}"));
        Assert.Equal($"refs/heads/{Branch}", await GitAsync(work, "symbolic-ref", "HEAD"));
        Assert.Equal("", await GitAsync(work, "status", "--porcelain"));
    }

    /// <summary>Pushes the pusher's primary branch to the remote and fetches it into the clone's remote-tracking ref for it.</summary>
    private async Task PrimaryPushedAsync()
    {
        await GitAsync(pusher, "push", "--quiet", remote, $"HEAD:refs/heads/{Primary}");
        await GitAsync(clone, "fetch", "--quiet", Git.Remote, $"+refs/heads/{Primary}:refs/remotes/{Git.Remote}/{Primary}");
    }

    /// <summary>Cuts the parcel's branch from the clone's copy of the primary branch, checked out at the work path.</summary>
    private async Task BranchAsync() =>
        await GitAsync(clone, "worktree", "add", "--quiet", "-b", Branch, work, $"refs/remotes/{Git.Remote}/{Primary}");

    private async Task NotPushedAsync()
    {
        Assert.False((await TryGitAsync(remote, "rev-parse", "--verify", "--quiet", $"refs/heads/{Branch}")).Succeeded, "the remote holds no branch");
        Assert.False((await TryGitAsync(clone, "rev-parse", "--verify", "--quiet", ProjectClones.TrackingRefOf(Branch))).Succeeded, "no remote-tracking ref is set");
        Assert.False((await TryGitAsync(clone, "config", ProjectClones.PushedKeyOf(Branch))).Succeeded, "no pushed commit is recorded");
    }

    /// <summary>Writes <paramref name="path"/> in the working tree at <paramref name="directory"/>, commits it, and returns the commit.</summary>
    private static async Task<string> CommitAsync(string directory, string path, string content)
    {
        string file = Path.Combine(directory, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file) ?? directory);
        await File.WriteAllTextAsync(file, content, None);
        await GitAsync(directory, "add", "--force", "--", path);
        await GitAsync(directory, "-c", "commit.gpgsign=false", "commit", "--quiet", "-m", $"Add {path}");
        return await GitAsync(directory, "rev-parse", "HEAD");
    }

    /// <summary>Runs git in <paramref name="directory"/> and returns its trimmed output; a failure fails the test.</summary>
    private static async Task<string> GitAsync(string directory, params string[] arguments)
    {
        CommandResult result = await TryGitAsync(directory, arguments);
        Assert.True(result.Succeeded, $"git {string.Join(' ', arguments)} exited with code {result.ExitCode}: {result.StandardError}");
        return result.StandardOutput.Trim();
    }

    private static Task<CommandResult> TryGitAsync(string directory, params string[] arguments) =>
        Runner.RunAsync(new CommandLine("git", arguments, directory, Variables) { Limit = Git.Limit }, None);
}
