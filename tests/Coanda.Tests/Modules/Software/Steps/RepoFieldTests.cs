using System.Text.Json;
using Coanda.Core;
using Coanda.Core.FlowRuns;
using Coanda.Core.Parcels;
using Coanda.Core.Parcels.Events;
using Coanda.Core.Projects;
using Coanda.Core.Projects.Events;
using Coanda.Core.Registry;
using Coanda.Daemon.Projects;
using Coanda.Daemon.SystemSteps;
using Coanda.Modules.Software;
using Coanda.Modules.Software.Repositories;
using Coanda.Sdk.Commands;
using Coanda.Tests.Daemon;
using Coanda.Tests.Daemon.Commands;
using Coanda.Tests.Daemon.FlowRuns;
using Fisher;
using JasperFx.Events;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Modules.Software.Steps;

/// <summary>
/// The task's repos field, which the software module owns: the first step that acts on a repo for a task
/// whose field is empty sets it to the project's one repo, a filled field is kept and names the repo every
/// later step acts on, a task whose type version declares no repos field acts on the project's only repo,
/// and a step pauses with a lever naming the field when the field cannot name one repo the project has.
/// </summary>
public sealed class RepoFieldTests : IAsyncLifetime
{
    private const string Project = SoftwareNode.Project;
    private const string Multi = "multi";
    private const string One = "https://github.com/example/one.git";
    private const string Two = "https://github.com/example/two.git";
    private static readonly CancellationToken None = CancellationToken.None;

    private readonly ScriptedCommandRunner runner = new();
    private SoftwareNode node = null!;

    public async Task InitializeAsync() => node = await SoftwareNode.StartAsync(runner);

    public async Task DisposeAsync() => await node.DisposeAsync();

    [Fact]
    public async Task The_first_step_on_a_task_whose_field_is_empty_sets_it_to_the_projects_one_repo()
    {
        Parcel task = await node.TaskAsync("Fill my repos");
        Assert.Null(task.ValueOf(SoftwareSettings.ReposField));

        (SystemStepAnswer answer, IReadOnlyList<CommandLine> ran) = await WorktreeAsync(task.Id);
        Done(answer);

        Parcel filled = await ShowAsync(Project, task.Id);
        Assert.Equal([RegisteredProjects.Repo], filled.ValueOf(SoftwareSettings.ReposField)?.Items);
        Assert.Contains(ran, c => c.IsGit("worktree", "add") && c.GitDirectory() == node.Home.ProjectClonePath(Project));
        ParcelFieldSet set = Assert.Single(await FieldSetsAsync(Project, task.Id));
        Assert.Contains(SoftwareSteps.Module, set.SetBy, StringComparison.Ordinal);

        // A second step on the task finds the field filled and writes nothing.
        Done((await WorktreeAsync(task.Id)).Answer);
        Assert.Single(await FieldSetsAsync(Project, task.Id));
    }

    [Fact]
    public async Task A_filled_field_is_kept_and_a_later_step_acts_on_the_repo_it_names()
    {
        await RegisterMultiAsync();
        Parcel task = await node.TaskAsync("Work in two", Multi);
        await node.Parcels.SetFieldAsync(Principal.LocalOwner, Multi, task.Id, SoftwareSettings.ReposField, FieldValue.OfItems("two"), None);

        (SystemStepAnswer answer, IReadOnlyList<CommandLine> ran) = await WorktreeAsync(task.Id, Multi);
        Done(answer);

        Assert.Equal(["two"], (await ShowAsync(Multi, task.Id)).ValueOf(SoftwareSettings.ReposField)?.Items);
        Assert.Single(await FieldSetsAsync(Multi, task.Id));
        // every command runs against the core's clone of repo two, and fetches that repo's primary branch
        Assert.NotEmpty(ran);
        Assert.All(ran, c => Assert.Equal(node.Home.ProjectClonePath(Multi, "two"), c.GitDirectory()));
        Assert.Contains("fetch --no-tags --quiet origin +refs/heads/trunk:refs/remotes/origin/trunk", ran.Select(c => string.Join(' ', c.GitArguments())));
    }

