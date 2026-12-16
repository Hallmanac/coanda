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
using Coanda.Modules.Software.Steps;
using Coanda.Sdk.Commands;
using Coanda.Tests.Core;
using Coanda.Tests.Daemon;
using Coanda.Tests.Daemon.Commands;
using Coanda.Tests.Daemon.FlowRuns;
using Fisher;
using Microsoft.Extensions.Logging;

namespace Coanda.Tests.Modules.Software.Steps;

/// <summary>
/// The checkout step in a project with several repos: a parcel whose type version declares no repos field
/// gets a read-only checkout of every repo's primary branch, each in a folder of the work path named exactly
/// as the repo and made as the one-repo checkout is made; the step pauses naming the repo it could not check
/// out, or whose name cannot be a folder; and the module removes every such checkout when the flow run ends.
/// A parcel whose type declares the field still gets one checkout, at the work path itself.
/// </summary>
public sealed class SeveralRepoCheckoutTests : IAsyncLifetime
{
    private const string Multi = "multi";
    private const string Api = "api";
    private const string Web = "web";
    private const string Head = ScriptedCommandRunner.PrimaryHead;
    private const string Step = "checkout";
    private static readonly CancellationToken None = CancellationToken.None;

    private readonly ScriptedCommandRunner runner = new();
    private readonly RecordingLogger log = new();
    private SoftwareNode node = null!;

    private string ApiClone => node.Home.ProjectClonePath(Multi, Api);

    private string WebClone => node.Home.ProjectClonePath(Multi, Web);

    public async Task InitializeAsync() => node = await SoftwareNode.StartAsync(runner, log: log);

    public async Task DisposeAsync() => await node.DisposeAsync();

    [Fact]
    public async Task Each_repo_is_checked_out_into_a_folder_named_after_it_by_the_commands_a_one_repo_checkout_runs()
    {
        // the one-repo checkout, in the node's own project, for comparison
        Parcel single = await node.TaskAsync("One repo");
        Guid singleRun = (await node.HeldAsync(single.Id, Step)).FlowRunId;
        int before = runner.Commands.Count;
        Assert.Equal(Head, Done(await node.DispatchAsync(SoftwareSteps.Checkout, single.Id, singleRun)).GetProperty("head").GetString());
        IReadOnlyList<string> one = Normalized(runner.Commands.Skip(before), node.Home.ProjectClonePath(SoftwareNode.Project), node.Home.FlowRunWorkPath(SoftwareNode.Project, singleRun));

        await RegisterMultiAsync();
        Idea idea = await IdeaAsync();
        before = runner.Commands.Count;

        JsonElement result = Done(await DispatchAsync(idea));

        List<CommandLine> ran = [.. runner.Commands.Skip(before)];
        Assert.Equal(2 * one.Count, ran.Count);
        Assert.Equal(one, Normalized(ran.Take(one.Count), ApiClone, idea.Folder(Api)));
        Assert.Equal(one, Normalized(ran.Skip(one.Count), WebClone, idea.Folder(Web)));
        Assert.False(result.TryGetProperty("head", out _));
        Assert.Equal(
            new Dictionary<string, string> { [Api] = Head, [Web] = Head },
            result.GetProperty("heads").Deserialize<Dictionary<string, string>>());
        Assert.Equal([idea.Folder(Api)], runner.Worktrees(ApiClone));
        Assert.Equal([idea.Folder(Web)], runner.Worktrees(WebClone));
        Assert.Null(runner.CheckedOut(ApiClone, idea.Folder(Api)));
        Assert.Null(runner.CheckedOut(WebClone, idea.Folder(Web)));
    }

    [Fact]
    public async Task A_repo_the_setting_names_no_primary_branch_for_is_checked_out_at_the_branch_its_remote_reports_as_its_default()
    {
        await RegisterMultiAsync(new Dictionary<string, string> { [Api] = "main" });
        runner.On(
            c => c.IsGit("ls-remote", "--symref") && c.GitDirectory() == WebClone,
            ScriptedCommandRunner.Ok($"ref: refs/heads/trunk\tHEAD\n{Head}\tHEAD\n"));
        Idea idea = await IdeaAsync();

        Done(await DispatchAsync(idea));

        Assert.Contains(runner.Commands, c => c.GitDirectory() == WebClone && c.IsGit("fetch") && c.Arguments[^1] == "+refs/heads/trunk:refs/remotes/origin/trunk");
        Assert.Contains(runner.Commands, c => c.GitDirectory() == ApiClone && c.IsGit("fetch") && c.Arguments[^1] == "+refs/heads/main:refs/remotes/origin/main");
        Assert.DoesNotContain(runner.Commands, c => c.GitDirectory() == ApiClone && c.IsGit("ls-remote"));
    }

