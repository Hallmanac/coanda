using System.Text.Json;
using Coanda.Core;
using Coanda.Core.Parcels;
using Coanda.Core.Projects;
using Coanda.Core.Projects.Events;
using Coanda.Core.Registry;
using Coanda.Core.Types;
using Coanda.Daemon.FlowRuns;
using Coanda.Daemon.SystemSteps;
using Coanda.Modules.Software;
using Coanda.Modules.Software.Repositories;
using Coanda.Sdk.Commands;
using Coanda.Sdk.Repositories;
using Coanda.Tests.Core;
using Coanda.Tests.Daemon;
using Coanda.Tests.Daemon.Commands;
using Coanda.Tests.Daemon.FlowRuns;
using Fisher;

namespace Coanda.Tests.Modules.Software.Steps;

/// <summary>
/// The read-only checkout step against the scripted command runner's model of the node's clone. A
/// dispatch whose answer is a pause runs for a flow run sitting in a checkout step, on a parcel of its
/// own, so the reason and the lever name that step.
/// </summary>
public sealed class CheckoutStepTests : IAsyncLifetime
{
    private const string Project = SoftwareNode.Project;
    private const string Head = ScriptedCommandRunner.PrimaryHead;

    /// <summary>The commit a later fetch of the primary branch brings, once the remote's branch has moved on from <see cref="Head"/>.</summary>
    private const string Fetched = "fedcba9876543210fedcba9876543210fedcba98";
    private static readonly CancellationToken None = CancellationToken.None;

    private readonly ScriptedCommandRunner runner = new();
    private SoftwareNode node = null!;

    private string Clone => node.Home.ProjectClonePath(Project);

    private static string Primary => RegisteredProjects.Branch;

    public async Task InitializeAsync() => node = await SoftwareNode.StartAsync(runner);

    public async Task DisposeAsync() => await node.DisposeAsync();

    [Fact]
    public async Task A_first_run_fetches_the_primary_branch_by_an_explicit_refspec_and_adds_a_detached_worktree_at_its_commit_with_no_branch()
    {
        Guid flowRunId = await AtCheckoutAsync();
        string workPath = node.Home.FlowRunWorkPath(Project, flowRunId);
        int before = runner.Commands.Count;

        JsonElement result = Done(await DispatchAsync(flowRunId));

        Assert.Equal(Head, result.GetProperty("head").GetString());
        Assert.False(result.TryGetProperty("branch", out _));
        Assert.Equal(
            [
                "rev-parse --is-bare-repository",
                "worktree list --porcelain",
                $"fetch --no-tags --quiet origin +refs/heads/{Primary}:refs/remotes/origin/{Primary}",
                $"rev-parse --verify --quiet refs/remotes/origin/{Primary}^{{commit}}",
                $"ls-tree -z --name-only {Head}",
                $"worktree add --quiet --detach --no-checkout --lock --reason {ProjectClones.PopulatingReason} {workPath} {Head}",
                @"config -z --name-only --get-regexp ^filter\.",
                $"read-tree --reset -u --no-recurse-submodules {Head}",
                $"worktree unlock {workPath}",
            ],
            runner.GitCalls.Skip(before));
        // the clone's commands name it, and the two run in the worktree run there
        Assert.All(runner.Commands.Skip(before), c => Assert.True(c.GitDirectory() == Clone || c.WorkingDirectory == workPath));
        Assert.Equal([workPath], runner.Worktrees(Clone));
        Assert.Null(runner.CheckedOut(Clone, workPath));
        Assert.Contains(ProjectClones.ExcludeLine, File.ReadAllLines(Path.Combine(Clone, "info", "exclude")));
    }