    [Fact]
    public async Task A_task_whose_type_version_declares_no_repos_field_runs_against_the_projects_only_repo()
    {
        await Publishing.TypeAsync(node.Daemon, Project, SoftwareTypes.UnownedTask);
        Parcel task = await node.TaskAsync("From before the field");
        Assert.Equal(SoftwareTypes.UnownedTask.Hash, task.TypeHash);
        Assert.DoesNotContain(SoftwareTypes.UnownedTask.Fields, f => f.Name == SoftwareSettings.ReposField);

        (SystemStepAnswer answer, IReadOnlyList<CommandLine> ran) = await WorktreeAsync(task.Id);
        Done(answer);

        Assert.Empty(await FieldSetsAsync(Project, task.Id));
        Assert.Contains(ran, c => c.IsGit("worktree", "add") && c.GitDirectory() == node.Home.ProjectClonePath(Project));
    }

    [Fact]
    public async Task A_project_whose_record_holds_two_repos_pauses_a_task_with_an_empty_field_naming_the_field()
    {
        await RegisterMultiAsync();
        Parcel task = await node.TaskAsync("Which repo?", Multi);

        (SystemStepAnswer answer, IReadOnlyList<CommandLine> ran) = await WorktreeAsync(task.Id, Multi);
        SystemStepAnswer.Paused paused = Paused(answer);

        Assert.Equal(
            $"Step 'worktree' has no repo to act on: project 'multi' has 2 repos ('one', 'two'), and the task's 'repos' field names none.",
            paused.Reason);
        Assert.Equal(
            $"Set the task's 'repos' field to the one repo it works in, which is one of 'one', 'two' (coa parcel set {Ids.Short(task.Id)} repos --item <repo> --project multi), then resume the flow run to perform step 'worktree' again.",
            paused.Lever);
        Assert.Empty(await FieldSetsAsync(Multi, task.Id));
        Assert.Empty(ran);
    }

    [Theory]
    [InlineData(new[] { "three" }, "has no repo to act on: the task's 'repos' field names 'three', and project 'multi' has no such repo; it has 'one', 'two'.")]
    [InlineData(new[] { "one", "two" }, "acts on one repo, and the task's 'repos' field names 2: 'one', 'two'.")]
    public async Task A_field_naming_a_repo_the_project_lacks_or_more_than_one_repo_pauses_naming_the_field(string[] repos, string what)
    {
        await RegisterMultiAsync();
        Parcel task = await node.TaskAsync("Misnamed", Multi);
        await node.Parcels.SetFieldAsync(Principal.LocalOwner, Multi, task.Id, SoftwareSettings.ReposField, FieldValue.OfItems(repos), None);

        foreach ((string step, string systemStep) in new[]
        {
            ("worktree", SoftwareSteps.Worktree), ("review-diff", SoftwareSteps.ReviewDiff), ("open-pr", SoftwareSteps.OpenPr),
            ("gated-merge", SoftwareSteps.GatedMerge), ("rebase", SoftwareSteps.Rebase),
        })
        {
            (Guid flowRunId, Guid dispatchId) = await node.HeldAsync(task.Id, step, Multi);
            SystemStepAnswer.Paused paused = Paused(await node.DispatchAsync(systemStep, task.Id, flowRunId, dispatchId, Multi));
            await node.StopAsync(flowRunId, Multi);

            Assert.Equal($"Step '{step}' {what}", paused.Reason);
            Assert.Contains("coa parcel set", paused.Lever, StringComparison.Ordinal);
        }

        // no step ran anything; each stop's delivery lists the worktrees of the project's clones
        Assert.All(runner.Commands, c => Assert.True(c.IsGit("worktree", "list"), c.Display));
    }

