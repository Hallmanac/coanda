using System.Text.Json.Nodes;
using Coanda.Modules.Software.Repositories;
using Coanda.Sdk.Client;
using Coanda.Sdk.Contract;
using Coanda.Sdk.Repositories;

namespace Coanda.Modules.Software.Steps;

/// <summary>
/// Gives the flow run's work path, where its agent steps run and which the dispatch carries, a read-only
/// checkout of the code: a git worktree of the core's clone with a detached head at the commit the
/// remote's primary branch holds as the step runs, with no branch and no ownership record, made with no
/// hook and no filter run (<see cref="ProjectClones.CheckOutPrimaryAsync"/>). The work path is itself the
/// checkout of the repo the parcel works in (<see cref="StepTargets.TargetAsync"/>), and the step answers
/// done with the <c>head</c> checked out, except for a parcel whose type version declares no repos field
/// (an idea, which names no repo) in a project with two or more repos: there the work path holds one
/// folder per repo, named exactly as the repo, each a checkout of that repo's primary branch made the
/// same way, and the step answers done with the <c>heads</c>, each repo's commit by its name, only once
/// every repo is checked out. Such a parcel in a project with no repos has nothing to check out, so the
/// step answers done with a <c>reason</c> and makes no checkout.
/// <para>
/// The step's first visit in a flow run, on its first performance and on every performance again, answers a
/// checkout already complete at the work path with its commit as it stands, without fetching, so a step
/// dispatched again is safe and an unreachable remote does not pause a checkout already made. A later visit
/// of the step in the same flow run (a dispatch whose visit is greater than 1, as the refine flow's recheck
/// makes) fetches the primary branch on every performance, its first and every one again, and never answers a
/// checkout already at the work path without fetching: once the fetched commit has passed the checks below,
/// the checkout standing there is removed and made again at that commit, so a recheck reads the primary
/// branch as it stands when the recheck runs. A later visit for a task whose repos field a person changed
/// during a pause first removes the work path's worktree from the clone of the repo the field named before.
/// </para>
/// </summary>
/// <remarks>
/// "Read-only" names what a checkout lacks; the files are writable, and the agent's tool list is what
/// keeps a session from writing them. Every checkout is removed at the flow run's end or stop, and by the
/// module's start sweep, which remove each worktree a clone lists at a flow run's work path or directly
/// under it and look at no branch. A project the core shows no record of, or a refusal (a fetch of the
/// primary branch that fails, a commit tracking <c>.coanda</c> in any letter case or files under it, a work
/// path holding a worktree on a branch, no clone at the clone's path, or something there that is no
/// repository), pauses with the perform-again lever; with several repos the pause names the repo, a
/// performance again of a first visit keeps each checkout already complete (one of a later visit makes each
/// again at the commit it fetches), and no primary branch known for a repo pauses
/// with the primary-branch setting's lever. A repo whose name cannot be a folder of the work path (one that
/// is not a plain directory name, begins with a dot, or equals another repo's name when letter case is
/// ignored) pauses before any git command runs, with a lever that stops the flow run, since a repo's name
/// does not change. Any other failing git command throws, and the core pauses quoting it.
/// </remarks>
public sealed class CheckoutStep(ProjectClones clones) : ISoftwareStep
{
    public string Name => SoftwareSteps.Checkout;