    [Fact]
    public async Task Every_command_runs_with_the_clones_hooks_path_pointed_where_no_hook_can_be_every_hook_event_off_and_the_fsmonitor_off()
    {
        Done(await DispatchAsync(await AtCheckoutAsync()));

        string noHooks = Path.Combine(Clone, "HEAD", "hooks");
        Assert.All(runner.Commands, c =>
        {
            Assert.Equal("0", c.Environment["GIT_TERMINAL_PROMPT"]);
            Assert.Equal("C", c.Environment["LC_ALL"]);
            IReadOnlyDictionary<string, string> settings = Settings(c);

            // every command, whatever it reads, reads commits with replacement objects, grafts, and the commit-graph off
            Assert.Equal("1", c.Environment["GIT_NO_REPLACE_OBJECTS"]);
            Assert.Equal("false", settings["core.useReplaceRefs"]);
            Assert.Equal("/dev/null", c.Environment["GIT_GRAFT_FILE"]);
            Assert.Equal("false", settings["core.commitGraph"]);
            Assert.Equal("false", settings["gc.writeCommitGraph"]);
            Assert.Equal("false", settings["fetch.writeCommitGraph"]);
            Assert.Equal("0", c.Environment["GIT_TEST_COMMIT_GRAPH"]);
            if (c.IsGit("rev-parse", "--is-bare-repository") || c.IsGit("worktree", "list") || c.IsGit("ls-tree") || c.IsGit("rev-parse", "--verify"))
            {
                // a command that reads and writes nothing runs no hook
                return;
            }

            Assert.Equal(noHooks, settings["core.hooksPath"]);
            Assert.All(new[] { "reference-transaction", "post-checkout", "post-index-change", "pre-auto-gc" }, e => Assert.Equal("false", settings[$"hook.{e}.enabled"]));
            Assert.Equal("false", settings["core.fsmonitor"]);
        });
    }

    [Fact]
    public async Task Writing_the_files_gives_every_configured_filter_driver_empty_commands_and_makes_none_required()
    {
        runner.On(c => c.IsGit("config", "-z"), ScriptedCommandRunner.Ok("filter.lfs.process\0filter.lfs.required\0filter.lfs.smudge\0filter.a.b.clean\0"));

        Done(await DispatchAsync(await AtCheckoutAsync()));

        CommandLine readTree = Assert.Single(runner.Commands, c => c.IsGit("read-tree"));
        IReadOnlyDictionary<string, string> settings = Settings(readTree);
        foreach (string driver in new[] { "lfs", "a.b" })
        {
            Assert.Equal(
                [string.Empty, string.Empty, string.Empty, "false"],
                new[] { "clean", "smudge", "process", "required" }.Select(v => settings[$"filter.{driver}.{v}"]));
        }

        Assert.Equal(Path.Combine(Clone, "HEAD", "hooks"), settings["core.hooksPath"]);
        // the add, which writes no file, runs before the drivers are read
        Assert.DoesNotContain("filter.lfs.smudge", Settings(Assert.Single(runner.Commands, c => c.IsGit("worktree", "add"))).Keys);
    }