    [Theory]
    [InlineData(null, "has no repo to act on: project 'empty' has no repos, and parcel {0}'s type version declares no 'repos' field.")]
    [InlineData(new string[0], "has no repo to act on: project 'empty' has no repos, and the task's 'repos' field names none.")]
    [InlineData(new[] { "one" }, "has no repo to act on: the task's 'repos' field names 'one', and project 'empty' has no repos.")]
    [InlineData(new[] { "one", "two" }, "acts on one repo, and the task's 'repos' field names 2: 'one', 'two'; project 'empty' has no repos.")]
    public async Task In_a_project_with_no_repos_every_step_that_acts_on_a_repo_pauses_saying_so_with_a_lever_to_stop_the_flow_run(string[]? repos, string what)
    {
        const string empty = "empty";
        await RegisterEmptyAsync(empty);
        if (repos is null)
        {
            await Publishing.TypeAsync(node.Daemon, empty, SoftwareTypes.UnownedTask);
        }

        Parcel task = await node.TaskAsync("Nowhere to work", empty);
        Assert.Equal(repos is null, task.TypeHash == SoftwareTypes.UnownedTask.Hash);
        if (repos is { Length: > 0 })
        {
            await node.Parcels.SetFieldAsync(Principal.LocalOwner, empty, task.Id, SoftwareSettings.ReposField, FieldValue.OfItems(repos), None);
        }

        IEnumerable<(string Step, string SystemStep)> steps =
        [
            ("worktree", SoftwareSteps.Worktree), ("review-diff", SoftwareSteps.ReviewDiff), ("open-pr", SoftwareSteps.OpenPr),
            ("gated-merge", SoftwareSteps.GatedMerge), ("rebase", SoftwareSteps.Rebase),
        ];

        // The checkout step answers done for a parcel whose type version declares no repos field, so it pauses only where the field is declared.
        foreach ((string step, string systemStep) in repos is null ? steps : [.. steps, ("checkout", SoftwareSteps.Checkout)])
        {
            (Guid flowRunId, Guid dispatchId) = await node.HeldAsync(task.Id, step, empty);
            SystemStepAnswer.Paused paused = Paused(await node.DispatchAsync(systemStep, task.Id, flowRunId, dispatchId, empty));
            await node.StopAsync(flowRunId, empty);

            Assert.Equal($"Step '{step}' {string.Format(System.Globalization.CultureInfo.InvariantCulture, what, Ids.Short(task.Id))}", paused.Reason);
            Assert.Equal(
                $"Stop the flow run; project 'empty' has no repo to act on, so performing step '{step}' again would pause the same way.",
                paused.Lever);
        }

        // no step wrote the field; the only set is the test's own
        Assert.Equal(repos is { Length: > 0 } ? 1 : 0, (await FieldSetsAsync(empty, task.Id)).Count);
    }

    [Fact]
    public async Task A_repo_with_no_primary_branch_on_a_remote_reporting_no_default_pauses_naming_the_setting_and_the_command_that_sets_it()
    {
        await node.Projects.AddAsync(Principal.LocalOwner, "bare", RegisteredProjects.Remote, [], None);
        await Publishing.FlowAsync(node.Daemon, "bare", SoftwareNode.Steps);
        runner.ForgetCommands();
        Parcel task = await node.TaskAsync("No branch", "bare");

        (SystemStepAnswer answer, IReadOnlyList<CommandLine> ran) = await WorktreeAsync(task.Id, "bare");
        SystemStepAnswer.Paused paused = Paused(answer);

        Assert.Equal("Step 'worktree' has no primary branch for repo 'repo': the software module's setting 'primary-branch' names none for it in project 'bare', and the repo's remote reports no default branch: its HEAD names no branch.", paused.Reason);
        Assert.Equal(
            """Give the software module's setting 'primary-branch' a value in project 'bare' (coa project module set bare software primary-branch '{"repo":"<branch>"}'), then resume the flow run to perform step 'worktree' again.""",
            paused.Lever);
        // the step only asked the remote, through the clone, for its default branch
        Assert.Equal(
            ["rev-parse --is-bare-repository", "ls-remote --symref origin HEAD"],
            ran.Select(c => string.Join(' ', c.GitArguments())));
        Assert.All(ran, c => Assert.Equal(node.Home.ProjectClonePath("bare"), c.GitDirectory()));
    }