    [Theory]
    [InlineData("fetch")]
    [InlineData("coanda")]
    [InlineData("clone")]
    [InlineData("branch")]
    public async Task A_second_repo_that_cannot_be_checked_out_pauses_naming_it_and_performing_again_keeps_the_first_checkout_and_makes_the_second(string failure)
    {
        bool failing = true;
        await RegisterMultiAsync(failure == "branch"
            ? new Dictionary<string, string> { [Api] = "main" }
            : new Dictionary<string, string> { [Api] = "main", [Web] = "main" });
        string away = Path.Combine(node.Home.Path, "away");
        switch (failure)
        {
            case "fetch":
                runner.On(
                    c => failing && c.IsGit("fetch") && c.GitDirectory() == WebClone,
                    ScriptedCommandRunner.Fails(128, "fatal: unable to access 'https://example.com/web.git/': Could not resolve host\n"));
                break;
            case "coanda":
                runner.On(c => failing && c.IsGit("ls-tree", "-z") && c.GitDirectory() == WebClone, ScriptedCommandRunner.Ok("README.md\0.Coanda\0"));
                runner.On(c => failing && c.IsGit("ls-tree", "-r") && c.GitDirectory() == WebClone, ScriptedCommandRunner.Ok(".Coanda/task.md\0"));
                break;
            case "clone":
                Directory.Move(WebClone, away);
                break;
        }

        Idea idea = await IdeaAsync();

        SystemStepAnswer.Paused paused = Paused(await DispatchAsync(idea));

        Assert.Contains($"repo '{Web}'", paused.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain($"repo '{Api}'", paused.Reason, StringComparison.Ordinal);
        if (failure == "branch")
        {
            Assert.StartsWith($"Step '{Step}' has no primary branch for repo '{Web}'", paused.Reason, StringComparison.Ordinal);
            Assert.Contains($"'{SoftwareSettings.PrimaryBranch}'", paused.Lever, StringComparison.Ordinal);
            Assert.Contains($"{{\"{Web}\":\"<branch>\"}}", paused.Lever, StringComparison.Ordinal);
        }
        else
        {
            Assert.StartsWith($"Step '{Step}' made no checkout of repo '{Web}': ", paused.Reason, StringComparison.Ordinal);
            Assert.Equal(FlowRunLevers.PerformAgain(Step), paused.Lever);
        }

        Assert.Equal([idea.Folder(Api)], runner.Worktrees(ApiClone));
        Assert.DoesNotContain(runner.Commands, c => c.IsGit("worktree", "add") && c.GitDirectory() == WebClone);

        failing = false;
        switch (failure)
        {
            case "clone":
                Directory.Move(away, WebClone);
                break;
            case "branch":
                await node.SetAsync(Multi, SoftwareSettings.PrimaryBranch, new Dictionary<string, string> { [Api] = "main", [Web] = "main" });
                break;
        }

        int before = runner.Commands.Count;

        JsonElement result = Done(await DispatchAsync(idea));

        Assert.Equal(
            new Dictionary<string, string> { [Api] = Head, [Web] = Head },
            result.GetProperty("heads").Deserialize<Dictionary<string, string>>());
        // the first repo's checkout is kept as it stands, without fetching
        Assert.Equal(
            ["rev-parse --is-bare-repository", "worktree list --porcelain"],
            runner.Commands.Skip(before).Where(c => c.GitDirectory() == ApiClone).Select(c => string.Join(' ', c.GitArguments())));
        Assert.Equal([idea.Folder(Api)], runner.Worktrees(ApiClone));
        Assert.Equal([idea.Folder(Web)], runner.Worktrees(WebClone));
    }

    [Fact]
    public async Task A_repos_checkout_whose_making_was_interrupted_is_removed_and_made_again_while_a_complete_one_is_kept()
    {
        await RegisterMultiAsync();
        Idea idea = await IdeaAsync();
        runner.AddWorktreeDetached(ApiClone, idea.Folder(Api), Head);
        runner.AddWorktreeDetached(WebClone, idea.Folder(Web), Head, $"locked {ProjectClones.PopulatingReason}");
        int before = runner.Commands.Count;

        Done(await DispatchAsync(idea));

        List<CommandLine> ran = [.. runner.Commands.Skip(before)];
        Assert.DoesNotContain(ran, c => c.GitDirectory() == ApiClone && (c.IsGit("fetch") || c.IsGit("worktree", "remove") || c.IsGit("worktree", "add")));
        List<string> web = [.. ran.Where(c => c.GitDirectory() == WebClone).Select(c => string.Join(' ', c.GitArguments()))];
        int removed = web.FindIndex(c => c == $"worktree remove --force --force {idea.Folder(Web)}" || c == "worktree prune");
        int added = web.FindIndex(c => c.StartsWith("worktree add", StringComparison.Ordinal));
        Assert.True(removed >= 0 && removed < added, string.Join("\n", web));
        Assert.Equal([idea.Folder(Api)], runner.Worktrees(ApiClone));
        Assert.Equal([idea.Folder(Web)], runner.Worktrees(WebClone));
    }

    [Theory]
    [InlineData(new[] { Api, "a/b" }, "a/b", "is not a plain directory name")]
    [InlineData(new[] { Api, ".." }, "..", "is not a plain directory name")]
    [InlineData(new[] { Api, ".coanda" }, ".coanda", "begins with a dot, as the work path's own '.coanda' folder does")]
    [InlineData(new[] { ".Coanda", Api }, ".Coanda", "begins with a dot, as the work path's own '.coanda' folder does")]
    [InlineData(new[] { Api, ".hidden" }, ".hidden", "begins with a dot, as the work path's own '.coanda' folder does")]
    [InlineData(new[] { "Api", Api }, Api, "differs from repo 'Api' only in letter case, so the two would share one folder where letter case is ignored")]
    public async Task A_repo_whose_name_cannot_be_a_folder_of_the_work_path_pauses_naming_it_and_checks_out_no_repo(string[] repos, string named, string why)
    {
        // written to the store as an import or a join would bring it, past the names this node derives from a remote
        var registered = new ProjectRegistered(
            Ids.New(), Multi, [.. repos.Select(r => new ProjectRepo(r, $"https://github.com/example/{r.Replace('/', '-')}.git"))], Principal.LocalOwner.Id, DateTimeOffset.UtcNow);
        Coanda.Core.Projects.Project project = Coanda.Core.Projects.Project.Create(registered);
        ProjectModulesSet on = ProjectDecider.SetModules(Multi, project, [SoftwareSteps.Module], Principal.LocalOwner.Id, registered.RegisteredAt);
        await using (IDocumentSession session = node.Store.LightweightSession(Multi))
        {
            session.Events.StartStream<Coanda.Core.Projects.Project>(registered.ProjectId, registered, on);
            await session.SaveChangesAsync(None);
        }

        await Publishing.FlowAsync(node.Daemon, Multi, SoftwareNode.Steps);
        Idea idea = await IdeaAsync();

        SystemStepAnswer.Paused paused = Paused(await DispatchAsync(idea));

        Assert.Equal(
            $"Step '{Step}' checked out no repo: project '{Multi}' has 2 repos, each checked out into a folder of the work path named after it, and the name of repo '{named}' {why}.",
            paused.Reason);
        Assert.Equal(Levers.RepoNameUnusable(Step), paused.Lever);
        Assert.Contains("performing step 'checkout' again would find the same name and pause the same way", paused.Lever, StringComparison.Ordinal);
        Assert.Empty(runner.Commands);
    }

    [Fact]
    public async Task A_task_naming_one_repo_in_its_repos_field_gets_one_checkout_of_that_repo_at_the_work_path_itself()
    {
        await RegisterMultiAsync();
        Parcel task = await node.TaskAsync("Read web", Multi);
        await node.Parcels.SetFieldAsync(Principal.LocalOwner, Multi, task.Id, SoftwareSettings.ReposField, FieldValue.OfItems(Web), None);
        (Guid flowRunId, Guid dispatchId) = await node.HeldAsync(task.Id, Step, Multi);
        string workPath = node.Home.FlowRunWorkPath(Multi, flowRunId);

        JsonElement result = Done(await node.DispatchAsync(SoftwareSteps.Checkout, task.Id, flowRunId, dispatchId, Multi));

        Assert.Equal(Head, result.GetProperty("head").GetString());
        Assert.False(result.TryGetProperty("heads", out _));
        Assert.Equal([workPath], runner.Worktrees(WebClone));
        Assert.Empty(runner.Worktrees(ApiClone));
    }

    [Fact]
    public async Task A_later_visit_after_the_tasks_repos_field_changed_removes_the_earlier_repos_worktree_and_checks_the_newly_named_repo_out_at_the_work_path()
    {
        await RegisterMultiAsync();
        Parcel task = await node.TaskAsync("Read web, then api", Multi);
        await node.Parcels.SetFieldAsync(Principal.LocalOwner, Multi, task.Id, SoftwareSettings.ReposField, FieldValue.OfItems(Web), None);
        (Guid flowRunId, Guid dispatchId) = await node.HeldAsync(task.Id, Step, Multi);
        string workPath = node.Home.FlowRunWorkPath(Multi, flowRunId);
        Done(await node.DispatchAsync(SoftwareSteps.Checkout, task.Id, flowRunId, dispatchId, Multi));
        Assert.Equal([workPath], runner.Worktrees(WebClone));
        // a person names the other repo during the pause
        await node.Parcels.SetFieldAsync(Principal.LocalOwner, Multi, task.Id, SoftwareSettings.ReposField, FieldValue.OfItems(Api), None);
        int before = runner.Commands.Count;

        JsonElement result = Done(await node.DispatchAsync(SoftwareSteps.Checkout, task.Id, flowRunId, null, Multi, visit: 2));

        Assert.Equal(Head, result.GetProperty("head").GetString());
        Assert.Empty(runner.Worktrees(WebClone));
        Assert.Equal([workPath], runner.Worktrees(ApiClone));
        List<CommandLine> ran = [.. runner.Commands.Skip(before)];
        int removed = ran.FindIndex(c => c.GitDirectory() == WebClone && c.IsGit("worktree", "remove"));
        int added = ran.FindIndex(c => c.GitDirectory() == ApiClone && c.IsGit("worktree", "add"));
        Assert.True(removed >= 0 && removed < added, string.Join("\n", ran.Select(c => string.Join(' ', c.GitArguments()))));
        // the earlier repo's clone removes it with no hook run, as the checkout's own commands run
        CommandLine release = Assert.Single(ran, c => c.GitDirectory() == WebClone && c.IsGit("worktree", "remove"));
        Assert.Contains("core.hooksPath", release.Environment.Values);
        Assert.Contains("core.fsmonitor", release.Environment.Values);
    }

    [Fact]
    public async Task A_later_visit_whose_work_path_another_repos_clone_holds_on_a_branch_pauses_and_leaves_it_as_it_is()
    {
        await RegisterMultiAsync();
        Parcel task = await node.TaskAsync("Read api", Multi);
        await node.Parcels.SetFieldAsync(Principal.LocalOwner, Multi, task.Id, SoftwareSettings.ReposField, FieldValue.OfItems(Api), None);
        (Guid flowRunId, Guid dispatchId) = await node.HeldAsync(task.Id, Step, Multi);
        string workPath = node.Home.FlowRunWorkPath(Multi, flowRunId);
        runner.AddWorktree(WebClone, workPath, "coanda/abcdef12", Head);

        SystemStepAnswer.Paused paused = Paused(await node.DispatchAsync(SoftwareSteps.Checkout, task.Id, flowRunId, dispatchId, Multi, visit: 2));

        Assert.StartsWith($"Step '{Step}' made no checkout:", paused.Reason, StringComparison.Ordinal);
        Assert.Contains("on refs/heads/coanda/abcdef12", paused.Reason, StringComparison.Ordinal);
        Assert.Equal(FlowRunLevers.PerformAgain(Step), paused.Lever);
        Assert.Equal("coanda/abcdef12", runner.CheckedOut(WebClone, workPath));
        Assert.DoesNotContain(runner.Commands, c => c.IsGit("fetch") || c.IsGit("worktree", "add") || c.IsGit("worktree", "remove"));
    }

    [Fact]
    public async Task A_later_visit_for_a_parcel_naming_no_repo_fetches_each_repo_and_makes_each_checkout_again()
    {
        await RegisterMultiAsync();
        Idea idea = await IdeaAsync();
        Done(await DispatchAsync(idea));
        const string fetched = "fedcba9876543210fedcba9876543210fedcba98";
        runner.On(c => c.IsGit("rev-parse", "--verify") && c.Arguments[^1].StartsWith("refs/remotes/", StringComparison.Ordinal), ScriptedCommandRunner.Ok(fetched + "\n"));
        int before = runner.Commands.Count;

        JsonElement result = Done(await node.DispatchAsync(SoftwareSteps.Checkout, idea.ParcelId, idea.FlowRunId, idea.DispatchId, Multi, visit: 2));

        Assert.Equal(
            new Dictionary<string, string> { [Api] = fetched, [Web] = fetched },
            result.GetProperty("heads").Deserialize<Dictionary<string, string>>());
        List<CommandLine> ran = [.. runner.Commands.Skip(before)];
        foreach ((string clone, string folder) in new[] { (ApiClone, idea.Folder(Api)), (WebClone, idea.Folder(Web)) })
        {
            List<string> own = [.. ran.Where(c => c.GitDirectory() == clone || c.WorkingDirectory == folder).Select(c => string.Join(' ', c.GitArguments()))];
            int fetchedAt = own.FindIndex(c => c.StartsWith("fetch ", StringComparison.Ordinal));
            int removed = own.FindIndex(c => c == $"worktree remove --force --force {folder}");
            int added = own.FindIndex(c => c.StartsWith("worktree add", StringComparison.Ordinal) && c.EndsWith($"{folder} {fetched}", StringComparison.Ordinal));
            Assert.True(fetchedAt >= 0 && fetchedAt < removed && removed < added, string.Join("\n", own));
        }

        Assert.Equal([idea.Folder(Api)], runner.Worktrees(ApiClone));
        Assert.Equal([idea.Folder(Web)], runner.Worktrees(WebClone));
    }

    [Fact]
    public async Task A_task_whose_repos_field_names_none_in_a_project_with_two_repos_pauses_with_the_lever_naming_the_field()
    {
        await RegisterMultiAsync();
        Parcel task = await node.TaskAsync("Which one?", Multi);
        (Guid flowRunId, Guid dispatchId) = await node.HeldAsync(task.Id, Step, Multi);

        SystemStepAnswer.Paused paused = Paused(await node.DispatchAsync(SoftwareSteps.Checkout, task.Id, flowRunId, dispatchId, Multi));

        Assert.Equal($"Step '{Step}' has no repo to act on: project '{Multi}' has 2 repos ('{Api}', '{Web}'), and the task's 'repos' field names none.", paused.Reason);
        Assert.Contains("coa parcel set", paused.Lever, StringComparison.Ordinal);
        Assert.Empty(runner.Commands);
    }

    [Fact]
    public async Task A_delivery_removes_each_repos_checkout_under_the_work_path_and_no_worktree_elsewhere()
    {
        await RegisterMultiAsync();
        Idea idea = await IdeaAsync();
        Done(await DispatchAsync(idea));
        string parent = Path.GetDirectoryName(idea.WorkPath) ?? throw new InvalidOperationException("The work path has no parent.");
        string sibling = Path.Combine(parent, Ids.New().ToString());
        string twoBelow = Path.Combine(idea.Folder(Api), "nested");
        runner.AddWorktreeDetached(ApiClone, parent, Head);
        runner.AddWorktreeDetached(ApiClone, sibling, Head);
        runner.AddWorktreeDetached(WebClone, twoBelow, Head);

        await node.DeliverEndAsync(idea.FlowRunId, Multi);

        Assert.Equal([parent, sibling], runner.Worktrees(ApiClone));
        Assert.Equal([twoBelow], runner.Worktrees(WebClone));
        Assert.DoesNotContain(log.Entries, e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task A_clone_whose_listing_fails_does_not_keep_the_other_clones_checkout_from_being_removed_and_the_delivery_is_logged_as_failed()
    {
        await RegisterMultiAsync();
        Idea idea = await IdeaAsync();
        Done(await DispatchAsync(idea));
        runner.On(c => c.IsGit("worktree", "list") && c.GitDirectory() == ApiClone, ScriptedCommandRunner.Fails(128, "fatal: unable to read worktrees"));

        await node.DeliverEndAsync(idea.FlowRunId, Multi);

        Assert.Empty(runner.Worktrees(WebClone));
        Assert.Equal([idea.Folder(Api)], runner.Worktrees(ApiClone));
        // the failing clone may still hold its checkout, so the next start's sweep is told to look
        Assert.Single(log.Entries, e => e.Level == LogLevel.Error && e.Message.Contains($"Removing the worktree of flow run {Ids.Short(idea.FlowRunId)}", StringComparison.Ordinal));
    }

    /// <summary>
    /// Registers <see cref="Multi"/> with the repos <see cref="Api"/> and <see cref="Web"/>, which makes a clone
    /// of each, gives the primary-branch setting <paramref name="branches"/> (each repo's <c>main</c> when none is
    /// given), publishes the steps flow, and has a parcel created afterwards be a task of a type version that
    /// declares no repos field, as an idea's does not.
    /// </summary>
    private async Task RegisterMultiAsync(Dictionary<string, string>? branches = null)
    {
        await node.Projects.AddAsync(Principal.LocalOwner, Multi, [$"https://github.com/example/{Api}.git", $"https://github.com/example/{Web}.git"], [], None);
        Assert.True(Directory.Exists(ApiClone));
        Assert.True(Directory.Exists(WebClone));
        await node.SetAsync(Multi, SoftwareSettings.PrimaryBranch, branches ?? new Dictionary<string, string> { [Api] = "main", [Web] = "main" });
        await Publishing.FlowAsync(node.Daemon, Multi, SoftwareNode.Steps);
        runner.ForgetCommands();
    }

    /// <summary>A flow run sitting in its checkout step on a parcel whose type version declares no repos field.</summary>
    private async Task<Idea> IdeaAsync()
    {
        // without the refine binding too, so the task's creation starts no refine flow run beside the one this test holds
        ParcelType unowned = PreviousTypes.UnownedTaskBeforeRefineBinding;
        await Publishing.TypeAsync(node.Daemon, Multi, unowned);
        Parcel parcel = await node.TaskAsync("Read every repo", Multi);
        Assert.Equal(unowned.Hash, parcel.TypeHash);
        (Guid flowRunId, Guid dispatchId) = await node.HeldAsync(parcel.Id, Step, Multi);
        runner.ForgetCommands();
        return new Idea(parcel.Id, flowRunId, dispatchId, node.Home.FlowRunWorkPath(Multi, flowRunId));
    }

    private Task<SystemStepAnswer> DispatchAsync(Idea idea) =>
        node.DispatchAsync(SoftwareSteps.Checkout, idea.ParcelId, idea.FlowRunId, idea.DispatchId, Multi);

    /// <summary>
    /// Each command as its directory, arguments, and environment, with <paramref name="path"/> written as
    /// <c>&lt;path&gt;</c>, <paramref name="clone"/> as <c>&lt;clone&gt;</c>, and the directory holding the
    /// project's clones as <c>&lt;repos&gt;</c>, so two checkouts made the same way at different paths of
    /// different clones read the same.
    /// </summary>
    private static IReadOnlyList<string> Normalized(IEnumerable<CommandLine> commands, string clone, string path) =>
        [.. commands.Select(c =>
            $"{c.Program} in {c.WorkingDirectory}: {string.Join(' ', c.Arguments)} with {string.Join(' ', c.Environment.OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => $"{e.Key}={e.Value}"))}"
                .Replace(path, "<path>", StringComparison.Ordinal)
                .Replace(clone, "<clone>", StringComparison.Ordinal)
                .Replace(Path.GetDirectoryName(clone) ?? clone, "<repos>", StringComparison.Ordinal))];

    private static JsonElement Done(SystemStepAnswer outcome)
    {
        JsonElement result = Assert.IsType<SystemStepAnswer.Done>(outcome).Result;
        Assert.Equal("done", result.GetProperty("verdict").GetString());
        Assert.Equal(SoftwareSteps.Checkout, result.GetProperty("systemStep").GetString());
        return result;
    }

    private static SystemStepAnswer.Paused Paused(SystemStepAnswer outcome) => Assert.IsType<SystemStepAnswer.Paused>(outcome);

    /// <summary>A flow run on a parcel naming no repo, held in its checkout step, and its work path.</summary>
    private sealed record Idea(Guid ParcelId, Guid FlowRunId, Guid DispatchId, string WorkPath)
    {
        /// <summary>The folder of the work path a repo is checked out into.</summary>
        public string Folder(string repo) => Path.Combine(WorkPath, repo);
    }
}
