using Coanda.Sdk.Commands;
using Coanda.Sdk.Repositories;
using Coanda.Tests.Daemon;

namespace Coanda.Tests.Sdk.Repositories;

/// <summary>
/// <see cref="Git.Environment"/> against real git, in repositories made under a scratch directory: a gc that is due
/// writes no commit-graph warning, a commit-graph file that <c>GIT_TEST_COMMIT_GRAPH=1</c> would have git read is
/// not read, and a graft file draws no deprecation hint. The gc test and the graft test each run a control with one
/// setting left out, so each fails if that setting is dropped or if git stops doing what the setting is there for.
/// The commit-graph test's control gives <c>GIT_TEST_COMMIT_GRAPH=1</c> in place of the shipped <c>0</c>, so that
/// test fails if a <c>1</c> stops making git read a commit-graph, or if <c>core.commitGraph=false</c> is dropped;
/// it does not fail if the shipped <c>0</c> is dropped, because git reads no value as it reads <c>0</c>.
/// <see cref="GitEnvironmentTests"/> and the per-command checks fail in that case, and
/// <c>ProcessCommandRunnerTests</c> shows that a command's value is written over the one the process holds. No test
/// changes the test process's own environment; every variable is given to the command alone.
/// </summary>
public sealed class GitSettingsRealGitTests : IDisposable
{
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

    private readonly string scratch = Path.Combine(Path.GetTempPath(), "coanda-git-settings-tests", Guid.NewGuid().ToString("N"));
    private readonly string work;

    public GitSettingsRealGitTests()
    {
        work = Path.Combine(scratch, "work");
        Directory.CreateDirectory(work);
    }

    public void Dispose() => TemporaryHome.Remove(scratch);

    [Fact]
    public async Task A_due_automatic_gc_writes_nothing_to_standard_error_and_leaves_one_pack()
    {
        await InitAsync();
        string guarded = await BareCloneAsync("guarded");
        string control = await BareCloneAsync("control");
        for (int i = 1; i <= 3; i++)
        {
            await CommitAsync($"file{i}.txt", $"line {i}");
            await FetchIntoPackAsync(guarded);
            await FetchIntoPackAsync(control);
        }

        await MakeDueAsync(guarded);
        await MakeDueAsync(control);

        // with every shipped guard but gc.writeCommitGraph, git warns that it writes no commit-graph
        CommandResult warned = await AutomaticGcAsync(RealGit.EnvironmentWithout("gc.writeCommitGraph"), control);
        Assert.True(warned.Succeeded, warned.StandardError);
        Assert.Contains("attempting to write a commit-graph", warned.StandardError, StringComparison.Ordinal);

        CommandResult result = await AutomaticGcAsync(Git.Environment, guarded);

        Assert.True(result.Succeeded, result.StandardError);
        Assert.Equal(string.Empty, result.StandardError);
        Assert.Single(Packs(guarded));
    }

    [Fact]
    public async Task A_commit_graph_naming_a_forged_first_parent_moves_the_merge_base_only_when_GIT_TEST_COMMIT_GRAPH_is_1()
    {
        await InitAsync();
        string older = await CommitAsync("base.txt", "the base line");
        string cut = await CommitAsync("between.txt", "the line between");
        string head = await CommitAsync("feature.txt", "the feature line");

        // the commit-graph's entry for the head names the older commit as its first parent
        await GitAsync(RealGit.EnvironmentWithout("core.commitGraph"), work, "commit-graph", "write", "--reachable");
        RealGit.ForgeFirstParent(Path.Combine(work, ".git", "objects", "info", "commit-graph"), head, older);

        // GIT_TEST_COMMIT_GRAPH=1 makes git read the commit-graph despite core.commitGraph=false
        var testing = new Dictionary<string, string>(Git.Environment) { ["GIT_TEST_COMMIT_GRAPH"] = "1" };
        Assert.Equal(older, await GitAsync(testing, work, "merge-base", head, cut));

        Assert.Equal(cut, await GitAsync(Git.Environment, work, "merge-base", head, cut));
    }