    [Fact]
    public async Task The_worktree_gates_open_pr_and_rebase_steps_run_in_a_project_that_names_no_required_checks()
    {
        await node.Projects.AddAsync(Principal.LocalOwner, "unchecked", RegisteredProjects.Remote, RegisteredProjects.BranchOnly, None);
        await Publishing.FlowAsync(node.Daemon, "unchecked", SoftwareNode.Steps);
        Parcel task = await node.TaskAsync("Unchecked", "unchecked");

        foreach ((string step, string verdict) in new[] { ("worktree", "done"), ("gates", "done"), ("open-pr", "opened") })
        {
            (Guid flowRunId, Guid dispatchId) = await node.HeldAsync(task.Id, step, "unchecked");
            SystemStepAnswer answer = await node.DispatchAsync(SoftwareSteps.Canonical(step), task.Id, flowRunId, dispatchId, "unchecked");
            await node.StopAsync(flowRunId, "unchecked");

            Assert.Equal(verdict, Done(answer).GetProperty("verdict").GetString());
        }

        // The rebase reads the head an open-pr result recorded in its flow run's chain, recorded here by hand.
        FlowRun rebasing = await node.FlowRuns.StartAsync(Principal.LocalOwner, "unchecked", task.Id, SoftwareNode.Steps.Name, None);
        await node.FlowRuns.StartStepAsync(Principal.LocalOwner, "unchecked", rebasing.Id, "open-pr", None);
        JsonElement opened = JsonSerializer.SerializeToElement(new { verdict = "opened", systemStep = SoftwareSteps.OpenPr, number = 17, url = "https://github.com/example/repo/pull/17", head = ScriptedCommandRunner.PrimaryHead });
        await node.FlowRuns.RecordResultAsync(Principal.LocalOwner, "unchecked", rebasing.Id, "open-pr", SoftwareSteps.OpenPr, opened, None);
        await node.FlowRuns.StartStepAsync(Principal.LocalOwner, "unchecked", rebasing.Id, "rebase", None);
        string clone = node.Home.ProjectClonePath("unchecked");
        string branch = ProjectClones.BranchOf(task.Id);
        runner.AddWorktree(clone, node.Home.FlowRunWorkPath("unchecked", rebasing.Id), branch, ScriptedCommandRunner.PrimaryHead);
        runner.SetRemoteBranch(clone, branch, ScriptedCommandRunner.PrimaryHead);
        runner.SetTrackingRef(clone, ProjectClones.TrackingRefOf(branch), ScriptedCommandRunner.PrimaryHead);

        Assert.Equal("done", Done(await node.DispatchAsync(SoftwareSteps.Rebase, task.Id, rebasing.Id, project: "unchecked")).GetProperty("verdict").GetString());
    }