    [Fact]
    public async Task A_listing_of_filter_drivers_that_fails_throws_quoting_git_and_writes_no_file()
    {
        runner.On(c => c.IsGit("config", "-z"), ScriptedCommandRunner.Fails(3, "error: bad config line 7 in file .git/config\n"));
        Guid flowRunId = await AtCheckoutAsync();

        GitCommandException failed = await Assert.ThrowsAsync<GitCommandException>(() => DispatchAsync(flowRunId));

        Assert.Contains("bad config line 7", failed.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(runner.GitCalls, c => c.StartsWith("read-tree", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_repeat_run_on_a_work_path_that_holds_the_checkout_answers_its_commit_without_fetching_so_an_unreachable_remote_does_not_pause_it()
    {
        Guid flowRunId = await AtCheckoutAsync();
        Done(await DispatchAsync(flowRunId));
        runner.On(c => c.IsGit("fetch"), ScriptedCommandRunner.Fails(128, "fatal: unable to access 'https://example.com/repo.git/': Could not resolve host\n"));
        int before = runner.Commands.Count;

        JsonElement again = Done(await DispatchAsync(flowRunId));

        Assert.Equal(Head, again.GetProperty("head").GetString());
        Assert.Equal(["rev-parse --is-bare-repository", "worktree list --porcelain"], runner.GitCalls.Skip(before));
    }

    [Theory]
    [InlineData("locked initializing")]
    [InlineData("prunable gitdir file points to non-existent location")]
    [InlineData($"locked {ProjectClones.PopulatingReason}")]
    public async Task A_work_path_holding_an_entry_an_interrupted_checkout_left_has_it_removed_and_the_checkout_made_as_on_a_first_run(string state)
    {
        Guid flowRunId = await AtCheckoutAsync();
        string workPath = node.Home.FlowRunWorkPath(Project, flowRunId);
        runner.AddWorktreeDetached(Clone, workPath, Head, state);
        int before = runner.Commands.Count;

        Assert.Equal(Head, Done(await DispatchAsync(flowRunId)).GetProperty("head").GetString());

        List<string> calls = [.. runner.GitCalls.Skip(before)];
        int removed = calls.FindIndex(c => c == $"worktree remove --force --force {workPath}" || c == "worktree prune");
        int fetched = calls.FindIndex(c => c.StartsWith("fetch ", StringComparison.Ordinal));
        int added = calls.FindIndex(c => c.StartsWith("worktree add", StringComparison.Ordinal));
        Assert.True(removed >= 0 && removed < fetched && fetched < added, string.Join("\n", calls));
        Assert.Equal([workPath], runner.Worktrees(Clone));
        Assert.Contains($"worktree unlock {workPath}", calls);
    }

    [Fact]
    public async Task A_work_path_holding_a_worktree_on_a_branch_pauses_and_is_left_as_it_is()
    {
        Guid flowRunId = await AtCheckoutAsync();
        string workPath = node.Home.FlowRunWorkPath(Project, flowRunId);
        runner.AddWorktree(Clone, workPath, "coanda/abcdef12", Head);
        int before = runner.Commands.Count;

        SystemStepAnswer.Paused paused = Paused(await DispatchAsync(flowRunId));

        Assert.StartsWith("Step 'checkout' made no checkout:", paused.Reason, StringComparison.Ordinal);
        Assert.Contains("on refs/heads/coanda/abcdef12", paused.Reason, StringComparison.Ordinal);
        Assert.Equal(["rev-parse --is-bare-repository", "worktree list --porcelain"], runner.GitCalls.Skip(before));
        Assert.Equal("coanda/abcdef12", runner.CheckedOut(Clone, workPath));
    }

    [Fact]
    public async Task A_fetch_that_fails_pauses_with_the_perform_again_lever_quoting_git_without_user_information_and_makes_no_worktree()
    {
        runner.On(c => c.IsGit("fetch"), ScriptedCommandRunner.Fails(128, "fatal: unable to access 'https://someone:s3cret@example.com/repo.git/': Could not resolve host: example.com\n"));
        Guid flowRunId = await AtCheckoutAsync();

        SystemStepAnswer.Paused paused = Paused(await DispatchAsync(flowRunId));

        Assert.StartsWith($"Step 'checkout' made no checkout: Primary branch {Primary} could not be fetched", paused.Reason, StringComparison.Ordinal);
        Assert.Contains("Could not resolve host: example.com", paused.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cret", paused.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("someone", paused.Reason, StringComparison.Ordinal);
        Assert.Equal(FlowRunLevers.PerformAgain("checkout"), paused.Lever);
        Assert.DoesNotContain(runner.GitCalls, c => c.StartsWith("worktree add", StringComparison.Ordinal));
        Assert.Empty(runner.Worktrees(Clone));
    }

    [Theory]
    [InlineData(".coanda")]
    [InlineData(".Coanda")]
    public async Task A_primary_branch_commit_that_tracks_coanda_in_any_letter_case_pauses_naming_the_paths_and_makes_no_worktree(string name)
    {
        runner.On(c => c.IsGit("ls-tree", "-z"), ScriptedCommandRunner.Ok($"README.md\0{name}\0src\0"));
        runner.On(c => c.IsGit("ls-tree", "-r"), ScriptedCommandRunner.Ok($"{name}/task.md\0{name}/notes/a.md\0"));

        SystemStepAnswer.Paused paused = Paused(await DispatchAsync(await AtCheckoutAsync()));

        Assert.Contains($"{name}/task.md, {name}/notes/a.md", paused.Reason, StringComparison.Ordinal);
        Assert.Contains($"Commit {Head} of primary branch {Primary} tracks .coanda", paused.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain(runner.GitCalls, c => c.StartsWith("worktree add", StringComparison.Ordinal));
        Assert.Empty(runner.Worktrees(Clone));
    }

    [Fact]
    public async Task The_step_creates_no_branch_and_writes_no_configuration_in_the_clone()
    {
        Done(await DispatchAsync(await AtCheckoutAsync()));

        Assert.DoesNotContain(runner.GitCalls, c =>
            c.StartsWith("branch", StringComparison.Ordinal)
            || c.StartsWith("update-ref refs/heads/", StringComparison.Ordinal)
            || (c.StartsWith("config ", StringComparison.Ordinal) && !c.StartsWith("config -z --name-only --get-regexp", StringComparison.Ordinal)));
    }

    // A project with two or more repos checks each out into a folder of its own (SeveralRepoCheckoutTests).
    [Theory]
    [InlineData(0)]
    public async Task A_parcel_whose_type_declares_no_repos_field_in_a_project_with_no_repos_answers_done_with_no_checkout(int repos)
    {
        const string other = "other";
        IReadOnlyList<ProjectRepo> held = [.. Enumerable.Range(1, repos).Select(i => new ProjectRepo($"r{i}", $"https://github.com/example/r{i}.git"))];
        var registered = new ProjectRegistered(Ids.New(), other, held, Principal.LocalOwner.Id, DateTimeOffset.UtcNow);
        Coanda.Core.Projects.Project project = Coanda.Core.Projects.Project.Create(registered);
        ProjectModulesSet on = ProjectDecider.SetModules(other, project, [SoftwareSteps.Module], Principal.LocalOwner.Id, registered.RegisteredAt);
        await using (IDocumentSession session = node.Store.LightweightSession(other))
        {
            session.Events.StartStream<Coanda.Core.Projects.Project>(registered.ProjectId, registered, on);
            await session.SaveChangesAsync(None);
        }

        await Publishing.FlowAsync(node.Daemon, other, SoftwareNode.Steps);
        // without the refine binding, so the task's creation starts no refine flow run beside the one this test holds
        ParcelType unowned = PreviousTypes.UnownedTaskBeforeRefineBinding;
        await Publishing.TypeAsync(node.Daemon, other, unowned);
        Parcel parcel = await node.TaskAsync("Names no repo", other);
        Assert.Equal(unowned.Hash, parcel.TypeHash);
        (Guid flowRunId, Guid dispatchId) = await node.HeldAsync(parcel.Id, "checkout", other);
        runner.ForgetCommands();

        JsonElement result = Done(await node.DispatchAsync(SoftwareSteps.Checkout, parcel.Id, flowRunId, dispatchId, other));

        Assert.False(result.TryGetProperty("head", out _));
        Assert.Equal($"project 'other' has {repos} repos, and the parcel's type version declares no 'repos' field to name one", result.GetProperty("reason").GetString());
        Assert.Empty(runner.Commands);
    }

    [Fact]
    public async Task A_parcel_whose_type_declares_no_repos_field_in_a_project_with_one_repo_is_checked_out()
    {
        // without the refine binding, so the task's creation starts no refine flow run beside the one this test holds
        ParcelType unowned = PreviousTypes.UnownedTaskBeforeRefineBinding;
        await Publishing.TypeAsync(node.Daemon, Project, unowned);
        Parcel parcel = await node.TaskAsync("From before the field");
        Assert.Equal(unowned.Hash, parcel.TypeHash);
        Guid flowRunId = (await node.HeldAsync(parcel.Id, "checkout")).FlowRunId;
        parcelIds[flowRunId] = parcel.Id;

        Assert.Equal(Head, Done(await DispatchAsync(flowRunId)).GetProperty("head").GetString());
    }

    [Fact]
    public async Task A_later_visit_fetches_the_primary_branch_and_makes_the_checkout_standing_at_the_work_path_again_at_the_fetched_commit()
    {
        Guid flowRunId = await CheckedOutThenMovedAsync();
        string workPath = node.Home.FlowRunWorkPath(Project, flowRunId);
        int before = runner.Commands.Count;

        JsonElement result = Done(await DispatchAsync(flowRunId, visit: 2));

        Assert.Equal(Fetched, result.GetProperty("head").GetString());
        Assert.Equal(
            [
                "rev-parse --is-bare-repository",
                "worktree list --porcelain",
                $"fetch --no-tags --quiet origin +refs/heads/{Primary}:refs/remotes/origin/{Primary}",
                $"rev-parse --verify --quiet refs/remotes/origin/{Primary}^{{commit}}",
                $"ls-tree -z --name-only {Fetched}",
                $"worktree remove --force --force {workPath}",
                $"worktree add --quiet --detach --no-checkout --lock --reason {ProjectClones.PopulatingReason} {workPath} {Fetched}",
                @"config -z --name-only --get-regexp ^filter\.",
                $"read-tree --reset -u --no-recurse-submodules {Fetched}",
                $"worktree unlock {workPath}",
            ],
            runner.GitCalls.Skip(before));
        Assert.Equal([workPath], runner.Worktrees(Clone));
        Assert.Null(runner.CheckedOut(Clone, workPath));
    }

    [Fact]
    public async Task Every_performance_of_a_later_visit_fetches_so_none_answers_the_checkout_standing_at_the_work_path_without_fetching()
    {
        Guid flowRunId = await CheckedOutThenMovedAsync();
        Guid dispatchId = Ids.New();
        Assert.Equal(Fetched, Done(await DispatchAsync(flowRunId, visit: 2, dispatchId)).GetProperty("head").GetString());
        runner.On(c => c.IsGit("fetch"), ScriptedCommandRunner.Fails(128, "fatal: unable to access 'https://example.com/repo.git/': Could not resolve host\n"));
        int before = runner.Commands.Count;

        // the same visit performed again fetches, and its failing fetch pauses rather than answering the checkout made
        SystemStepAnswer.Paused paused = Paused(await DispatchAsync(flowRunId, visit: 2, dispatchId));

        Assert.StartsWith($"Step 'checkout' made no checkout: Primary branch {Primary} could not be fetched", paused.Reason, StringComparison.Ordinal);
        Assert.Equal(FlowRunLevers.PerformAgain("checkout"), paused.Lever);
        Assert.Contains(runner.GitCalls.Skip(before), c => c.StartsWith("fetch ", StringComparison.Ordinal));
        Assert.DoesNotContain(runner.GitCalls.Skip(before), c => c.StartsWith("worktree remove", StringComparison.Ordinal) || c.StartsWith("worktree add", StringComparison.Ordinal) || c.StartsWith("read-tree", StringComparison.Ordinal));
        Assert.Equal([node.Home.FlowRunWorkPath(Project, flowRunId)], runner.Worktrees(Clone));
    }

    [Fact]
    public async Task A_later_visit_whose_fetch_fails_pauses_with_the_perform_again_lever_and_leaves_the_earlier_checkout_unanswered()
    {
        Guid flowRunId = await CheckedOutThenMovedAsync();
        runner.On(c => c.IsGit("fetch"), ScriptedCommandRunner.Fails(128, "fatal: unable to access 'https://someone:s3cret@example.com/repo.git/': Could not resolve host: example.com\n"));
        int before = runner.Commands.Count;

        SystemStepAnswer.Paused paused = Paused(await DispatchAsync(flowRunId, visit: 2));

        Assert.StartsWith($"Step 'checkout' made no checkout: Primary branch {Primary} could not be fetched", paused.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cret", paused.Reason, StringComparison.Ordinal);
        Assert.Equal(FlowRunLevers.PerformAgain("checkout"), paused.Lever);
        Assert.DoesNotContain(runner.GitCalls.Skip(before), c => c.StartsWith("worktree add", StringComparison.Ordinal) || c.StartsWith("read-tree", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(".coanda")]
    [InlineData(".COANDA")]
    public async Task A_later_visit_refuses_a_fetched_commit_that_tracks_coanda_in_any_letter_case_before_any_of_its_files_is_written(string name)
    {
        Guid flowRunId = await CheckedOutThenMovedAsync();
        runner.On(c => c.IsGit("ls-tree", "-z") && c.Arguments[^1] == Fetched, ScriptedCommandRunner.Ok($"README.md\0{name}\0"));
        runner.On(c => c.IsGit("ls-tree", "-r"), ScriptedCommandRunner.Ok($"{name}/task.md\0"));
        int before = runner.Commands.Count;

        SystemStepAnswer.Paused paused = Paused(await DispatchAsync(flowRunId, visit: 2));

        Assert.Contains($"Commit {Fetched} of primary branch {Primary} tracks .coanda", paused.Reason, StringComparison.Ordinal);
        Assert.Equal(FlowRunLevers.PerformAgain("checkout"), paused.Lever);
        Assert.DoesNotContain(runner.GitCalls.Skip(before), c =>
            c.StartsWith("worktree remove", StringComparison.Ordinal) || c.StartsWith("worktree add", StringComparison.Ordinal) || c.StartsWith("read-tree", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_later_visit_on_a_work_path_holding_a_worktree_on_a_branch_pauses_and_leaves_it_as_it_is()
    {
        Guid flowRunId = await AtCheckoutAsync();
        string workPath = node.Home.FlowRunWorkPath(Project, flowRunId);
        runner.AddWorktree(Clone, workPath, "coanda/abcdef12", Head);
        int before = runner.Commands.Count;

        SystemStepAnswer.Paused paused = Paused(await DispatchAsync(flowRunId, visit: 2));

        Assert.StartsWith("Step 'checkout' made no checkout:", paused.Reason, StringComparison.Ordinal);
        Assert.Contains("on refs/heads/coanda/abcdef12", paused.Reason, StringComparison.Ordinal);
        Assert.Equal(["rev-parse --is-bare-repository", "worktree list --porcelain"], runner.GitCalls.Skip(before));
        Assert.Equal("coanda/abcdef12", runner.CheckedOut(Clone, workPath));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("no repository")]
    public async Task A_later_visit_with_no_usable_clone_pauses_with_the_perform_again_lever_and_fetches_nothing(string state)
    {
        Guid flowRunId = await CheckedOutThenMovedAsync();
        switch (state)
        {
            case "missing":
                Directory.Move(Clone, Path.Combine(node.Home.Path, "away"));
                break;
            default:
                runner.On(c => c.IsGit("rev-parse", "--is-bare-repository"), ScriptedCommandRunner.Fails(128, "fatal: not a git repository\n"));
                break;
        }

        int before = runner.Commands.Count;

        SystemStepAnswer.Paused paused = Paused(await DispatchAsync(flowRunId, visit: 2));

        Assert.StartsWith("Step 'checkout' made no checkout:", paused.Reason, StringComparison.Ordinal);
        Assert.Contains(Clone, paused.Reason, StringComparison.Ordinal);
        Assert.Equal(FlowRunLevers.PerformAgain("checkout"), paused.Lever);
        Assert.DoesNotContain(runner.GitCalls.Skip(before), c => c.StartsWith("fetch", StringComparison.Ordinal) || c.StartsWith("worktree", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Every_command_of_a_later_visit_that_writes_runs_no_hook_and_its_files_are_written_with_every_filter_driver_emptied()
    {
        Guid flowRunId = await CheckedOutThenMovedAsync();
        runner.On(c => c.IsGit("config", "-z"), ScriptedCommandRunner.Ok("filter.lfs.process\0filter.lfs.smudge\0filter.lfs.clean\0filter.lfs.required\0"));
        int before = runner.Commands.Count;

        Done(await DispatchAsync(flowRunId, visit: 2));

        string noHooks = Path.Combine(Clone, "HEAD", "hooks");
        List<CommandLine> ran = [.. runner.Commands.Skip(before)];
        Assert.Contains(ran, c => c.IsGit("worktree", "remove"));
        Assert.All(ran, c =>
        {
            Assert.Equal("0", c.Environment["GIT_TERMINAL_PROMPT"]);
            IReadOnlyDictionary<string, string> settings = Settings(c);

            // every command, whatever it reads, reads commits with replacement objects, grafts, and the commit-graph off
            Assert.Equal("1", c.Environment["GIT_NO_REPLACE_OBJECTS"]);
            Assert.Equal("false", settings["core.useReplaceRefs"]);
            Assert.Equal("/dev/null", c.Environment["GIT_GRAFT_FILE"]);
            Assert.Equal("false", settings["core.commitGraph"]);
            Assert.Equal("false", settings["gc.writeCommitGraph"]);
            Assert.Equal("false", settings["fetch.writeCommitGraph"]);
            Assert.Equal("0", c.Environment["GIT_TEST_COMMIT_GRAPH"]);
            if (c.IsGit("rev-parse", "--is-bare-repository") || c.IsGit("worktree", "list") || c.IsGit("ls-tree") || c.IsGit("rev-parse", "--verify"))
            {
                // a command that reads and writes nothing runs no hook
                return;
            }

            Assert.Equal(noHooks, settings["core.hooksPath"]);
            Assert.All(new[] { "reference-transaction", "post-checkout", "post-index-change", "pre-auto-gc" }, e => Assert.Equal("false", settings[$"hook.{e}.enabled"]));
            Assert.Equal("false", settings["core.fsmonitor"]);
        });
        IReadOnlyDictionary<string, string> writing = Settings(Assert.Single(ran, c => c.IsGit("read-tree")));
        Assert.Equal(
            [string.Empty, string.Empty, string.Empty, "false"],
            new[] { "clean", "smudge", "process", "required" }.Select(v => writing[$"filter.lfs.{v}"]));
    }

    /// <summary>
    /// What a stop part-way through a later visit can leave at the work path, as a later visit removes the
    /// checkout standing there and makes it again: the earlier checkout, untouched, when the stop came before
    /// the removal; no entry, when it came between the removal and the add; an entry locked while its files
    /// are written, with none or some of them; that entry with its directory gone; and the whole checkout of
    /// the fetched commit, when it came after the unlock. An entry git itself was still initializing is there too,
    /// and so is what a stop while git removes the earlier checkout leaves: part of its directory, with the entry
    /// git lists as prunable once the directory's <c>.git</c> file is gone, or with none once git has dropped it.
    /// </summary>
    public static TheoryData<string> LaterVisitStops { get; } =
    [
        "earlier checkout",
        "no entry",
        $"locked {ProjectClones.PopulatingReason}",
        "locked initializing",
        "prunable gitdir file points to non-existent location",
        "fetched checkout",
        "part of the earlier checkout, its entry prunable",
        "part of the earlier checkout, no entry",
    ];

    [Theory]
    [MemberData(nameof(LaterVisitStops))]
    public async Task A_later_visit_performed_again_after_a_stop_part_way_through_answers_the_fetched_commit_made_whole_from_it(string state)
    {
        Guid flowRunId = await AtCheckoutAsync();
        string workPath = node.Home.FlowRunWorkPath(Project, flowRunId);
        runner.On(c => c.IsGit("rev-parse", "--verify") && c.Arguments[^1].StartsWith("refs/remotes/", StringComparison.Ordinal), ScriptedCommandRunner.Ok(Fetched + "\n"));
        switch (state)
        {
            case "earlier checkout":
                runner.AddWorktreeDetached(Clone, workPath, Head);
                break;
            case "fetched checkout":
                runner.AddWorktreeDetached(Clone, workPath, Fetched);
                break;
            case "no entry":
                break;
            case "part of the earlier checkout, its entry prunable":
                runner.AddWorktreeDetached(Clone, workPath, Head, "prunable gitdir file points to non-existent location");
                await LeftOfAsync(workPath);
                break;
            case "part of the earlier checkout, no entry":
                await LeftOfAsync(workPath);
                break;
            default:
                runner.AddWorktreeDetached(Clone, workPath, Fetched, state);
                break;
        }

        int before = runner.Commands.Count;

        Assert.Equal(Fetched, Done(await DispatchAsync(flowRunId, visit: 2)).GetProperty("head").GetString());

        List<string> calls = [.. runner.GitCalls.Skip(before)];
        int fetched = calls.FindIndex(c => c.StartsWith("fetch ", StringComparison.Ordinal));
        int removed = calls.FindIndex(c => c == $"worktree remove --force --force {workPath}" || c == "worktree prune");
        int added = calls.FindIndex(c => c == $"worktree add --quiet --detach --no-checkout --lock --reason {ProjectClones.PopulatingReason} {workPath} {Fetched}");
        int written = calls.FindIndex(c => c == $"read-tree --reset -u --no-recurse-submodules {Fetched}");
        // the removal of a locked entry unlocks it too, so the unlock after the files are written is the last
        int unlocked = calls.FindLastIndex(c => c == $"worktree unlock {workPath}");
        Assert.True(fetched >= 0 && fetched < added && added < written && written < unlocked, string.Join("\n", calls));
        Assert.True(state is "no entry" or "part of the earlier checkout, no entry" ? removed < 0 : removed > fetched && removed < added, string.Join("\n", calls));
        Assert.Equal([workPath], runner.Worktrees(Clone));
        // nothing the earlier checkout left stands beside the files the fetched commit's checkout writes
        Assert.False(File.Exists(Path.Combine(workPath, "docs", "old.md")));
        Assert.False(Directory.Exists(Path.Combine(workPath, ".coanda")));
    }

    /// <summary>Writes at <paramref name="workPath"/> what a stop part-way through git's removal of the earlier checkout leaves: some of its files, and the session folder.</summary>
    private static async Task LeftOfAsync(string workPath)
    {
        Directory.CreateDirectory(Path.Combine(workPath, "docs"));
        Directory.CreateDirectory(Path.Combine(workPath, ".coanda"));
        await File.WriteAllTextAsync(Path.Combine(workPath, "docs", "old.md"), "the old design\n", None);
        await File.WriteAllTextAsync(Path.Combine(workPath, ".coanda", "prompt.md"), "the first pass's context\n", None);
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

    private Task<SystemStepAnswer> DispatchAsync(Guid flowRunId, int visit = 1, Guid? dispatchId = null) =>
        node.DispatchAsync(SoftwareSteps.Checkout, parcelIds[flowRunId], flowRunId, dispatchId, visit: visit);

    /// <summary>
    /// A flow run sitting in its checkout step whose first visit has checked <see cref="Head"/> out, after which
    /// the remote's primary branch moved, so a fetch brings <see cref="Fetched"/>.
    /// </summary>
    private async Task<Guid> CheckedOutThenMovedAsync()
    {
        Guid flowRunId = await AtCheckoutAsync();
        Assert.Equal(Head, Done(await DispatchAsync(flowRunId)).GetProperty("head").GetString());
        runner.On(c => c.IsGit("rev-parse", "--verify") && c.Arguments[^1].StartsWith("refs/remotes/", StringComparison.Ordinal), ScriptedCommandRunner.Ok(Fetched + "\n"));
        return flowRunId;
    }

    private readonly Dictionary<Guid, Guid> parcelIds = [];

    /// <summary>A flow run, on a parcel of its own, sitting in its checkout step, which a pause names.</summary>
    private async Task<Guid> AtCheckoutAsync()
    {
        Parcel parcel = await node.TaskAsync("Read the code");
        Guid flowRunId = (await node.HeldAsync(parcel.Id, "checkout")).FlowRunId;
        parcelIds[flowRunId] = parcel.Id;
        return flowRunId;
    }

    private static JsonElement Done(SystemStepAnswer outcome)
    {
        JsonElement result = Assert.IsType<SystemStepAnswer.Done>(outcome).Result;
        Assert.Equal("done", result.GetProperty("verdict").GetString());
        Assert.Equal(SoftwareSteps.Checkout, result.GetProperty("systemStep").GetString());
        return result;
    }

    private static SystemStepAnswer.Paused Paused(SystemStepAnswer outcome) => Assert.IsType<SystemStepAnswer.Paused>(outcome);
}