    [Fact]
    public async Task A_merge_base_in_a_clone_holding_a_graft_file_writes_nothing_to_standard_error()
    {
        await InitAsync();
        string older = await CommitAsync("base.txt", "the base line");
        string cut = await CommitAsync("between.txt", "the line between");
        string head = await CommitAsync("feature.txt", "the feature line");
        string grafts = Path.Combine(work, ".git", "info", "grafts");
        Directory.CreateDirectory(Path.GetDirectoryName(grafts) ?? work);
        await File.WriteAllTextAsync(grafts, $"{head} {older}\n", None);

        // with every shipped guard but advice.graftFileDeprecated, git prints its deprecation hint
        CommandResult hinted = await TryGitAsync(RealGit.EnvironmentWithout("advice.graftFileDeprecated"), work, "merge-base", head, cut);
        Assert.True(hinted.Succeeded, hinted.StandardError);
        Assert.Contains("grafts is deprecated", hinted.StandardError, StringComparison.Ordinal);

        CommandResult result = await TryGitAsync(Git.Environment, work, "merge-base", head, cut);

        Assert.True(result.Succeeded, result.StandardError);
        Assert.Equal(cut, result.StandardOutput.Trim());
        Assert.Equal(string.Empty, result.StandardError);
    }

    private async Task InitAsync()
    {
        await GitAsync(Variables, work, "init", "--quiet");
        await GitAsync(Variables, work, "config", "commit.gpgsign", "false");
    }

    /// <summary>Writes <paramref name="content"/> as <paramref name="file"/> in the working repository, commits it, and returns the commit.</summary>
    private async Task<string> CommitAsync(string file, string content)
    {
        await File.WriteAllTextAsync(Path.Combine(work, file), content + "\n", None);
        await GitAsync(Variables, work, "add", "--", file);
        await GitAsync(Variables, work, "commit", "--quiet", "-m", $"Add {file}");
        return await GitAsync(Variables, work, "rev-parse", "HEAD");
    }

    private async Task<string> BareCloneAsync(string name)
    {
        string clone = Path.Combine(scratch, $"{name}.git");
        Directory.CreateDirectory(clone);
        await GitAsync(Variables, clone, "init", "--bare", "--quiet");
        return clone;
    }

    /// <summary>
    /// Fetches the working repository's head into <paramref name="clone"/> as one new pack, with no automatic gc or
    /// maintenance after it, which would fold the packs together before the test makes the clone due.
    /// </summary>
    private async Task FetchIntoPackAsync(string clone) =>
        await GitAsync(Variables, clone, "-c", "fetch.unpackLimit=1", "-c", "gc.auto=0", "-c", "maintenance.auto=false", "fetch", "--quiet", work, "HEAD:refs/heads/main");

    /// <summary>
    /// Sets an automatic gc's pack limit below the three packs <paramref name="clone"/> holds, so an automatic gc is due;
    /// <c>gc.auto</c> stays above zero, which would turn the pack limit off as well.
    /// </summary>
    private static async Task MakeDueAsync(string clone)
    {
        Assert.Equal(3, Packs(clone).Length);
        await GitAsync(Variables, clone, "config", "gc.autoPackLimit", "2");
    }

    /// <summary>Runs a due automatic gc in the foreground, so what it writes to standard error is what a detached one writes into <c>gc.log</c>.</summary>
    private static Task<CommandResult> AutomaticGcAsync(IReadOnlyDictionary<string, string> variables, string clone) =>
        TryGitAsync(variables, clone, "-c", "gc.autoDetach=false", "gc", "--auto", "--quiet");

    private static string[] Packs(string clone) => Directory.GetFiles(Path.Combine(clone, "objects", "pack"), "*.pack");

    /// <summary>Runs git in <paramref name="directory"/> with exactly <paramref name="variables"/> and returns its trimmed output; a failure fails the test.</summary>
    private static async Task<string> GitAsync(IReadOnlyDictionary<string, string> variables, string directory, params string[] arguments)
    {
        CommandResult result = await TryGitAsync(variables, directory, arguments);
        Assert.True(result.Succeeded, $"git {string.Join(' ', arguments)} exited with code {result.ExitCode}: {result.StandardError}");
        return result.StandardOutput.Trim();
    }

    private static Task<CommandResult> TryGitAsync(IReadOnlyDictionary<string, string> variables, string directory, params string[] arguments) =>
        Runner.RunAsync(new CommandLine("git", arguments, directory, variables) { Limit = Git.Limit }, None);
}