    /// <summary>
    /// Registers <see cref="Multi"/> with a record holding two repos, written straight to the store, as no
    /// command yet adds a second repo, and has the core make a clone of each, as the next start would.
    /// </summary>
    private async Task RegisterMultiAsync()
    {
        var registered = new ProjectRegistered(Ids.New(), Multi, [new ProjectRepo("one", One), new ProjectRepo("two", Two)], Principal.LocalOwner.Id, DateTimeOffset.UtcNow);
        Coanda.Core.Projects.Project project = Coanda.Core.Projects.Project.Create(registered);
        ProjectModulesSet on = ProjectDecider.SetModules(Multi, project, [SoftwareSteps.Module], Principal.LocalOwner.Id, registered.RegisteredAt);
        await using (IDocumentSession session = node.Store.LightweightSession(Multi))
        {
            session.Events.StartStream<Coanda.Core.Projects.Project>(registered.ProjectId, registered, on);
            await session.SaveChangesAsync(None);
        }

        await node.Services.GetRequiredService<RepoClones>().EnsureAsync(project, None);
        Assert.True(Directory.Exists(node.Home.ProjectClonePath(Multi, "one")));
        Assert.True(Directory.Exists(node.Home.ProjectClonePath(Multi, "two")));
        runner.ForgetCommands();

        await node.SetAsync(Multi, SoftwareSettings.PrimaryBranch, new Dictionary<string, string> { ["one"] = "main", ["two"] = "trunk" });
        await node.SetAsync(Multi, SoftwareSettings.RequiredChecks, new[] { RegisteredProjects.RequiredCheck });
        await Publishing.FlowAsync(node.Daemon, Multi, SoftwareNode.Steps);
    }

    /// <summary>
    /// Registers <paramref name="project"/> with a record holding no repos, written straight to the store as a
    /// registration made without a repo, with the software module switched on and the steps flow published.
    /// </summary>
    private async Task RegisterEmptyAsync(string project)
    {
        var registered = new ProjectRegistered(Ids.New(), project, [], Principal.LocalOwner.Id, DateTimeOffset.UtcNow);
        Coanda.Core.Projects.Project created = Coanda.Core.Projects.Project.Create(registered);
        ProjectModulesSet on = ProjectDecider.SetModules(project, created, [SoftwareSteps.Module], Principal.LocalOwner.Id, registered.RegisteredAt);
        await using (IDocumentSession session = node.Store.LightweightSession(project))
        {
            session.Events.StartStream<Coanda.Core.Projects.Project>(registered.ProjectId, registered, on);
            await session.SaveChangesAsync(None);
        }

        await Publishing.FlowAsync(node.Daemon, project, SoftwareNode.Steps);
    }

    /// <summary>
    /// Dispatches the worktree step on a held flow run and stops the flow run, returning the step's answer and
    /// the commands run by the time the dispatch returned. The snapshot is taken before the stop, because the
    /// software module handles the stop in the background through its feed and lists the worktrees of every
    /// clone the project has, which would otherwise reach the runner's commands at no fixed point.
    /// </summary>
    private async Task<(SystemStepAnswer Answer, IReadOnlyList<CommandLine> Ran)> WorktreeAsync(Guid parcelId, string project = Project)
    {
        (Guid flowRunId, Guid dispatchId) = await node.HeldAsync(parcelId, "worktree", project);
        SystemStepAnswer answer = await node.DispatchAsync(SoftwareSteps.Worktree, parcelId, flowRunId, dispatchId, project);
        IReadOnlyList<CommandLine> ran = runner.Commands;
        await node.StopAsync(flowRunId, project);
        return (answer, ran);
    }

    private async Task<Parcel> ShowAsync(string project, Guid parcelId) =>
        await node.Parcels.ShowAsync(Principal.LocalOwner, project, parcelId, None) ?? throw new InvalidOperationException("No such parcel.");

    private async Task<IReadOnlyList<ParcelFieldSet>> FieldSetsAsync(string project, Guid parcelId)
    {
        await using IQuerySession session = node.Store.QuerySession(project);
        IReadOnlyList<IEvent> events = await session.Events.FetchStreamAsync(parcelId, token: None);
        return [.. events.Select(e => e.Data).OfType<ParcelFieldSet>().Where(s => s.Field == SoftwareSettings.ReposField)];
    }

    private static JsonElement Done(SystemStepAnswer answer) => Assert.IsType<SystemStepAnswer.Done>(answer).Result;

    private static SystemStepAnswer.Paused Paused(SystemStepAnswer answer) => Assert.IsType<SystemStepAnswer.Paused>(answer);
}
