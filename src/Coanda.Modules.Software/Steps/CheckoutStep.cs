using Coanda.Modules.Software.Repositories;
using Coanda.Sdk.Client;
using Coanda.Sdk.Contract;

namespace Coanda.Modules.Software.Steps;

/// <summary>
/// Makes the flow run's work path, where its agent steps run and which the dispatch carries, a read-only
/// checkout of the repo the parcel works in (<see cref="StepTargets.TargetAsync"/>): a git worktree of
/// the core's clone with a detached head at the commit the remote's primary branch holds as the step
/// runs, with no branch and no ownership record, made with no hook and no filter run
/// (<see cref="ProjectClones.CheckOutPrimaryAsync"/>). It answers done with the <c>head</c> checked out.
/// "Read-only" names what the checkout lacks; the files are writable, and the agent's tool list is what
/// keeps a session from writing them. The checkout is removed at the flow run's end or stop by the
/// module's removal of the worktree at a flow run's work path, which looks at no branch. A project the
/// core shows no record of, or a refusal (a fetch of the primary branch that fails, a commit tracking
/// <c>.coanda</c> in any letter case or files under it, a work path holding a worktree on a branch, no
/// clone at the clone's path, or something there that is no repository), pauses with the perform-again
/// lever; any other failing git command throws, and the core pauses quoting it. A parcel whose type
/// version declares no repos field (an idea, which names no repo) in a project that does not have exactly
/// one repo has no repo to check out and nothing a person could set to name one, so the step answers done
/// with a <c>reason</c> in place of a <c>head</c> and makes no checkout, and the flow run's agent works in an empty work path, as
/// it did before discovery had a checkout.
/// </summary>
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
            return Results.DoneWith(
                Name,
                ("reason", $"project '{project.Name}' has {project.Repos.Count} repos, and the parcel's type version declares no '{SoftwareSettings.ReposField}' field to name one"));
        }

        if ((await StepTargets.TargetAsync(context, project, clones, cancellationToken)).Lacks(out RepoTarget? target, out DispatchAnswer? pause))
        {
            return pause;
        }

        ReadOnlyCheckout checkout = await clones.CheckOutPrimaryAsync(target, context.Request.WorkPath, cancellationToken);
        return checkout switch
        {
            ReadOnlyCheckout.Ready ready => Results.DoneWith(Name, ("head", ready.Head)),
            ReadOnlyCheckout.Refused refused => await context.PerformAgainAsync($"made no checkout: {refused.Reason}", cancellationToken),
            _ => throw new InvalidOperationException($"A checkout ended in a way the checkout step does not know: {checkout.GetType().Name}."),
        };
    }
}
