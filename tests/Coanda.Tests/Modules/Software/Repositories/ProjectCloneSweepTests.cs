using Coanda.Core;
using Coanda.Modules.Software;
using Coanda.Modules.Software.Repositories;
using Coanda.Sdk.Commands;
using Coanda.Tests.Daemon;
using Coanda.Tests.Daemon.Commands;
using Microsoft.Extensions.Logging;

namespace Coanda.Tests.Modules.Software.Repositories;

/// <summary>
/// The software module's start sweep against the scripted command runner: it repairs every linked
/// worktree of every clone under the node home whose directory exists, all of a clone's repairs before
/// it looks inside or removes any of that clone's worktrees, and logs and passes over what it cannot do.
/// </summary>
public sealed class ProjectCloneSweepTests : IDisposable
{
    private static readonly CancellationToken None = CancellationToken.None;

    private readonly TemporaryHome temp = new();
    private readonly ScriptedCommandRunner runner = new();
    private readonly RecordingLogger log = new();

    public void Dispose() => temp.Dispose();

    [Fact]
    public async Task The_sweep_repairs_every_linked_worktree_whose_directory_exists_in_every_clone_and_none_whose_directory_is_gone()
    {
        string alpha = MakeClone("alpha", "repo");
        string alphaTwo = MakeClone("alpha", "two");
        string beta = MakeClone("beta", "repo");
        string partial = MakeClone("alpha", ".repo.partial");
        string paused = WorktreeDirectory("alpha", Ids.New());
        string byHand = Directory.CreateDirectory(Path.Combine(temp.Home.Path, "someones-own")).FullName;
        string gone = temp.Home.FlowRunWorkPath("alpha", Ids.New());
        string other = WorktreeDirectory("beta", Ids.New());
        string inPartial = WorktreeDirectory("alpha", Ids.New());
        runner.AddWorktree(alpha, paused, "coanda/aaaa1111", ScriptedCommandRunner.PrimaryHead);
        runner.AddWorktree(alpha, byHand, "mine", ScriptedCommandRunner.PrimaryHead);
        runner.AddWorktree(alpha, gone, "coanda/bbbb2222", ScriptedCommandRunner.PrimaryHead, "prunable gitdir file points to non-existent location");
        runner.AddWorktree(beta, other, "coanda/cccc3333", ScriptedCommandRunner.PrimaryHead);
        runner.AddWorktree(partial, inPartial, "coanda/dddd4444", ScriptedCommandRunner.PrimaryHead);

        await SweepAsync(NoFlowRunEnded);

        Assert.Equal(
            [
                $"--git-dir={alpha} worktree list --porcelain",
                $"--git-dir={alpha} worktree repair {paused}",
                $"--git-dir={alpha} worktree repair {byHand}",
                $"--git-dir={alphaTwo} worktree list --porcelain",
                $"--git-dir={beta} worktree list --porcelain",
                $"--git-dir={beta} worktree repair {other}",
            ],
            runner.Commands.Where(c => c.IsGit("worktree")).Select(c => string.Join(' ', c.Arguments)));
        Assert.DoesNotContain(log.Entries, e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task Every_repair_of_a_clone_runs_before_any_status_or_removal_in_its_worktrees()
    {
        string clone = MakeClone("alpha", "repo");
        Guid endedId = Ids.New();
        string ended = WorktreeDirectory("alpha", endedId);
        string paused = WorktreeDirectory("alpha", Ids.New());
        runner.AddWorktree(clone, ended, "coanda/aaaa1111", ScriptedCommandRunner.PrimaryHead);
        runner.AddWorktree(clone, paused, "coanda/bbbb2222", ScriptedCommandRunner.PrimaryHead);

        await SweepAsync((_, flowRunId, _) => Task.FromResult<string?>(flowRunId == endedId ? ended : null));

        IReadOnlyList<string> calls = [.. runner.Commands.Where(c => c.Program == "git").Select(Describe)];
        Assert.Equal(
            [
                $"{clone}: worktree list --porcelain",
                $"{clone}: worktree repair {ended}",
                $"{clone}: worktree repair {paused}",
                $"{ended}: status --porcelain --untracked-files=all",
                $"{clone}: worktree remove --force --force {ended}",
            ],
            calls.Where(c => c.Contains(": worktree ", StringComparison.Ordinal) || c.Contains(": status ", StringComparison.Ordinal)));
        Assert.Equal([paused], runner.Worktrees(clone));
    }

    [Fact]
    public async Task A_listing_that_fails_is_logged_naming_its_clone_and_the_sweep_goes_on_to_the_next_clone()
    {
        string alpha = MakeClone("alpha", "repo");
        string beta = MakeClone("beta", "repo");
        string other = WorktreeDirectory("beta", Ids.New());
        runner.AddWorktree(beta, other, "coanda/aaaa1111", ScriptedCommandRunner.PrimaryHead);
        runner.On(c => c.IsGit("worktree", "list") && c.GitDirectory() == alpha, ScriptedCommandRunner.Fails(128, "fatal: unable to read worktrees"));

        await SweepAsync(NoFlowRunEnded);

        Assert.Contains(
            log.Entries,
            e => e.Level == LogLevel.Error
                && e.Message.Contains($"The worktrees of the clone at {alpha} could not be listed", StringComparison.Ordinal)
                && e.Message.Contains("the next start tries again", StringComparison.Ordinal)
                && e.Message.Contains("unable to read worktrees", StringComparison.Ordinal));
        Assert.Contains($"worktree repair {other}", runner.GitCalls);
    }

    [Fact]
    public async Task A_repair_that_fails_is_logged_naming_its_worktree_and_clone_and_the_sweep_goes_on_to_the_next_worktree_and_its_removals()
    {
        string clone = MakeClone("alpha", "repo");
        string first = WorktreeDirectory("alpha", Ids.New());
        Guid endedId = Ids.New();
        string ended = WorktreeDirectory("alpha", endedId);
        runner.AddWorktree(clone, first, "coanda/aaaa1111", ScriptedCommandRunner.PrimaryHead);
        runner.AddWorktree(clone, ended, "coanda/bbbb2222", ScriptedCommandRunner.PrimaryHead);
        runner.On(c => c.IsGit("worktree", "repair") && c.Arguments[^1] == first, ScriptedCommandRunner.Fails(128, "fatal: not a valid path"));

        await SweepAsync((_, flowRunId, _) => Task.FromResult<string?>(flowRunId == endedId ? ended : null));

        Assert.Contains(
            log.Entries,
            e => e.Level == LogLevel.Error
                && e.Message.Contains($"The worktree at {first} could not be repaired from its clone at {clone}", StringComparison.Ordinal)
                && e.Message.Contains("the next start tries again", StringComparison.Ordinal)
                && e.Message.Contains("not a valid path", StringComparison.Ordinal));
        Assert.Contains($"worktree repair {ended}", runner.GitCalls);
        Assert.Equal([first], runner.Worktrees(clone));
    }

    [Fact]
    public async Task An_ended_flow_runs_worktree_whose_filter_settings_cannot_be_read_is_removed_with_its_changes_logged_as_unlisted()
    {
        string clone = MakeClone("alpha", "repo");
        Guid endedId = Ids.New();
        string ended = WorktreeDirectory("alpha", endedId);
        runner.AddWorktree(clone, ended, "coanda/aaaa1111", ScriptedCommandRunner.PrimaryHead);
        runner.On(c => c.IsGit("config") && c.WorkingDirectory == ended, ScriptedCommandRunner.Fails(128, "fatal: bad config line 1"));

        await SweepAsync((_, flowRunId, _) => Task.FromResult<string?>(flowRunId == endedId ? ended : null));

        Assert.Contains(
            log.Entries,
            e => e.Level == LogLevel.Warning
                && e.Message.Contains($"The uncommitted changes in the worktree of flow run {ShortId.Of(endedId)} at {ended} could not be listed", StringComparison.Ordinal)
                && e.Message.Contains("filter settings could not be read", StringComparison.Ordinal)
                && e.Message.Contains("bad config line 1", StringComparison.Ordinal));
        Assert.DoesNotContain(runner.Commands, c => c.IsGit("status"));
        Assert.Empty(runner.Worktrees(clone));
    }

    [Fact]
    public async Task The_status_before_a_removal_runs_with_no_hook_or_file_monitor()
    {
        string clone = MakeClone("alpha", "repo");
        Guid endedId = Ids.New();
        string ended = WorktreeDirectory("alpha", endedId);
        runner.AddWorktree(clone, ended, "coanda/aaaa1111", ScriptedCommandRunner.PrimaryHead);

        await SweepAsync((_, flowRunId, _) => Task.FromResult<string?>(flowRunId == endedId ? ended : null));

        CommandLine status = Assert.Single(runner.Commands, c => c.IsGit("status"));
        IReadOnlyDictionary<string, string> settings = Settings(status);
        Assert.Equal(Path.Combine(clone, "HEAD", "hooks"), settings["core.hooksPath"]);
        Assert.Equal("false", settings["core.fsmonitor"]);
        Assert.Equal("false", settings["hook.post-index-change.enabled"]);
    }

    /// <summary>The settings a command gives git through <c>GIT_CONFIG_COUNT</c>, by key.</summary>
    private static IReadOnlyDictionary<string, string> Settings(CommandLine command)
    {
        int count = command.Environment.TryGetValue("GIT_CONFIG_COUNT", out string? given) ? int.Parse(given, System.Globalization.CultureInfo.InvariantCulture) : 0;
        return Enumerable.Range(0, count).ToDictionary(
            i => command.Environment[$"GIT_CONFIG_KEY_{i}"],
            i => command.Environment[$"GIT_CONFIG_VALUE_{i}"],
            StringComparer.Ordinal);
    }

    [Fact]
    public async Task The_sweep_removes_each_repos_checkout_directly_under_an_ended_flow_runs_work_path_and_no_worktree_elsewhere()
    {
        string api = MakeClone("multi", "api");
        string web = MakeClone("multi", "web");
        Guid endedId = Ids.New();
        string ended = WorktreeDirectory("multi", endedId);
        string apiFolder = Directory.CreateDirectory(Path.Combine(ended, "api")).FullName;
        string webFolder = Directory.CreateDirectory(Path.Combine(ended, "web")).FullName;
        string parent = Path.GetDirectoryName(ended) ?? throw new InvalidOperationException("The work path has no parent.");
        string sibling = WorktreeDirectory("multi", Ids.New());
        string twoBelow = Directory.CreateDirectory(Path.Combine(apiFolder, "nested")).FullName;
        Guid liveId = Ids.New();
        string liveFolder = Directory.CreateDirectory(Path.Combine(WorktreeDirectory("multi", liveId), "web")).FullName;
        runner.AddWorktreeDetached(api, apiFolder, ScriptedCommandRunner.PrimaryHead);
        runner.AddWorktreeDetached(api, parent, ScriptedCommandRunner.PrimaryHead);
        runner.AddWorktreeDetached(api, sibling, ScriptedCommandRunner.PrimaryHead);
        runner.AddWorktreeDetached(web, webFolder, ScriptedCommandRunner.PrimaryHead);
        runner.AddWorktreeDetached(web, twoBelow, ScriptedCommandRunner.PrimaryHead);
        runner.AddWorktreeDetached(web, liveFolder, ScriptedCommandRunner.PrimaryHead);

        await SweepAsync((_, flowRunId, _) => Task.FromResult<string?>(flowRunId == endedId ? ended : null));

        Assert.Equal([parent, sibling], runner.Worktrees(api));
        Assert.Equal([twoBelow, liveFolder], runner.Worktrees(web));
        Assert.DoesNotContain(log.Entries, e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task A_clone_whose_listing_fails_does_not_keep_the_sweep_from_removing_the_other_clones_checkout_under_the_same_work_path()
    {
        string api = MakeClone("multi", "api");
        string web = MakeClone("multi", "web");
        Guid endedId = Ids.New();
        string ended = WorktreeDirectory("multi", endedId);
        string apiFolder = Directory.CreateDirectory(Path.Combine(ended, "api")).FullName;
        string webFolder = Directory.CreateDirectory(Path.Combine(ended, "web")).FullName;
        runner.AddWorktreeDetached(api, apiFolder, ScriptedCommandRunner.PrimaryHead);
        runner.AddWorktreeDetached(web, webFolder, ScriptedCommandRunner.PrimaryHead);
        runner.On(c => c.IsGit("worktree", "list") && c.GitDirectory() == api, ScriptedCommandRunner.Fails(128, "fatal: unable to read worktrees"));

        await SweepAsync((_, flowRunId, _) => Task.FromResult<string?>(flowRunId == endedId ? ended : null));

        Assert.Equal([apiFolder], runner.Worktrees(api));
        Assert.Empty(runner.Worktrees(web));
        Assert.Contains(log.Entries, e => e.Level == LogLevel.Error && e.Message.Contains($"The worktrees of the clone at {api} could not be listed", StringComparison.Ordinal));
    }

    private static Task<string?> NoFlowRunEnded(string project, Guid flowRunId, CancellationToken cancellationToken) =>
        Task.FromResult<string?>(null);

    private static string Describe(CommandLine command) =>
        $"{command.GitDirectory() ?? command.WorkingDirectory}: {string.Join(' ', command.GitArguments())}";

    private string MakeClone(string project, string repo) =>
        Directory.CreateDirectory(Path.Combine(temp.Home.Path, "projects", project, "repos", repo)).FullName;

    private string WorktreeDirectory(string project, Guid flowRunId) =>
        Directory.CreateDirectory(temp.Home.FlowRunWorkPath(project, flowRunId)).FullName;

    private async Task SweepAsync(Func<string, Guid, CancellationToken, Task<string?>> finalWorkPath)
    {
        using ILoggerFactory factory = LoggerFactory.Create(b => b.AddProvider(log));
        var clones = new ProjectClones(temp.Home.Path, runner, factory.CreateLogger<ProjectClones>());
        await clones.SweepAsync(finalWorkPath, None);
    }
}