    public async Task<DispatchAnswer> DispatchAsync(StepContext context, CancellationToken cancellationToken)
    {
        CoreProject project;
        try
        {
            project = await context.Core.ProjectAsync(context.Request.Project, cancellationToken);
        }
        catch (CoreApiException missing)
        {
            return await context.PerformAgainAsync($"has no repository to check out: {missing.Message}", cancellationToken);
        }

        if (project.Repos.Count != 1 && !StepTargets.DeclaresRepos(await context.ParcelAsync(cancellationToken)))
        {
            return project.Repos.Count == 0
                ? Results.DoneWith(
                    Name,
                    ("reason", $"project '{project.Name}' has 0 repos, and the parcel's type version declares no '{SoftwareSettings.ReposField}' field to name one"))
                : await CheckOutEachAsync(context, project, cancellationToken);
        }

        if ((await StepTargets.TargetAsync(context, project, clones, cancellationToken)).Lacks(out RepoTarget? target, out DispatchAnswer? pause))
        {
            return pause;
        }

        ReadOnlyCheckout checkout = await clones.CheckOutPrimaryAsync(target, context.Request.WorkPath, Refreshes(context), cancellationToken);
        return checkout switch
        {
            ReadOnlyCheckout.Ready ready => Results.DoneWith(Name, ("head", ready.Head)),
            ReadOnlyCheckout.Refused refused => await context.PerformAgainAsync($"made no checkout: {refused.Reason}", cancellationToken),
            _ => throw new InvalidOperationException($"A checkout ended in a way the checkout step does not know: {checkout.GetType().Name}."),
        };
    }

    /// <summary>
    /// Whether the dispatch is of a later visit of the step in its flow run, which fetches the primary branch
    /// and makes each checkout again at the fetched commit, rather than its first visit, which keeps a
    /// checkout already complete. The visit is the same for every performance of one visit, a performance
    /// again included, and grows only when the flow run enters the step again, as the refine flow's recheck does.
    /// </summary>
    private static bool Refreshes(StepContext context) => context.Request.Visit > 1;

    /// <summary>
    /// Checks every repo of <paramref name="project"/> out into the folder of the work path named after
    /// it, in the order the project holds them, once every name has been found usable as a folder, and
    /// answers the commit each holds; the first that cannot be checked out pauses naming its repo.
    /// </summary>
    private async Task<DispatchAnswer> CheckOutEachAsync(StepContext context, CoreProject project, CancellationToken cancellationToken)
    {
        if (UnusableName(project) is { } unusable)
        {
            return await context.PausedAsync(unusable, Levers.RepoNameUnusable, cancellationToken);
        }

        var heads = new JsonObject();
        foreach (CoreRepo repo in project.Repos)
        {
            if ((await StepTargets.TargetOfAsync(context, project, repo, clones, cancellationToken)).Lacks(out RepoTarget? target, out DispatchAnswer? pause))
            {
                return pause;
            }

            ReadOnlyCheckout checkout = await clones.CheckOutPrimaryAsync(target, Path.Combine(context.Request.WorkPath, repo.Name), Refreshes(context), cancellationToken);
            switch (checkout)
            {
                case ReadOnlyCheckout.Ready ready:
                    heads[repo.Name] = ready.Head;
                    break;
                case ReadOnlyCheckout.Refused refused:
                    return await context.PerformAgainAsync($"made no checkout of repo '{repo.Name}': {refused.Reason}", cancellationToken);
                default:
                    throw new InvalidOperationException($"A checkout ended in a way the checkout step does not know: {checkout.GetType().Name}.");
            }
        }

        return Results.DoneWith(Name, ("heads", heads));
    }

    /// <summary>
    /// Why the first of the project's repos whose name cannot be a folder of the work path cannot be one,
    /// or null when every name can: a name that is not a plain directory name, one beginning with a dot,
    /// which the work path's own <c>.coanda</c> folder is, and one equal to an earlier repo's name when letter
    /// case is ignored, which a file system that ignores it would give the same folder.
    /// </summary>
    private static string? UnusableName(CoreProject project)
    {
        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (CoreRepo repo in project.Repos)
        {
            string? why = repo.Name switch
            {
                _ when !RepoLayout.IsPlain(repo.Name) => "is not a plain directory name",
                _ when repo.Name.StartsWith('.') => "begins with a dot, as the work path's own '.coanda' folder does",
                _ when seen.TryGetValue(repo.Name, out string? other) => $"differs from repo '{other}' only in letter case, so the two would share one folder where letter case is ignored",
                _ => null,
            };
            if (why is not null)
            {
                return $"checked out no repo: project '{project.Name}' has {project.Repos.Count} repos, each checked out into a folder of the work path named after it, and the name of repo '{repo.Name}' {why}.";
            }

            seen.Add(repo.Name, repo.Name);
        }

        return null;
    }
}
