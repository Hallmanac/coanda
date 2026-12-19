using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using Coanda.Modules.Software.Steps;
using Coanda.Sdk.Commands;
using Coanda.Sdk.Repositories;
using Microsoft.Extensions.Logging;

namespace Coanda.Modules.Software.Repositories;

/// <summary>What checking a flow run's worktree out came to: ready on its branch at a head, or refused with a reason.</summary>
public abstract record Checkout
{
    private Checkout()
    {
    }

    /// <summary>The flow run's work path is a worktree on <paramref name="Branch"/>, with <paramref name="Head"/> checked out.</summary>
    public sealed record Ready(string Branch, string Head) : Checkout;

    /// <summary>The worktree was not made, for <paramref name="Reason"/>; nothing was created.</summary>
    public sealed record Refused(string Reason) : Checkout;
}

/// <summary>What checking the primary branch out read-only came to: ready at a commit, or refused with a reason.</summary>
public abstract record ReadOnlyCheckout
{
    private ReadOnlyCheckout()
    {
    }

    /// <summary>The flow run's work path is a worktree with a detached head at <paramref name="Head"/>, on no branch.</summary>
    public sealed record Ready(string Head) : ReadOnlyCheckout;

    /// <summary>
    /// No checkout was made, for <paramref name="Reason"/>. A worktree on a branch found at the work path, whether
    /// this clone or another clone of the project lists it, is left as it is. A later visit that is refused leaves
    /// the earlier checkout at the work path where it stands. A refusal for a clone the module cannot use leaves
    /// whatever stands at the work path (<see cref="ProjectClones.CheckOutPrimaryAsync"/>).
    /// </summary>
    public sealed record Refused(string Reason) : ReadOnlyCheckout;
}

/// <summary>What checking a pull request's head out for review came to: ready with its diff and log, or refused with a reason.</summary>
public abstract record PullRequestCheckout
{
    private PullRequestCheckout()
    {
    }

    /// <summary>
    /// The flow run's work path is a worktree with a detached head at <paramref name="Head"/>, on no branch;
    /// <paramref name="Diff"/> is the diff from <paramref name="Base"/>, the merge base of that head and the
    /// pull request's base branch as just fetched, to the head, and <paramref name="Log"/> lists the commits
    /// reachable from the head and not from that merge base (<see cref="ProjectClones.PullRequestLogFormat"/>).
    /// </summary>
    public sealed record Ready(string Head, string Base, string Diff, string Log) : PullRequestCheckout;

    /// <summary>
    /// No diff or log was produced, for <paramref name="Reason"/>. No worktree is left at the work path,
    /// unless the reason is a clone the module cannot use, a worktree on a branch at the work path, which is
    /// left as it is, or a diff or log that could not be produced from the checkout made.
    /// </summary>
    public sealed record Refused(string Reason) : PullRequestCheckout;
}

/// <summary>
/// What pushing a flow run's branch came to: pushed at a head, or not pushed, because the worktree held
/// changes, a commit the push would send tracks <c>.coanda</c>, the branch's head is not the head the push
/// was told to expect, the lease refused it, git failed it, or the repo has no clone the module can use.
/// </summary>
public abstract record Push
{
    private Push()
    {
    }

    /// <summary>The remote's branch holds <paramref name="Head"/>, and so does the clone's remote-tracking ref for it.</summary>
    public sealed record Pushed(string Head) : Push;

    /// <summary>Nothing was pushed, because the worktree holds the changes <paramref name="Changes"/> lists, which git status reports.</summary>
    public sealed record Unclean(IReadOnlyList<string> Changes) : Push;

    /// <summary>
    /// Nothing was pushed, because the branch's head, or a commit the push would send with it that none of
    /// origin's remote-tracking refs in the clone reaches, tracks <c>.coanda</c> in any letter case, or files under it;
    /// <paramref name="Reason"/> names the commit and a count and a few of those paths.
    /// </summary>
    public sealed record TracksCoanda(string Reason) : Push;

    /// <summary>
    /// Nothing was pushed, because the branch's head, <paramref name="Head"/>, the commit the push would
    /// have sent, is not <paramref name="Expected"/>, the head the push was told to expect.
    /// </summary>
    public sealed record Unexpected(string Head, string Expected) : Push;

    /// <summary>Git refused the push because the remote's branch did not hold what the lease expected: someone else updated it.</summary>
    public sealed record Stale(string Reason) : Push;

    /// <summary>The push failed or was rejected for <paramref name="Reason"/>, which quotes git with any URL's user information removed.</summary>
    public sealed record Failed(string Reason) : Push;

    /// <summary>Nothing was pushed, because the repo has no clone the module can use, for <paramref name="Reason"/> (<see cref="ProjectClones.UnusableAsync"/>).</summary>
    public sealed record NoClone(string Reason) : Push;
}

/// <summary>What diffing a flow run's worktree for review came to: the diff between two commits, or no diff, with a reason.</summary>
public abstract record ReviewDiff
{
    private ReviewDiff()
    {
    }

    /// <summary>
    /// <paramref name="Text"/> is the whole diff from <paramref name="Base"/>, the merge base of the
    /// worktree's head and the primary branch as just fetched, to <paramref name="Head"/>, the worktree's head.
    /// </summary>
    public sealed record Produced(string Base, string Head, string Text) : ReviewDiff;

    /// <summary>No diff was produced, for <paramref name="Reason"/>, which quotes git with any URL's user information removed.</summary>
    public sealed record Unproduced(string Reason) : ReviewDiff;
}

/// <summary>What rebasing a flow run's branch came to: pushed at a new head, or not pushed, for one of seven reasons.</summary>
public abstract record Rebase
{
    private Rebase()
    {
    }

    /// <summary>
    /// The remote's branch, the clone's branch checked out in the worktree, and the clone's
    /// remote-tracking ref for it all hold <paramref name="Head"/>, the rebased commit.
    /// </summary>
    public sealed record Pushed(string Head) : Rebase;

    /// <summary>
    /// Nothing was checked out, rebased, noted, or pushed, because git, asked in the flow run's worktree,
    /// cannot determine a committer identity for the commits a rebase makes; <paramref name="Reason"/>
    /// quotes its refusal.
    /// </summary>
    public sealed record NoIdentity(string Reason) : Rebase;

    /// <summary>Nothing was fetched, rebased, or pushed, because the worktree holds the changes <paramref name="Changes"/> lists.</summary>
    public sealed record Unclean(IReadOnlyList<string> Changes) : Rebase;

    /// <summary>
    /// Nothing was fetched, rebased, or pushed, because the branch's tip, <paramref name="Tip"/>, is
    /// not the recorded head and the remote's branch, at <paramref name="Remote"/> (empty when it has
    /// none), is no commit an earlier performance noted and pushed.
    /// </summary>
    public sealed record Moved(string Tip, string Remote) : Rebase;

    /// <summary>
    /// The rebase stopped on a conflict at <paramref name="Commit"/>, where git reports
    /// <paramref name="Paths"/> unmerged; it was aborted and the branch checked out again at the recorded head.
    /// </summary>
    public sealed record Conflict(string Commit, IReadOnlyList<string> Paths) : Rebase;

    /// <summary>Git refused the push because the remote's branch did not hold the recorded head: someone else updated it.</summary>
    public sealed record Stale(string Reason) : Rebase;

    /// <summary>The push failed or was rejected for <paramref name="Reason"/>, which quotes git with any URL's user information removed.</summary>
    public sealed record Failed(string Reason) : Rebase;

    /// <summary>Nothing was rebased or pushed, because the repo has no clone the module can use, for <paramref name="Reason"/> (<see cref="ProjectClones.UnusableAsync"/>).</summary>
    public sealed record NoClone(string Reason) : Rebase;
}

/// <summary>What reading a repo's default branch from its remote came to: a branch the module acts on, none it accepts, or no answer from the remote.</summary>
public abstract record DefaultBranch
{
    private DefaultBranch()
    {
    }

    /// <summary>The remote reports <paramref name="Branch"/> as its default branch, a name <see cref="ProjectClones.Accepts"/> holds acceptable.</summary>
    public sealed record Named(string Branch) : DefaultBranch;

    /// <summary>The remote answered, and reports no default branch the module acts on, for <paramref name="Reason"/>.</summary>
    public sealed record Unnamed(string Reason) : DefaultBranch;

    /// <summary>The remote could not be asked, or did not answer, for <paramref name="Reason"/>, which quotes git with any URL's user information removed.</summary>
    public sealed record Unreached(string Reason) : DefaultBranch;
}

/// <summary>
/// A flow run as the worktree step reads it when its worktree may hold the parcel's branch: its status
/// as the core names it (running, paused, ended, or stopped), and the work path the core gives it, null
/// when it gives none.
/// </summary>
public sealed record WorktreeHolder(string Status, string? WorkPath);

/// <summary>
/// What the worktree step reads of the flow runs on the node when another worktree holds the parcel's
/// branch: a flow run as the core shows it (null when the core holds no such flow run), and a wait that
/// completes once nothing of the core's runs for an ended or stopped flow run any more: when its ended or
/// stopped feed delivery reaches the module, or when the core shows it no longer working
/// (<see cref="Steps.WorktreeStep"/>).
/// </summary>
public sealed record WorktreeHolders(
    Func<Guid, CancellationToken, Task<WorktreeHolder?>> Of,
    Func<Guid, CancellationToken, Task> EndReached);

/// <summary>
/// The flow runs' worktrees, cut from the core's clones of the projects' repos. The core makes and holds
/// one bare clone per repo, at <c>projects/&lt;project&gt;/repos/&lt;repo&gt;</c> under the node home
/// (<see cref="RepoLayout.ClonePath"/>), with the repo's remote named <see cref="Git.Remote"/>, so the
/// remote's branches are kept only as remote-tracking refs and the only local branches are the ones the
/// worktree step creates. The module finds a repo's clone by that layout and makes none: a clone that
/// is missing, or is not a repository, refuses the step (<see cref="UnusableAsync"/>). A flow run's
/// worktree is cut at the work path its dispatch carries, and a worktree the module did not cut is told
/// from a flow run's by the work path the core shows for that flow run. Every git command of the module's
/// against one clone runs one at a time, across all of the project's flow runs.
/// </summary>
/// <remarks>
/// A flow run's branch is <c>coanda/&lt;short parcel id&gt;</c>, and the parcel that owns it is recorded
/// in the clone's configuration as <c>branch.&lt;branch&gt;.coandaParcel</c> before the branch is
/// created, so an interruption leaves a setting with no branch, never a branch with no owner. The
/// commit this node last pushed for the branch, by open-pr's push or the rebase's, is recorded beside it
/// as <c>branch.&lt;branch&gt;.coandaPushed</c> once the push has succeeded. A clone's configuration is
/// never pushed or replicated, so that record is this node's own and survives a restart; the head a
/// parcel's flow runs record as pushed may be another node's push, and is not read for it. The
/// clone's <c>info/exclude</c>, which every worktree of it shares, holds <see cref="ExcludeLine"/>,
/// so the daemon's own files at a worktree's root are invisible to git there.
/// </remarks>
public sealed class ProjectClones(string homePath, ICommandRunner runner, ILogger<ProjectClones> logger)
{
    /// <summary>The line in the clone's <c>info/exclude</c> that hides the daemon's directory at each worktree's root.</summary>
    public const string ExcludeLine = "/.coanda/";

    /// <summary>The setting, under a branch's section of the clone's configuration, naming the parcel that owns it.</summary>
    public const string OwnerSetting = "coandaParcel";

    /// <summary>The setting, under a branch's section of the clone's configuration, holding the commit this node last pushed for it.</summary>
    public const string PushedSetting = "coandaPushed";

    /// <summary>
    /// The reason a read-only checkout's worktree is locked with from its add until its files are all
    /// written, so a worktree still locked is one whose making was interrupted.
    /// </summary>
    public const string PopulatingReason = "coanda read-only checkout being written";

    /// <summary>How <c>git ls-remote --symref</c> begins the line naming the ref a symbolic ref points at.</summary>
    private const string SymbolicPrefix = "ref: ";

    private const string BranchPrefix = "refs/heads/";

    private readonly Git git = new(runner);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> locks = new(StringComparer.Ordinal);

    /// <summary>Where the core keeps its clone of the repo <paramref name="target"/> acts on.</summary>
    public string ClonePathOf(RepoTarget target) => RepoLayout.ClonePath(homePath, target.Project, target.Repo);

    /// <summary>The branch a parcel's flow runs work on.</summary>
    public static string BranchOf(Guid parcelId) => $"coanda/{ShortId.Of(parcelId)}";

    /// <summary>The configuration key naming the parcel that owns <paramref name="branch"/>.</summary>
    public static string OwnerKeyOf(string branch) => $"branch.{branch}.{OwnerSetting}";

    /// <summary>The configuration key holding the commit this node last pushed for <paramref name="branch"/>.</summary>
    public static string PushedKeyOf(string branch) => $"branch.{branch}.{PushedSetting}";

    /// <summary>
    /// Makes the flow run's work path, <paramref name="workPath"/>, the one its dispatch carries, a
    /// worktree of the repo's clone on the parcel's branch. A clone that is missing or is not a
    /// repository refuses the checkout and makes nothing (<see cref="UnusableAsync"/>). A work
    /// path that already holds it is answered as it stands. Otherwise the remote's branch of that
    /// name is fetched first, so the clone's remote-tracking ref for it, which the push's lease
    /// expects, holds what the remote holds now, or is deleted when the remote has no such branch.
    /// A branch the clone does not hold is cut from the remote's branch when there is one, and from
    /// the primary branch as a fetch brings it when there is not. One it holds, which an earlier flow run
    /// on the parcel created, moves forward to the remote's branch when that contains it, so commits
    /// someone added on the remote are built on rather than refused at the push. When each has
    /// commits the other does not, and the remote's branch is the commit this node last pushed for
    /// the parcel (<see cref="PushedKeyOf"/>), the divergence is a local rewrite (a person's rebase,
    /// say) and the branch is checked out as it stands; when the remote's is any other commit, or this
    /// node holds no record of a push for the branch, the checkout is refused naming how to reconcile
    /// them. A head the parcel's flow runs record as pushed is never read for this, because another
    /// node may have pushed it.
    /// </summary>
    /// <remarks>
    /// A branch another worktree has checked out is taken over when that worktree is at the work path the
    /// core gives a flow run <paramref name="holders"/> reports ended or stopped, as a build flow run before a merge flow run
    /// can be while its removal is still pending: the clone's turn is given back until nothing the core runs
    /// for that flow run is still running, which its end reaching the module through the feed or the core
    /// showing it no longer working tells, and then, in one turn, the worktree is listed again, the holding one removed as
    /// its end's delivery would, and the branch checked out here. A later removal of the ended flow run's
    /// worktree works by that flow run's own work path and finds nothing there. A branch held by a live
    /// flow run's worktree, or by one at a path that is not the work path the core gives the flow run its
    /// last segment names, or whose flow run the core does not hold, is refused naming it. A failing git command throws <see cref="GitCommandException"/>.
    /// </remarks>
    public async Task<Checkout> CheckOutAsync(
        RepoTarget project,
        Guid parcelId,
        Guid flowRunId,
        string workPath,
        WorktreeHolders holders,
        CancellationToken cancellationToken)
    {
        string clone = ClonePathOf(project);
        HashSet<Guid> reached = [];
        while (true)
        {
            Guid? waitFor;
            using (Held held = await LockAsync(clone, cancellationToken))
            {
                (Checkout? checkout, waitFor) = await CheckOutHeldAsync(project, parcelId, flowRunId, workPath, holders, reached, cancellationToken);
                if (checkout is not null)
                {
                    return checkout;
                }
            }

            // Outside the clone's turn: the holding flow run's end, if it arrives meanwhile, removes its worktree through it.
            Guid holder = waitFor ?? throw new InvalidOperationException("A checkout neither ended nor named a flow run to wait for.");
            await holders.EndReached(holder, cancellationToken);
            reached.Add(holder);
        }
    }

    /// <summary>
    /// <see cref="CheckOutAsync"/> within one turn at the clone: the checkout, or the ended or stopped
    /// flow run whose end must reach the module before its worktree is taken over, when it is not in
    /// <paramref name="reached"/> yet.
    /// </summary>
    private async Task<(Checkout? Checkout, Guid? WaitFor)> CheckOutHeldAsync(
        RepoTarget project,
        Guid parcelId,
        Guid flowRunId,
        string workPath,
        WorktreeHolders holders,
        HashSet<Guid> reached,
        CancellationToken cancellationToken)
    {
        string clone = ClonePathOf(project);
        string branch = BranchOf(parcelId);
        string reference = $"refs/heads/{branch}";

        if (await UnusableAsync(project, cancellationToken) is { } unusable)
        {
            return (new Checkout.Refused(unusable), null);
        }

        EnsureExcluded(clone);
        IReadOnlyList<ListedWorktree> listed = await ListAsync(clone, cancellationToken);
        ListedWorktree? here = listed.FirstOrDefault(w => !w.Bare && RealPath.Same(w.Path, workPath));
        if (here is { Stale: false, Head: { } checkedOut } && here.Branch == reference)
        {
            return (new Checkout.Ready(branch, checkedOut), null);
        }

        string tip = await RefAsync(clone, reference, cancellationToken);
        bool exists = tip.Length > 0;
        if (exists)
        {
            string owner = (await git.RunAsync(Git.Against(clone, "config", "--get", "--default", string.Empty, OwnerKeyOf(branch)), cancellationToken)).Trim();
            if (!string.Equals(owner, parcelId.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                string whose = owner.Length == 0 ? "names no parcel as its owner" : $"belongs to parcel {owner}";
                return (new Checkout.Refused(
                    $"Branch {branch} already exists in the node's clone of project '{project.Project}' and {whose}, so it is not checked out for parcel {parcelId}."), null);
            }
        }

        if (listed.FirstOrDefault(w => !w.Bare && !w.Stale && w.Branch == reference && !RealPath.Same(w.Path, workPath)) is { } holding)
        {
            Guid? holder = FlowRunNamedBy(holding.Path);
            WorktreeHolder? shown = holder is Guid id
                ? await holders.Of(id, cancellationToken)
                : null;

            // A worktree is a flow run's only at the work path the core gives that flow run.
            string? status = shown is { WorkPath: { } holderPath } && RealPath.Same(holding.Path, holderPath)
                ? shown.Status
                : null;
            switch (status)
            {
                case null:
                    return (new Checkout.Refused(
                        $"Branch {branch} is checked out in the worktree at {holding.Path}, which is no work path of a flow run the node holds, so it is not checked out here as well. Remove that worktree from the node's clone at {clone}, and the step checks the branch out."), null);
                case "running" or "paused":
                    return (new Checkout.Refused(
                        $"Branch {branch} is checked out in the worktree of flow run {holder}, which is still live, at {holding.Path}, so it is not checked out here as well. Once that flow run has ended or been stopped, the step takes its worktree over."), null);
            }

            Guid ended = holder.GetValueOrDefault();
            if (!reached.Contains(ended))
            {
                return (null, ended);
            }

            await DiscardAsync(clone, holding, ended, cancellationToken);
            logger.LogInformation(
                "Removed the worktree of flow run {FlowRun}, which has ended or been stopped, at {Path}, so flow run {Taker} can check out branch {Branch}.",
                ShortId.Of(ended), holding.Path, ShortId.Of(flowRunId), branch);
            listed = await ListAsync(clone, cancellationToken);
        }

        string remote = await FetchParcelBranchAsync(clone, branch, cancellationToken);
        string from;
        if (exists)
        {
            from = $"branch {branch}";
            if (remote.Length > 0 && remote != tip)
            {
                switch (await AncestryAsync(clone, tip, remote, cancellationToken))
                {
                    case Ancestry.Behind:
                        await git.RunAsync(Git.Against(clone, "update-ref", reference, remote, tip), cancellationToken);
                        tip = remote;
                        break;
                    case Ancestry.Diverged:
                        string lastPushed = await LastPushedAsync(clone, branch, cancellationToken);
                        if (!string.Equals(remote, lastPushed, StringComparison.Ordinal))
                        {
                            return (new Checkout.Refused(
                                $"Branch {branch} in the node's clone of project '{project.Project}' is at {tip}, and the remote's branch, at {remote}, has commits it does not, while it has commits the remote's does not, and the remote's is not the commit this node last pushed for the parcel, so neither can be brought onto the other without someone deciding which to keep. "
                                + $"Reconcile them by hand in {clone}, by moving {reference} to a commit that contains {remote}, or by deleting {reference} there to start again from the remote's branch, and the step checks it out."), null);
                        }

                        // The remote still holds what this node last pushed, so only the clone's branch
                        // was rewritten, as a person's rebase does; the push replaces the remote's.
                        logger.LogInformation(
                            "Branch {Branch} in the node's clone of project '{Project}' is at {Tip}, rewritten from {Remote}, the commit this node last pushed, which the remote still holds; it is checked out as it stands.",
                            branch, project.Project, tip, remote);
                        break;
                }
            }
        }
        else if (remote.Length > 0)
        {
            from = $"branch {branch} on the remote";
            tip = remote;
        }
        else
        {
            from = $"primary branch {project.PrimaryBranch}";
            tip = await FetchPrimaryAsync(clone, project.PrimaryBranch, cancellationToken);
        }

        if (await CoandaRefusalAsync(clone, tip, from, cancellationToken) is { } tracksCoanda)
        {
            return (new Checkout.Refused(tracksCoanda), null);
        }

        foreach (ListedWorktree stale in listed.Where(w => !w.Bare && w.Stale && (w.Branch == reference || RealPath.Same(w.Path, workPath))))
        {
            await RemoveEntryAsync(clone, stale, cancellationToken);
        }

        if (!exists)
        {
            await git.RunAsync(Git.Against(clone, "config", OwnerKeyOf(branch), parcelId.ToString()), cancellationToken);
            await git.RunAsync(Git.Against(clone, "branch", "--no-track", branch, tip), cancellationToken);
        }

        await git.RunAsync(Git.Against(clone, "worktree", "add", "--quiet", workPath, branch), cancellationToken);
        return (new Checkout.Ready(branch, tip), null);
    }

    /// <summary>
    /// Makes the flow run's work path, <paramref name="workPath"/>, a worktree of the repo's clone with a
    /// detached head at the commit the remote's primary branch holds as the step runs, for a flow run
    /// that only reads the code. It creates no branch and writes no branch setting, and none of the git
    /// commands it runs runs a hook or a configured clean, smudge, or process filter
    /// (<see cref="UnhookedEnvironment"/>, <see cref="UnfilteredEnvironmentAsync"/>). A clone that is
    /// missing or is not a repository refuses the checkout and makes nothing (<see cref="UnusableAsync"/>).
    /// A work path holding a worktree on a branch is refused and left as it is, since this method made no
    /// such worktree. When <paramref name="refresh"/> is false, as for a step's first visit in a flow run, a
    /// work path that already holds the checkout, detached and fully written, is answered with its commit as
    /// it stands, without fetching, so a performance again of that visit neither moves the checkout nor
    /// pauses on an unreachable remote; any other entry at the work path, a stale one or one whose making
    /// was interrupted, is removed first, and the checkout is made as on a first run. When
    /// <paramref name="refresh"/> is true, as for a later visit, the primary branch is always fetched and
    /// no checkout already at the work path is ever answered without fetching: whatever entry stands
    /// there is removed only once the fetched commit has passed the <c>.coanda</c> check, and the
    /// checkout is made again at that commit, so it holds exactly the fetched commit's files. Before
    /// that, a worktree at the work path that another clone of the project lists, as the clone of a repo
    /// the task named before a person changed its repos field, is removed from that clone
    /// (<see cref="ReleaseFromOtherClonesAsync"/>).
    /// </summary>
    /// <remarks>
    /// The primary branch is fetched by an explicit refspec into the clone's remote-tracking ref for it,
    /// whatever refspec the clone's configuration holds, and a fetch that fails refuses the checkout
    /// quoting git, with any URL's user information removed. A commit that tracks <c>.coanda</c> in any
    /// letter case, or files under it, is refused naming the paths, as <see cref="CheckOutAsync"/>
    /// refuses one, before any of its files is written; a refresh refused this way, or by its fetch,
    /// leaves the earlier checkout where it stands, and the step's pause keeps any agent from reading it.
    /// The worktree is added with no files and locked as <see cref="PopulatingReason"/>, its files are
    /// written from the commit by <c>git read-tree</c>, and it is unlocked only once they all are, so a
    /// daemon stop at any point leaves the earlier checkout, part of its directory with or without the entry
    /// for it, no entry, the whole checkout, or an entry the next performance removes, and a performance
    /// again of a refresh removes whatever is left at the work path and answers a whole checkout of the
    /// commit it fetched.
    /// A failing git command other than the fetch throws <see cref="GitCommandException"/>. Every command
    /// runs in the clone's one turn at git, and another clone's commands in that clone's turn, never
    /// while this clone's is held.
    /// </remarks>
    public async Task<ReadOnlyCheckout> CheckOutPrimaryAsync(RepoTarget project, string workPath, bool refresh, CancellationToken cancellationToken)
    {
        string clone = ClonePathOf(project);
        if (refresh && await ReleaseFromOtherClonesAsync(project, clone, workPath, cancellationToken) is { } elsewhere)
        {
            return new ReadOnlyCheckout.Refused(elsewhere);
        }

        using Held held = await LockAsync(clone, cancellationToken);
        if (await UnusableAsync(project, cancellationToken) is { } unusable)
        {
            return new ReadOnlyCheckout.Refused(unusable);
        }

        EnsureExcluded(clone);
        IReadOnlyDictionary<string, string> unhooked = UnhookedEnvironment(clone);
        ListedWorktree? here = (await ListAsync(clone, cancellationToken)).FirstOrDefault(w => !w.Bare && RealPath.Same(w.Path, workPath));
        switch (here)
        {
            case { Stale: false, Branch: { } branch }:
                return new ReadOnlyCheckout.Refused(
                    $"The work path {workPath} already holds a worktree of the node's clone of project '{project.Project}' on {branch}, which is no read-only checkout, so none is made there.");
            case { Stale: false, Locked: null, Head: { } checkedOut } when !refresh:
                return new ReadOnlyCheckout.Ready(checkedOut);
            case not null when !refresh:
                await RemoveEntryAsync(clone, here, cancellationToken);
                break;
        }

        string tip;
        try
        {
            tip = await FetchPrimaryAsync(clone, project.PrimaryBranch, unhooked, cancellationToken);
        }
        catch (GitCommandException failed)
        {
            return new ReadOnlyCheckout.Refused(
                $"Primary branch {project.PrimaryBranch} could not be fetched from the remote of the node's clone of project '{project.Project}', so no checkout is made: {failed.Message}");
        }

        if (await CoandaRefusalAsync(clone, tip, $"primary branch {project.PrimaryBranch}", cancellationToken) is { } tracksCoanda)
        {
            return new ReadOnlyCheckout.Refused(tracksCoanda);
        }

        if (refresh)
        {
            if (here is not null)
            {
                await RemoveEntryAsync(clone, here, unhooked, cancellationToken);
            }

            // A stop during an earlier performance's removal can leave part of the checkout's directory with no
            // entry, or with one git lists as prunable, which a prune leaves standing; git adds no worktree there.
            if (Directory.Exists(workPath))
            {
                Directory.Delete(workPath, recursive: true);
            }
        }

        await WriteCheckoutAsync(clone, workPath, tip, unhooked, [], cancellationToken);
        return new ReadOnlyCheckout.Ready(tip);
    }

    /// <summary>
    /// Removes the worktree at <paramref name="workPath"/>, and only there, from every clone of
    /// <paramref name="project"/>'s project but <paramref name="clone"/>, each in that clone's own turn at git
    /// with no hook run, so a checkout made from another repo's clone, before a person changed the task's
    /// repos field, does not keep this clone's worktree from being added there. A clone git does not
    /// recognize as a repository lists no worktree and is passed over. Returns why nothing is made when another
    /// clone lists a worktree on a branch there, which is no read-only checkout and is left as it is, or null.
    /// </summary>
    private async Task<string?> ReleaseFromOtherClonesAsync(RepoTarget project, string clone, string workPath, CancellationToken cancellationToken)
    {
        foreach (string other in ClonesOf(project.Project).Where(c => !RealPath.Same(c, clone)))
        {
            using Held held = await LockAsync(other, cancellationToken);
            IReadOnlyDictionary<string, string> unhooked = UnhookedEnvironment(other);
            if (!(await git.TryRunAsync(Git.Against(other, "rev-parse", "--is-bare-repository") with { Environment = unhooked }, cancellationToken)).Succeeded)
            {
                continue;
            }

            ListedWorktree? there = (await ListAsync(other, unhooked, cancellationToken)).FirstOrDefault(w => !w.Bare && RealPath.Same(w.Path, workPath));
            switch (there)
            {
                case { Stale: false, Branch: { } branch }:
                    return $"The work path {workPath} already holds a worktree of the node's clone at {other} on {branch}, which is no read-only checkout, so none is made there.";
                case not null:
                    await RemoveEntryAsync(other, there, unhooked, cancellationToken);
                    logger.LogInformation(
                        "Removed the read-only checkout at {Path} that the clone at {Other} listed, so the clone of repo '{Repo}' of project '{Project}' can check its primary branch out there.",
                        workPath, other, project.Repo, project.Project);
                    break;
            }
        }

        return null;
    }

    /// <summary>
    /// Adds a worktree of the clone at <paramref name="workPath"/> with a detached head at
    /// <paramref name="tip"/>, a commit the clone already holds, locked as <see cref="PopulatingReason"/>
    /// until its files are all written. Every command runs under <paramref name="unhooked"/>, and the command
    /// that writes the files runs with every configured filter driver emptied and with
    /// <paramref name="writing"/> besides.
    /// </summary>
    private async Task WriteCheckoutAsync(
        string clone,
        string workPath,
        string tip,
        IReadOnlyDictionary<string, string> unhooked,
        IReadOnlyList<(string Key, string Value)> writing,
        CancellationToken cancellationToken)
    {
        await git.RunAsync(
            Git.Against(clone, "worktree", "add", "--quiet", "--detach", "--no-checkout", "--lock", "--reason", PopulatingReason, workPath, tip) with { Environment = unhooked },
            cancellationToken);
        IReadOnlyDictionary<string, string> unfiltered = await UnfilteredEnvironmentAsync(workPath, unhooked, cancellationToken);
        await git.RunAsync(
            Git.In(workPath, "read-tree", "--reset", "-u", "--no-recurse-submodules", tip) with { Environment = WithSettings(unfiltered, writing) },
            cancellationToken);
        await git.RunAsync(Git.Against(clone, "worktree", "unlock", workPath) with { Environment = unhooked }, cancellationToken);
    }

    /// <summary>
    /// The ref namespace in the node's clone that <see cref="CheckOutPullRequestAsync"/> fetches a pull
    /// request's head and base branch into, which no other step reads.
    /// </summary>
    public static string PullRequestRefsOf(int number) => $"refs/coanda/pull-requests/{number}";

    /// <summary>
    /// The <c>git log</c> format of the log <see cref="CheckOutPullRequestAsync"/> produces. Each commit is
    /// a record of a line <c>commit &lt;full commit id&gt;</c>, a line <c>author &lt;name&gt; &lt;&lt;email&gt;&gt;</c>,
    /// a line <c>date &lt;author date in strict ISO 8601&gt;</c>, an empty line, and then every line of the
    /// commit's full message indented by four spaces, an empty line of the message included; an empty line
    /// ends the record. Only a record's first line starts with <c>commit </c> at the start of a line, since
    /// every message line is indented.
    /// </summary>
    public const string PullRequestLogFormat = "commit %H%nauthor %an <%ae>%ndate %aI%n%n%w(0,4,4)%B%w(0,0,0)";

    /// <summary>
    /// Makes the flow run's work path, <paramref name="workPath"/>, a worktree of the clone of
    /// <paramref name="repo"/> with a detached head at <paramref name="head"/>, the head GitHub reported for
    /// pull request <paramref name="number"/>, and produces the pull request's diff and log from it. The head is
    /// fetched by <c>refs/pull/&lt;number&gt;/head</c>, the ref GitHub keeps for the pull request on the
    /// repository it targets, and the base branch <paramref name="baseBranch"/> beside it, both into
    /// <see cref="PullRequestRefsOf"/> and nowhere else: the fetch writes no remote-tracking ref, no
    /// <c>FETCH_HEAD</c>, and prunes nothing. A fetched head other than <paramref name="head"/> means the pull
    /// request moved since it was inspected, and is refused. A commit that tracks <c>.coanda</c> in any
    /// letter case, or files under it, is refused as <see cref="CheckOutPrimaryAsync"/> refuses one.
    /// </summary>
    /// <remarks>
    /// Every git command runs under <see cref="UnhookedEnvironment"/>, and the files are written as
    /// <see cref="CheckOutPrimaryAsync"/> writes them, with no filter run, and with <c>core.symlinks</c> false,
    /// so a symbolic link the head tracks is written as a plain file holding the link's target. A work path
    /// holding a worktree of this clone on a branch is refused and left as it is; any other entry there is
    /// removed and the checkout written again, even a detached checkout already at <paramref name="head"/>, so
    /// the files are always the head's as git writes them, whatever an earlier step or performance changed or
    /// added there. Any such other entry is also removed whenever the method refuses before a checkout is made,
    /// so no checkout of another commit is ever left standing for this one. Before the checkout is written,
    /// whatever directory still stands at the work path is deleted, whether or not this clone listed an entry
    /// for it: what a stopped removal left, files a step wrote there with no worktree, and the files of a
    /// worktree that only another clone of the project lists at or under the work path, which this method does
    /// not look for. The diff runs from the merge base to the head with no color, no
    /// external diff driver, no textconv, and <c>a/</c> and <c>b/</c> prefixes; the log lists, newest first
    /// with no parent before its children, every commit reachable from the head and not from that merge base,
    /// merges included, in <see cref="PullRequestLogFormat"/>, re-encoded as UTF-8, with no signature
    /// shown and no mailmap applied. A base branch name the module does not act on (<see cref="Accepts"/>), a
    /// repo with no usable clone, a fetch that fails, no merge base, and a diff or log that fails or prints more
    /// than the runner keeps each come to <see cref="PullRequestCheckout.Refused"/>; any other failing git
    /// command throws <see cref="GitCommandException"/>. Every command runs in the clone's one turn at git.
    /// </remarks>
    public async Task<PullRequestCheckout> CheckOutPullRequestAsync(
        string project,
        string repo,
        int number,
        string head,
        string baseBranch,
        string workPath,
        CancellationToken cancellationToken)
    {
        string clone = RepoLayout.ClonePath(homePath, project, repo);
        string named = $"pull request #{number}";
        string headRef = $"{PullRequestRefsOf(number)}/head";
        string baseRef = $"{PullRequestRefsOf(number)}/base";
        using Held held = await LockAsync(clone, cancellationToken);
        IReadOnlyDictionary<string, string> unhooked = UnhookedEnvironment(clone);
        if (await UnusableAsync(project, repo, unhooked, cancellationToken) is { } unusable)
        {
            return new PullRequestCheckout.Refused(unusable);
        }

        EnsureExcluded(clone);
        ListedWorktree? here = (await ListAsync(clone, unhooked, cancellationToken)).FirstOrDefault(w => !w.Bare && RealPath.Same(w.Path, workPath));
        if (here is { Stale: false, Branch: { } branch })
        {
            return new PullRequestCheckout.Refused(
                $"The work path {workPath} already holds a worktree of the node's clone of repo '{repo}' of project '{project}' on {branch}, which is no checkout of a pull request, so none is made there.");
        }

        if (!await AcceptsAsync(clone, baseBranch, unhooked, cancellationToken))
        {
            return await RefuseAsync(
                $"{named} targets a base branch whose name the step does not act on: a name read from GitHub must pass git check-ref-format --branch and hold only ASCII letters, digits, '.', '_', '-', and '/'.");
        }

        // An empty --refmap keeps git from also updating the remote-tracking ref the clone's configured
        // refspec maps a fetched branch to, which a pull request's base, a parcel's branch say, may have.
        CommandLine fetch = Git.Against(
            clone,
            "fetch", "--no-tags", "--quiet", "--no-write-fetch-head", "--no-prune", "--refmap=", Git.Remote,
            $"+refs/pull/{number}/head:{headRef}",
            $"+refs/heads/{baseBranch}:{baseRef}") with { Environment = unhooked };
        CommandResult fetched = await git.TryRunAsync(fetch, cancellationToken);
        if (fetched is not { Succeeded: true, Truncated: false })
        {
            return await RefuseAsync(
                $"{named} could not be fetched from the remote of the node's clone of repo '{repo}' of project '{project}': {new GitCommandException(fetch, fetched).Message}");
        }

        string tip = await CommitOfAsync(headRef);
        if (!string.Equals(tip, head, StringComparison.OrdinalIgnoreCase))
        {
            return await RefuseAsync(
                $"{named} moved after it was inspected: GitHub reported its head as {head}, and refs/pull/{number}/head fetched as {(tip.Length == 0 ? "no commit" : tip)}.");
        }

        if (await CoandaRefusalAsync(clone, tip, $"{named}'s head", unhooked, cancellationToken) is { } tracksCoanda)
        {
            return await RefuseAsync(tracksCoanda);
        }

        // Whatever an earlier step or performance left at the work path goes, even a checkout already at
        // the head, so the files a reviewer reads are always the head's as git writes them.
        if (here is not null)
        {
            await RemoveEntryAsync(clone, here, unhooked, cancellationToken);
        }

        // A stop during an earlier performance's removal can leave part of the checkout's directory with no
        // entry, or with one git lists as prunable, which a prune leaves standing; git adds no worktree there.
        if (Directory.Exists(workPath))
        {
            Directory.Delete(workPath, recursive: true);
        }

        await WriteCheckoutAsync(clone, workPath, tip, unhooked, [("core.symlinks", "false")], cancellationToken);

        try
        {
            string onto = await CommitOfAsync(baseRef);
            CommandLine mergeBase = Git.Against(clone, "merge-base", tip, onto) with { Environment = unhooked };
            CommandResult based = await git.TryRunAsync(mergeBase, cancellationToken);
            string from = based.StandardOutput.Trim();
            if (based is { ExitCode: 1, StandardError.Length: 0 })
            {
                return new PullRequestCheckout.Refused(
                    $"the head of {named}, {tip}, and its base branch {baseBranch}, at {onto}, share no commit, so there is no merge base to diff from.");
            }

            if (based is not { Succeeded: true, Truncated: false } || from.Length == 0)
            {
                return new PullRequestCheckout.Refused(based.Succeeded
                    ? $"{mergeBase.Display} named no commit."
                    : new GitCommandException(mergeBase, based).Message);
            }

            string diff = await git.RunAsync(
                Git.Against(clone, "diff", "--no-color", "--no-ext-diff", "--no-textconv", "--src-prefix=a/", "--dst-prefix=b/", from, tip) with { Environment = unhooked },
                cancellationToken);
            string log = await git.RunAsync(
                Git.Against(
                    clone,
                    "log", "--no-color", "--no-show-signature", "--no-mailmap", "--encoding=UTF-8", "--date-order",
                    $"--format={PullRequestLogFormat}", tip, $"^{from}", "--") with { Environment = unhooked },
                cancellationToken);
            return new PullRequestCheckout.Ready(tip, from, diff, log);
        }
        catch (GitCommandException failed)
        {
            return new PullRequestCheckout.Refused(failed.Message);
        }
        catch (CommandNotStartedException unstarted)
        {
            return new PullRequestCheckout.Refused(OutputText.Redact(unstarted.Message));
        }

        async Task<string> CommitOfAsync(string reference)
        {
            CommandResult resolved = await git.TryRunAsync(
                Git.Against(clone, "rev-parse", "--verify", "--quiet", $"{reference}^{{commit}}") with { Environment = unhooked },
                cancellationToken);
            return resolved.Succeeded
                ? resolved.StandardOutput.Trim()
                : string.Empty;
        }

        // Removes whatever entry the work path holds, so no checkout of another commit stands for this one.
        async Task<PullRequestCheckout> RefuseAsync(string reason)
        {
            if (here is not null)
            {
                await RemoveEntryAsync(clone, here, unhooked, cancellationToken);
            }

            return new PullRequestCheckout.Refused(reason);
        }
    }

    /// <summary>What a <c>.coanda</c> refusal on the way in says follows from it.</summary>
    private const string NoWorktree = "no worktree is made from it";

    /// <summary>What a <c>.coanda</c> refusal of a push says follows from it.</summary>
    private const string NothingPushed = "nothing is pushed";

    /// <summary>
    /// Why commit <paramref name="tip"/>, of <paramref name="from"/>, is not checked out, or null when it
    /// may be: it tracks <c>.coanda</c> in any letter case, or files under it, where the daemon keeps
    /// its own files at a worktree's root.
    /// </summary>
    private async Task<string?> CoandaRefusalAsync(string clone, string tip, string from, CancellationToken cancellationToken) =>
        await CoandaRefusalAsync(clone, tip, from, NoWorktree, Git.Environment, cancellationToken);

    /// <summary><see cref="CoandaRefusalAsync(string, string, string, CancellationToken)"/>, with its commands run under <paramref name="environment"/>.</summary>
    private async Task<string?> CoandaRefusalAsync(string clone, string tip, string from, IReadOnlyDictionary<string, string> environment, CancellationToken cancellationToken) =>
        await CoandaRefusalAsync(clone, tip, from, NoWorktree, environment, cancellationToken);

    /// <summary>
    /// Why commit <paramref name="tip"/>, of <paramref name="from"/>, is refused, so that
    /// <paramref name="consequence"/>, or null when it is not: it tracks <c>.coanda</c> in any letter case,
    /// or files under it. The refusal states how many paths the commit tracks there and lists a few of
    /// them, each on one line (<see cref="CoandaPaths.Listing"/>), since the paths are the commit
    /// author's and the refusal becomes a replicated pause reason.
    /// </summary>
    private async Task<string?> CoandaRefusalAsync(
        string clone, string tip, string from, string consequence, IReadOnlyDictionary<string, string> environment, CancellationToken cancellationToken)
    {
        // A path that differs from .coanda only in case is the same directory on a filesystem that
        // ignores case, the default on macOS and Windows, and git matches a pathspec's case exactly
        // whatever core.ignorecase says. So the commit's root entries are listed and compared without
        // regard to case, and only those that match are listed again for the paths under them.
        // -z lists each path verbatim, where the default quotes a path holding anything unusual.
        string root = await git.RunAsync(Git.Against(clone, "ls-tree", "-z", "--name-only", tip) with { Environment = environment }, cancellationToken);
        string[] matching = [.. root.Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(n => string.Equals(n, ".coanda", StringComparison.OrdinalIgnoreCase))];
        if (matching.Length == 0)
        {
            return null;
        }

        // A match the commit tracks as a file, a symbolic link or a submodule is listed as itself;
        // a directory, as the files under it.
        string tracked = await git.RunAsync(Git.Against(clone, ["ls-tree", "-r", "-z", "--name-only", tip, "--", .. matching]) with { Environment = environment }, cancellationToken);
        string[] paths = tracked.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        string[] underCoanda = paths.Length > 0 ? paths : matching;
        return $"Commit {tip} of {from} tracks .coanda, in any letter case, or files under it, where the daemon keeps its own files at a worktree's root, so {consequence}. {CoandaPaths.Listing(underCoanda)}";
    }

    /// <summary>
    /// Why the push of <paramref name="head"/>, the head of <paramref name="branch"/>, is refused, or null
    /// when it is not: the head, or a commit reachable from it that none of the remote-tracking refs the
    /// clone keeps for <see cref="Git.Remote"/> (origin) reaches, tracks <c>.coanda</c>
    /// (<see cref="CoandaRefusalAsync(string, string, string, string, IReadOnlyDictionary{string, string}, CancellationToken)"/>).
    /// A commit one of origin's remote-tracking refs in the clone reaches is taken to be on origin because
    /// that ref reaches it, and apart from the head no such commit is read; a ref the clone keeps under any
    /// other remote's name hides nothing. A commit that deletes <c>.coanda</c> on top of one that added it is no
    /// way past this, since the earlier commit would still be sent. The check guards against a commit that
    /// tracks <c>.coanda</c> by a forced add, not against anything that can write the clone's git
    /// directory, such as its refs or its shallow file; against a step that holds a shell, the boundary
    /// is the OS user, as section 14.5 of <c>docs/design/design.md</c> says.
    /// </summary>
    private async Task<string?> PushCoandaRefusalAsync(string clone, string branch, string head, CancellationToken cancellationToken)
    {
        string unpushed = await git.RunAsync(Git.Against(clone, UnpushedArguments(head)), cancellationToken);
        foreach (string commit in Lines(unpushed).Prepend(head).Distinct(StringComparer.Ordinal))
        {
            string from = commit == head
                ? $"branch {branch}'s head"
                : $"the commits a push of branch {branch}'s head {head} would send";
            if (await CoandaRefusalAsync(clone, commit, from, NothingPushed, Git.Environment, cancellationToken) is { } refusal)
            {
                return refusal;
            }
        }

        return null;
    }

    /// <summary>
    /// Every hook event git documents (githooks(5)). A read-only checkout turns each off, since a hook
    /// defined in configuration (<c>hook.&lt;name&gt;.command</c>) runs wherever <c>core.hooksPath</c> points.
    /// </summary>
    private static readonly string[] HookEvents =
    [
        "applypatch-msg", "pre-applypatch", "post-applypatch", "pre-commit", "pre-merge-commit", "prepare-commit-msg",
        "commit-msg", "post-commit", "pre-rebase", "post-checkout", "post-merge", "pre-push", "pre-receive", "update",
        "proc-receive", "post-receive", "post-update", "reference-transaction", "push-to-checkout", "pre-auto-gc",
        "post-rewrite", "sendemail-validate", "fsmonitor-watchman", "p4-changelist", "p4-prepare-changelist",
        "p4-post-changelist", "p4-pre-submit", "post-index-change",
    ];

    /// <summary>
    /// The variables a git command of a read-only checkout runs with: <see cref="Git.Environment"/>, and
    /// settings given through <c>GIT_CONFIG_COUNT</c>, which outrank every configuration file and reach the
    /// git processes the command starts itself, that point <c>core.hooksPath</c> where no hook can be,
    /// turn every hook event off (<see cref="HookEvents"/>), and turn <c>core.fsmonitor</c> off. The hooks
    /// path lies under the clone's <c>HEAD</c>, which is a file in every repository git makes, so nothing
    /// can ever be found there; a git too old to know a setting ignores it.
    /// </summary>
    private static IReadOnlyDictionary<string, string> UnhookedEnvironment(string clone) =>
        WithSettings(
            Git.Environment,
            [
                ("core.hooksPath", Path.Combine(clone, "HEAD", "hooks")),
                .. HookEvents.Select(e => ($"hook.{e}.enabled", "false")),
                ("core.fsmonitor", "false"),
            ]);

    /// <summary>
    /// <paramref name="unhooked"/>, with every filter driver the configuration git reads in the worktree at
    /// <paramref name="workPath"/> defines given an empty clean, smudge, and process command and marked not
    /// required, so writing the worktree's files runs none of them and fails for none of them, whatever
    /// attributes the commit or the node's configuration assign. An attribute that names a driver the
    /// configuration does not define runs nothing to begin with.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, string>> UnfilteredEnvironmentAsync(
        string workPath, IReadOnlyDictionary<string, string> unhooked, CancellationToken cancellationToken)
    {
        const string prefix = "filter.";
        CommandLine listing = Git.In(workPath, "config", "-z", "--name-only", "--get-regexp", @"^filter\.") with { Environment = unhooked };
        CommandResult listed = await git.TryRunAsync(listing, cancellationToken);

        // git config exits 1, writing nothing, when no key matches.
        if (listed is not { Succeeded: true, Truncated: false } && listed is not { ExitCode: 1, StandardError.Length: 0, TimedOut: false })
        {
            throw new GitCommandException(listing, listed);
        }

        // A key is filter.<driver>.<variable>, and a driver's name may itself hold dots or spaces, so -z
        // lists each key verbatim and nothing is trimmed from it.
        IEnumerable<string> drivers = listed.StandardOutput
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(k => k.StartsWith(prefix, StringComparison.Ordinal) && k.LastIndexOf('.') > prefix.Length)
            .Select(k => k[prefix.Length..k.LastIndexOf('.')])
            .Distinct(StringComparer.Ordinal);
        return WithSettings(unhooked, [.. drivers.SelectMany(d => new[]
        {
            ($"{prefix}{d}.clean", string.Empty),
            ($"{prefix}{d}.smudge", string.Empty),
            ($"{prefix}{d}.process", string.Empty),
            ($"{prefix}{d}.required", "false"),
        })]);
    }

    /// <summary>
    /// <paramref name="environment"/>, with <paramref name="settings"/> added after any settings it
    /// already gives git through <c>GIT_CONFIG_COUNT</c>, so a later one wins over an earlier one of the same key.
    /// </summary>
    private static IReadOnlyDictionary<string, string> WithSettings(IReadOnlyDictionary<string, string> environment, IReadOnlyList<(string Key, string Value)> settings)
    {
        var variables = new Dictionary<string, string>(environment, StringComparer.Ordinal);
        int count = variables.TryGetValue("GIT_CONFIG_COUNT", out string? given) && int.TryParse(given, out int earlier)
            ? earlier
            : 0;
        foreach ((string key, string value) in settings)
        {
            variables[$"GIT_CONFIG_KEY_{count}"] = key;
            variables[$"GIT_CONFIG_VALUE_{count}"] = value;
            count++;
        }

        variables["GIT_CONFIG_COUNT"] = count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return variables;
    }

    /// <summary>
    /// The arguments of the <c>rev-list</c> that lists the commits reachable from <paramref name="revision"/>
    /// that none of the clone's remote-tracking refs for <see cref="Git.Remote"/> reaches. With no glob
    /// characters, <c>--remotes=origin</c> matches <c>refs/remotes/origin/*</c> at any depth below it, and
    /// neither another remote's refs nor ones under a name that only begins with origin.
    /// </summary>
    public static string[] UnpushedArguments(string revision) => ["rev-list", revision, "--not", $"--remotes={Git.Remote}"];

    /// <summary>The remote-tracking ref the clone keeps for <paramref name="branch"/> on <see cref="Git.Remote"/>.</summary>
    public static string TrackingRefOf(string branch) => $"refs/remotes/{Git.Remote}/{branch}";

    /// <summary>
    /// Pushes the parcel's branch to the project's remote, after making sure that none of the commits the
    /// push would send tracks <c>.coanda</c> (<see cref="PushCoandaRefusalAsync"/>), which git status does
    /// not see because the clone excludes it, then that the flow run's worktree, at
    /// <paramref name="workPath"/>, has no changes git status reports, and then, when
    /// <paramref name="expectedHead"/> names a commit, that the branch's head is that very commit, which is
    /// the one the push would name, compared under the same hold of the clone as the push, so the commit
    /// compared and the commit pushed cannot differ; a repo with no usable clone pushes nothing. The
    /// <c>.coanda</c> check comes first because once a commit tracks files there, the daemon's own rewrites
    /// of them show as changes, and a pause over those would hide the commit. The push names its lease explicitly, expecting the remote's
    /// branch to hold what the clone's remote-tracking ref for it holds, or not to exist when the
    /// clone holds no such ref. <see cref="CheckOutAsync"/> refreshed that ref from the remote when the
    /// worktree was made, and once the push succeeds it is set to the pushed commit, so the lease
    /// refuses only an update someone made on the remote since, and the pushed commit is recorded as
    /// the one this node last pushed for the branch (<see cref="PushedKeyOf"/>). A failing git command other than the push throws
    /// <see cref="GitCommandException"/>.
    /// </summary>
    public async Task<Push> PushAsync(RepoTarget project, Guid parcelId, string workPath, string? expectedHead, CancellationToken cancellationToken)
    {
        string clone = ClonePathOf(project);
        string branch = BranchOf(parcelId);
        string reference = $"refs/heads/{branch}";
        string tracking = TrackingRefOf(branch);

        using Held held = await LockAsync(clone, cancellationToken);
        if (await UnusableAsync(project, cancellationToken) is { } unusable)
        {
            return new Push.NoClone(unusable);
        }

        // Checked before the worktree, since the daemon rewrites and deletes its own files under .coanda,
        // which git status reports as changes once a commit tracks them, and an Unclean pause would hide
        // the commit that is the actual cause.
        string head = (await git.RunAsync(Git.Against(clone, "rev-parse", "--verify", "--quiet", $"{reference}^{{commit}}"), cancellationToken)).Trim();
        if (await PushCoandaRefusalAsync(clone, branch, head, cancellationToken) is { } tracksCoanda)
        {
            return new Push.TracksCoanda(tracksCoanda);
        }

        string[] changes = await ChangesAsync(workPath, cancellationToken);
        if (changes.Length > 0)
        {
            return new Push.Unclean(changes);
        }

        if (expectedHead is not null && !string.Equals(head, expectedHead, StringComparison.Ordinal))
        {
            return new Push.Unexpected(head, expectedHead);
        }

        string expect = await RefAsync(clone, tracking, cancellationToken);
        CommandLine push = Git.Against(clone, "push", $"--force-with-lease={reference}:{expect}", Git.Remote, $"{head}:{reference}");
        CommandResult pushed = await git.TryRunAsync(push, cancellationToken);
        if (!pushed.Succeeded)
        {
            string reason = new GitCommandException(push, pushed).Message;
            return pushed.StandardError.Contains("(stale info)", StringComparison.Ordinal)
                ? new Push.Stale(reason)
                : new Push.Failed(reason);
        }

        await git.RunAsync(Git.Against(clone, "update-ref", tracking, head), cancellationToken);
        await RecordPushedAsync(clone, branch, head, cancellationToken);
        return new Push.Pushed(head);
    }

    /// <summary>
    /// The change a flow run's worktree, at <paramref name="workPath"/>, holds for review: the diff from
    /// the merge base of the worktree's head and the primary branch to that head. The primary branch is
    /// fetched first into the clone's remote-tracking ref for it, as a checkout cut from the primary
    /// branch fetches it, because the worktree step fetches only the parcel's branch when one exists
    /// already, so the ref may be absent or older than the commit the branch was cut from, and a merge
    /// base against it would carry the primary branch's commits between the two into the diff. Only
    /// committed work is diffed, and the diff runs with <c>--no-color</c>, <c>--no-ext-diff</c>, and
    /// <c>--no-textconv</c>, so the node owner's git configuration cannot change what it prints. A
    /// repo with no usable clone, a git that cannot be started, a fetch that fails, a head or merge base
    /// git cannot name, and a diff that fails or prints more than the runner keeps each come to
    /// <see cref="ReviewDiff.Unproduced"/>;
    /// a cancellation propagates. Every command runs in the clone's one turn at git.
    /// </summary>
    public async Task<ReviewDiff> ReviewDiffAsync(RepoTarget project, string workPath, CancellationToken cancellationToken)
    {
        string clone = ClonePathOf(project);
        using Held held = await LockAsync(clone, cancellationToken);
        try
        {
            if (await UnusableAsync(project, cancellationToken) is { } unusable)
            {
                return new ReviewDiff.Unproduced(unusable);
            }

            string primary = await FetchPrimaryAsync(clone, project.PrimaryBranch, cancellationToken);
            string head = (await git.RunAsync(Git.In(workPath, "rev-parse", "--verify", "--quiet", "HEAD^{commit}"), cancellationToken)).Trim();
            if (head.Length == 0)
            {
                return new ReviewDiff.Unproduced($"git named no commit checked out in the worktree at {workPath}.");
            }

            CommandLine mergeBase = Git.In(workPath, "merge-base", head, primary);
            CommandResult based = await git.TryRunAsync(mergeBase, cancellationToken);
            string from = based.StandardOutput.Trim();
            if (based is { ExitCode: 1, StandardError.Length: 0 })
            {
                return new ReviewDiff.Unproduced(
                    $"the worktree's head, {head}, and primary branch {project.PrimaryBranch}, at {primary}, share no commit, so there is no merge base to diff from.");
            }

            if (based is not { Succeeded: true, Truncated: false } || from.Length == 0)
            {
                return new ReviewDiff.Unproduced(based.Succeeded
                    ? $"{mergeBase.Display} named no commit."
                    : new GitCommandException(mergeBase, based).Message);
            }

            string text = await git.RunAsync(Git.In(workPath, "diff", "--no-color", "--no-ext-diff", "--no-textconv", from, head), cancellationToken);
            return new ReviewDiff.Produced(from, head, text);
        }
        catch (GitCommandException failed)
        {
            return new ReviewDiff.Unproduced(failed.Message);
        }
        catch (CommandNotStartedException unstarted)
        {
            return new ReviewDiff.Unproduced(OutputText.Redact(unstarted.Message));
        }
    }

    /// <summary>
    /// The ref in the node's clone under which the rebase of <paramref name="flowRunId"/> notes each
    /// commit it is about to push, before the push starts.
    /// </summary>
    public static string NoteRefOf(Guid flowRunId) => $"refs/coanda/rebase/{flowRunId}";

    /// <summary>
    /// Rebases the parcel's branch, in the flow run's worktree at <paramref name="workPath"/>, from <paramref name="recordedHead"/> onto
    /// the project's primary branch as a fetch brings it, and pushes the result to the remote's
    /// branch with a lease that expects <paramref name="recordedHead"/> there. A rebase an
    /// interrupted performance left in progress is aborted first. A worktree with changes, or a
    /// branch whose tip is not the recorded head, is answered before anything is fetched, rebased,
    /// or pushed, unless the remote's branch holds exactly the commit this flow run last noted, and that
    /// is not the recorded head: an earlier performance pushed it and was not recorded, so the branch
    /// is put at it and nothing is pushed. The remote's branch is read without changing a ref. Before
    /// any of that, git is asked in the worktree for the committer identity the rebase's commits would
    /// carry, and one it cannot determine is answered with nothing changed (<see cref="Rebase.NoIdentity"/>).
    /// Once the branch is at a commit the remote holds, by this performance's push or an earlier one's,
    /// that commit is recorded as the one this node last pushed for the branch (<see cref="PushedKeyOf"/>).
    /// </summary>
    /// <remarks>
    /// The rebase runs on a detached head started at the recorded head, and the commit it makes is
    /// noted under <see cref="NoteRefOf"/> before the push. The branch moves only once the push has
    /// succeeded, so a failure or a daemon stop at any point leaves it at the recorded head or at the
    /// noted commit the remote already holds. A rebase that stops on a conflict is aborted and the
    /// branch checked out again, as it was before. Every command runs in the clone's one turn at git.
    /// A failing git command other than the rebase and the push throws <see cref="GitCommandException"/>.
    /// </remarks>
    public async Task<Rebase> RebaseAsync(RepoTarget project, Guid parcelId, Guid flowRunId, string workPath, string recordedHead, CancellationToken cancellationToken)
    {
        string clone = ClonePathOf(project);
        string branch = BranchOf(parcelId);
        string reference = $"refs/heads/{branch}";
        string note = NoteRefOf(flowRunId);

        using Held held = await LockAsync(clone, cancellationToken);
        if (await UnusableAsync(project, cancellationToken) is { } unusable)
        {
            return new Rebase.NoClone(unusable);
        }

        // Asked in the worktree, so the repository's configuration counts as well as the user's and the
        // system's; git fails exactly when it can neither read nor auto-detect an identity.
        CommandLine identity = Git.In(workPath, "var", "GIT_COMMITTER_IDENT");
        CommandResult identified = await git.TryRunAsync(identity, cancellationToken);
        if (!identified.Succeeded)
        {
            return IdentityUnknown(identified)
                ? new Rebase.NoIdentity(new GitCommandException(identity, identified).Message)
                : throw new GitCommandException(identity, identified);
        }

        CommandLine abort = Git.In(workPath, "rebase", "--abort");
        CommandResult aborted = await git.TryRunAsync(abort, cancellationToken);
        if (!aborted.Succeeded && !aborted.StandardError.Contains("no rebase in progress", StringComparison.OrdinalIgnoreCase))
        {
            throw new GitCommandException(abort, aborted);
        }

        string[] changes = await ChangesAsync(workPath, cancellationToken);
        if (changes.Length > 0)
        {
            return new Rebase.Unclean(changes);
        }

        string remote = await RemoteBranchAsync(clone, reference, cancellationToken);
        string noted = await RefAsync(clone, note, cancellationToken);
        string tip = await RefAsync(clone, reference, cancellationToken);
        if (noted.Length > 0 && remote == noted && noted != recordedHead)
        {
            // An earlier performance pushed the noted commit and was not recorded.
            await SettleAsync(noted, tip);
            return new Rebase.Pushed(noted);
        }

        if (tip != recordedHead)
        {
            return new Rebase.Moved(tip, remote);
        }

        string onto = await FetchPrimaryAsync(clone, project.PrimaryBranch, cancellationToken);
        await git.RunAsync(Git.In(workPath, "checkout", "--quiet", "--detach", recordedHead), cancellationToken);
        // Rebasing a detached head moves no branch; updateRefs would move any that points into it.
        CommandLine rebase = Git.In(workPath, "-c", "rebase.updateRefs=false", "rebase", "--quiet", onto);
        CommandResult rebased = await git.TryRunAsync(rebase, cancellationToken);
        if (!rebased.Succeeded)
        {
            string unmerged = await git.RunAsync(Git.In(workPath, "diff", "--name-only", "--diff-filter=U", "-z"), cancellationToken);
            string[] paths = unmerged.Split('\0', StringSplitOptions.RemoveEmptyEntries);
            if (paths.Length == 0)
            {
                throw new GitCommandException(rebase, rebased);
            }

            CommandResult stoppedAt = await git.TryRunAsync(Git.In(workPath, "rev-parse", "--verify", "--quiet", "REBASE_HEAD"), cancellationToken);
            await git.RunAsync(Git.In(workPath, "rebase", "--abort"), cancellationToken);
            await git.RunAsync(Git.In(workPath, "checkout", "--quiet", branch), cancellationToken);
            return new Rebase.Conflict(stoppedAt.Succeeded ? stoppedAt.StandardOutput.Trim() : string.Empty, paths);
        }

        string head = (await git.RunAsync(Git.In(workPath, "rev-parse", "--verify", "--quiet", "HEAD^{commit}"), cancellationToken)).Trim();
        await git.RunAsync(Git.Against(clone, "update-ref", note, head), cancellationToken);
        CommandLine push = Git.Against(clone, "push", $"--force-with-lease={reference}:{recordedHead}", Git.Remote, $"{head}:{reference}");
        CommandResult pushed = await git.TryRunAsync(push, cancellationToken);
        if (!pushed.Succeeded)
        {
            string reason = new GitCommandException(push, pushed).Message;
            return pushed.StandardError.Contains("(stale info)", StringComparison.Ordinal)
                ? new Rebase.Stale(reason)
                : new Rebase.Failed(reason);
        }

        await SettleAsync(head, tip);
        return new Rebase.Pushed(head);

        // Puts the branch at the pushed commit, checked out in the worktree, and the remote-tracking
        // ref with it, as a push by open-pr leaves them. The worktree leaves the branch first, so
        // moving it never moves a checked-out head under its files.
        async Task SettleAsync(string pushedHead, string from)
        {
            await git.RunAsync(Git.In(workPath, "checkout", "--quiet", "--detach", pushedHead), cancellationToken);
            if (from != pushedHead)
            {
                await git.RunAsync(Git.Against(clone, "update-ref", reference, pushedHead, from), cancellationToken);
            }

            await git.RunAsync(Git.In(workPath, "checkout", "--quiet", branch), cancellationToken);
            await git.RunAsync(Git.Against(clone, "update-ref", TrackingRefOf(branch), pushedHead), cancellationToken);
            await RecordPushedAsync(clone, branch, pushedHead, cancellationToken);
        }
    }

    /// <summary>
    /// Whether <paramref name="result"/>, a failed <c>git var GIT_COMMITTER_IDENT</c>, is git's refusal
    /// to go on without a committer identity, which it words this way whichever part of it is missing.
    /// </summary>
    private static bool IdentityUnknown(CommandResult result) =>
        result.StandardError.Contains("identity unknown", StringComparison.OrdinalIgnoreCase)
        || result.StandardError.Contains("Please tell me who you are", StringComparison.OrdinalIgnoreCase);

    /// <summary>The commit this node last pushed for <paramref name="branch"/>, or empty when it holds no record of one.</summary>
    private async Task<string> LastPushedAsync(string clone, string branch, CancellationToken cancellationToken) =>
        (await git.RunAsync(Git.Against(clone, "config", "--get", "--default", string.Empty, PushedKeyOf(branch)), cancellationToken)).Trim();

    /// <summary>Records <paramref name="head"/>, which the remote's <paramref name="branch"/> now holds, as the commit this node last pushed for it.</summary>
    private Task RecordPushedAsync(string clone, string branch, string head, CancellationToken cancellationToken) =>
        git.RunAsync(Git.Against(clone, "config", PushedKeyOf(branch), head), cancellationToken);

    /// <summary>
    /// Removes every worktree of the flow run <paramref name="flowRunId"/> from whichever of the project's
    /// clones lists it: one at <paramref name="workPath"/>, the work path the core gives the flow run, and
    /// one directly under it, as the checkout step makes one per repo in a project with several
    /// (<see cref="AtOrDirectlyUnder"/>). Any uncommitted changes in one are removed with it, logging the
    /// paths of the changes it discards; a branch and its commits stay in the clone. A worktree anywhere
    /// else, the work path's parent or a folder two below it included, is left alone, as is a project with
    /// no clones, or whose clones list none of the flow run's. Returns whether a worktree was removed. A
    /// failing git command in one clone does not keep the others from being looked at. Once they all have
    /// been, a failure is logged and passed over when the worktree at the work path itself was removed from
    /// another clone, since that path is one clone's worktree at most and no folder under it can be another
    /// clone's; otherwise the first failure is thrown as the <see cref="GitCommandException"/> it was,
    /// because a worktree of the flow run may be in the clone that failed.
    /// </summary>
    public async Task<bool> RemoveAsync(string project, Guid flowRunId, string workPath, CancellationToken cancellationToken)
    {
        bool removed = false;
        bool removedWorkPath = false;
        GitCommandException? failed = null;
        foreach (string clone in ClonesOf(project))
        {
            try
            {
                using Held held = await LockAsync(clone, cancellationToken);
                foreach (ListedWorktree entry in (await ListAsync(clone, cancellationToken)).Where(w => !w.Bare && AtOrDirectlyUnder(w.Path, workPath)))
                {
                    await DiscardAsync(clone, entry, flowRunId, cancellationToken);
                    removed = true;
                    removedWorkPath |= RealPath.Same(entry.Path, workPath);
                }
            }
            catch (GitCommandException failure)
            {
                failed ??= failure;
            }
        }

        if (failed is not null && !removedWorkPath)
        {
            ExceptionDispatchInfo.Throw(failed);
        }

        if (failed is not null)
        {
            logger.LogWarning(failed, "A clone of project '{Project}' could not be looked at while removing the worktree of flow run {FlowRun}, which was removed from another clone.", project, ShortId.Of(flowRunId));
        }

        return removed;
    }

    /// <summary>
    /// Repairs every linked worktree each clone under the node home lists whose directory exists, by
    /// <c>git worktree repair</c> from the clone at its current path, so a worktree whose clone the core
    /// moved points at it again; a worktree no flow run cut is repaired too. A clone's repairs all run
    /// before anything else touches its worktrees. Then removes, as <see cref="RemoveAsync"/> does, every
    /// worktree a clone lists whose path, or whose path's parent, is the work path the core gives a flow run
    /// that has ended or been stopped, which <paramref name="finalWorkPath"/> answers with, given the project
    /// and the flow run that path's last segment names, and answers null for a flow run that is live or that
    /// the core does not hold. A listed path that is neither that flow run's work path nor directly under it,
    /// the clone's own included, is left alone. A
    /// clone whose worktrees cannot be listed, a worktree that cannot be repaired, and a worktree that
    /// cannot be removed are each logged and passed over; the next start tries again.
    /// </summary>
    public async Task SweepAsync(Func<string, Guid, CancellationToken, Task<string?>> finalWorkPath, CancellationToken cancellationToken)
    {
        string projects = RepoLayout.ProjectsPath(homePath);
        if (!Directory.Exists(projects))
        {
            return;
        }

        foreach (string project in Directory.EnumerateDirectories(projects).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal))
        {
            foreach (string clone in ClonesOf(project))
            {
                try
                {
                    await SweepCloneAsync(project, clone, finalWorkPath, cancellationToken);
                }
                catch (Exception failure) when (!cancellationToken.IsCancellationRequested)
                {
                    logger.LogError(failure, "Sweeping the worktrees of the clone at {Clone} failed; the next start tries again.", clone);
                }
            }
        }
    }

    private async Task SweepCloneAsync(string project, string clone, Func<string, Guid, CancellationToken, Task<string?>> finalWorkPath, CancellationToken cancellationToken)
    {
        using Held held = await LockAsync(clone, cancellationToken);
        CommandLine list = Git.Against(clone, "worktree", "list", "--porcelain");
        CommandResult listed = await git.TryRunAsync(list, cancellationToken);
        if (listed is not { Succeeded: true, Truncated: false })
        {
            logger.LogError(
                "The worktrees of the clone at {Clone} could not be listed, so none was repaired or swept; the next start tries again. {Reason}",
                clone, new GitCommandException(list, listed).Message);
            return;
        }

        IReadOnlyList<ListedWorktree> entries = ListedWorktree.Parse(listed.StandardOutput);
        foreach (ListedWorktree entry in entries.Where(e => !e.Bare && Directory.Exists(e.Path)))
        {
            await RepairAsync(clone, entry.Path, cancellationToken);
        }

        foreach (ListedWorktree entry in entries.Where(e => !e.Bare))
        {
            if (await FinalFlowRunOfAsync(project, entry.Path, finalWorkPath, cancellationToken) is not Guid flowRunId)
            {
                continue;
            }

            try
            {
                await DiscardAsync(clone, entry, flowRunId, cancellationToken);
                logger.LogInformation("Removed the worktree of flow run {FlowRun}, which has ended or been stopped, at {Path}.", ShortId.Of(flowRunId), entry.Path);
            }
            catch (Exception failure) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogError(failure, "Removing the worktree of flow run {FlowRun} at {Path} failed; it is left as it is.", ShortId.Of(flowRunId), entry.Path);
            }
        }
    }

    /// <summary>
    /// Points the worktree at <paramref name="worktree"/> and the clone at <paramref name="clone"/> back at
    /// each other, wherever the clone now is; a failure is logged naming both.
    /// </summary>
    private async Task RepairAsync(string clone, string worktree, CancellationToken cancellationToken)
    {
        CommandLine repair = Git.Against(clone, "worktree", "repair", worktree);
        CommandResult repaired = await git.TryRunAsync(repair, cancellationToken);
        if (!repaired.Succeeded)
        {
            logger.LogError(
                "The worktree at {Worktree} could not be repaired from its clone at {Clone}; the next start tries again. {Reason}",
                worktree, clone, new GitCommandException(repair, repaired).Message);
        }
    }

    /// <summary>
    /// The clones the core keeps of <paramref name="project"/>'s repos, by the layout: every directory in
    /// its <c>repos</c> directory but one a clone being made occupies, whose name starts with a dot. A
    /// project whose name is not a plain directory name has none.
    /// </summary>
    private IEnumerable<string> ClonesOf(string project)
    {
        if (!RepoLayout.IsPlain(project))
        {
            return [];
        }

        string repos = RepoLayout.ReposPath(homePath, project);
        return Directory.Exists(repos)
            ? [.. Directory.EnumerateDirectories(repos).Where(d => !Path.GetFileName(d).StartsWith('.')).Order(StringComparer.Ordinal)]
            : [];
    }

    /// <summary>
    /// The ended or stopped flow run a worktree listed at <paramref name="path"/> belongs to, or null when it
    /// belongs to none: the flow run the path's last segment names when the path is that flow run's work
    /// path as <paramref name="finalWorkPath"/> gives it, or else the one its parent's last segment names
    /// when the parent is that flow run's work path.
    /// </summary>
    private static async Task<Guid?> FinalFlowRunOfAsync(
        string project, string path, Func<string, Guid, CancellationToken, Task<string?>> finalWorkPath, CancellationToken cancellationToken)
    {
        string trimmed = Path.TrimEndingDirectorySeparator(path);
        foreach (string candidate in new[] { trimmed, Path.GetDirectoryName(trimmed) }.OfType<string>())
        {
            if (FlowRunNamedBy(candidate) is Guid flowRunId
                && await finalWorkPath(project, flowRunId, cancellationToken) is { } workPath
                && RealPath.Same(candidate, workPath))
            {
                return flowRunId;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether <paramref name="path"/> is <paramref name="workPath"/> itself or a folder directly in it,
    /// where a flow run's worktrees are: its one checkout, or one per repo in a project with several.
    /// </summary>
    private static bool AtOrDirectlyUnder(string path, string workPath) =>
        RealPath.Same(path, workPath)
        || (Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) is { } parent && RealPath.Same(parent, workPath));

    /// <summary>
    /// The flow run whose id is the last segment of <paramref name="path"/>, or null when it names none. It
    /// is that flow run's worktree only when the path is also the work path the core gives it, which the
    /// caller checks.
    /// </summary>
    private static Guid? FlowRunNamedBy(string path) =>
        Guid.TryParse(Path.GetFileName(Path.TrimEndingDirectorySeparator(path)), out Guid flowRunId)
            ? flowRunId
            : null;

    /// <summary>
    /// The branch the remote of the repo <paramref name="repo"/> of <paramref name="project"/> reports as
    /// its default, asked through the core's clone with <c>git ls-remote --symref</c> when the step runs
    /// and recorded nowhere. Only the line for the remote's own <c>HEAD</c> counts, and only when it is a
    /// symbolic ref to a branch under <c>refs/heads/</c> whose name <see cref="Accepts"/> holds acceptable.
    /// A remote whose <c>HEAD</c> names no branch, or names one that is not acceptable, answers
    /// <see cref="DefaultBranch.Unnamed"/>; a repo with no usable clone, a git that cannot be started, and
    /// an <c>ls-remote</c> that fails answer <see cref="DefaultBranch.Unreached"/>. It reads no ref and
    /// writes none, so it takes no turn at the clone. A cancellation propagates.
    /// </summary>
    public async Task<DefaultBranch> DefaultBranchAsync(string project, string repo, CancellationToken cancellationToken)
    {
        string clone = RepoLayout.ClonePath(homePath, project, repo);
        if (await UnusableAsync(project, repo, cancellationToken) is { } unusable)
        {
            return new DefaultBranch.Unreached(unusable);
        }

        try
        {
            CommandLine listing = Git.Against(clone, "ls-remote", "--symref", Git.Remote, "HEAD");
            CommandResult listed = await git.TryRunAsync(listing, cancellationToken);
            if (listed is not { Succeeded: true, Truncated: false })
            {
                return new DefaultBranch.Unreached(new GitCommandException(listing, listed).Message);
            }

            string? target = Lines(listed.StandardOutput)
                .Select(l => l.Split('\t', 2))
                .Where(parts => parts is [string symbolic, "HEAD"] && symbolic.StartsWith(SymbolicPrefix, StringComparison.Ordinal))
                .Select(parts => parts[0][SymbolicPrefix.Length..])
                .FirstOrDefault();
            return target switch
            {
                null => new DefaultBranch.Unnamed("the repo's remote reports no default branch: its HEAD names no branch"),
                _ when !target.StartsWith(BranchPrefix, StringComparison.Ordinal) =>
                    new DefaultBranch.Unnamed("the repo's remote reports a default that is not a branch under refs/heads/"),
                _ when !await AcceptsAsync(clone, target[BranchPrefix.Length..], cancellationToken) => new DefaultBranch.Unnamed(
                    "the repo's remote reports a default branch whose name the step does not act on: a name read from the remote must pass git check-ref-format --branch and hold only ASCII letters, digits, '.', '_', '-', and '/'"),
                _ => new DefaultBranch.Named(target[BranchPrefix.Length..]),
            };
        }
        catch (CommandNotStartedException unstarted)
        {
            return new DefaultBranch.Unreached(OutputText.Redact(unstarted.Message));
        }
    }

    /// <summary>
    /// Whether <paramref name="branch"/>, a name read from a remote, is one the module acts on: it holds
    /// only ASCII letters, digits, <c>.</c>, <c>_</c>, <c>-</c>, and <c>/</c>, since the primary branch is
    /// quoted in lever text a person copies into a shell, and <c>git check-ref-format --branch</c> accepts
    /// it, which by itself lets characters such as <c>;</c> and <c>$</c> through.
    /// </summary>
    public static bool Accepts(string branch) =>
        branch.Length > 0 && branch.All(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '.' or '_' or '-' or '/');

    private Task<bool> AcceptsAsync(string clone, string branch, CancellationToken cancellationToken) =>
        AcceptsAsync(clone, branch, Git.Environment, cancellationToken);

    private async Task<bool> AcceptsAsync(string clone, string branch, IReadOnlyDictionary<string, string> environment, CancellationToken cancellationToken) =>
        Accepts(branch)
        && (await git.TryRunAsync(Git.Against(clone, "check-ref-format", "--branch", branch) with { Environment = environment }, cancellationToken)).Succeeded;

    /// <summary>
    /// Why the module cannot use the core's clone of the repo <paramref name="target"/> acts on, or null
    /// when it can. The module makes no clone: one that is missing, or something git does not recognize
    /// as a repository at its path, is the reason, which names the path and what puts a clone there.
    /// </summary>
    public Task<string?> UnusableAsync(RepoTarget target, CancellationToken cancellationToken) =>
        UnusableAsync(target.Project, target.Repo, cancellationToken);

    private Task<string?> UnusableAsync(string project, string repo, CancellationToken cancellationToken) =>
        UnusableAsync(project, repo, Git.Environment, cancellationToken);

    private async Task<string?> UnusableAsync(string project, string repo, IReadOnlyDictionary<string, string> environment, CancellationToken cancellationToken)
    {
        string clone = RepoLayout.ClonePath(homePath, project, repo);
        if (!Directory.Exists(clone) && !File.Exists(clone))
        {
            return $"the node holds no clone of repo '{repo}' of project '{project}' at {clone}, where the daemon makes it; the next daemon start makes it there.";
        }

        CommandResult check = await git.TryRunAsync(Git.Against(clone, "rev-parse", "--is-bare-repository") with { Environment = environment }, cancellationToken);
        return check.Succeeded
            ? null
            : $"{clone} is where the node keeps its clone of repo '{repo}' of project '{project}', and git does not recognize what is there as a repository; move it aside, and the next daemon start makes the clone there.";
    }

    /// <summary>Makes sure the clone's <c>info/exclude</c> holds <see cref="ExcludeLine"/> exactly once, writing it only when it does not.</summary>
    private static void EnsureExcluded(string clone)
    {
        string exclude = Path.Combine(clone, "info", "exclude");
        string[] lines = File.Exists(exclude) ? File.ReadAllText(exclude).ReplaceLineEndings("\n").TrimEnd('\n').Split('\n') : [];
        if (lines.Count(l => l == ExcludeLine) == 1)
        {
            return;
        }

        Directory.CreateDirectory(Path.Combine(clone, "info"));
        string[] kept = [.. lines.Where(l => l.Length > 0 && l != ExcludeLine), ExcludeLine];
        File.WriteAllText(exclude, string.Join('\n', kept) + "\n");
    }

    /// <summary>
    /// Brings the remote's branch <paramref name="branch"/> into the clone's remote-tracking ref for
    /// it and returns the commit it holds, or deletes that ref and returns an empty string when the
    /// remote has no such branch, so the push's lease expects what the remote holds now. A fetch that
    /// fails any other way throws <see cref="GitCommandException"/>.
    /// </summary>
    private async Task<string> FetchParcelBranchAsync(string clone, string branch, CancellationToken cancellationToken)
    {
        string tracking = TrackingRefOf(branch);
        CommandLine fetch = Git.Against(clone, "fetch", "--no-tags", "--quiet", Git.Remote, $"+refs/heads/{branch}:{tracking}");
        CommandResult fetched = await git.TryRunAsync(fetch, cancellationToken);
        if (!fetched.Succeeded && fetched.StandardError.Contains("couldn't find remote ref", StringComparison.Ordinal))
        {
            await git.RunAsync(Git.Against(clone, "update-ref", "-d", tracking), cancellationToken);
            return string.Empty;
        }

        if (fetched is not { Succeeded: true, Truncated: false })
        {
            throw new GitCommandException(fetch, fetched);
        }

        return await RefAsync(clone, tracking, cancellationToken);
    }

    /// <summary>
    /// Brings the project's primary branch into the clone's remote-tracking ref for it and returns
    /// the commit it holds.
    /// </summary>
    private Task<string> FetchPrimaryAsync(string clone, string primaryBranch, CancellationToken cancellationToken) =>
        FetchPrimaryAsync(clone, primaryBranch, Git.Environment, cancellationToken);

    /// <summary><see cref="FetchPrimaryAsync(string, string, CancellationToken)"/>, with the fetch run under <paramref name="environment"/>.</summary>
    private async Task<string> FetchPrimaryAsync(string clone, string primaryBranch, IReadOnlyDictionary<string, string> environment, CancellationToken cancellationToken)
    {
        await git.RunAsync(
            Git.Against(clone, "fetch", "--no-tags", "--quiet", Git.Remote, $"+refs/heads/{primaryBranch}:refs/remotes/{Git.Remote}/{primaryBranch}") with { Environment = environment },
            cancellationToken);
        return (await git.RunAsync(
            Git.Against(clone, "rev-parse", "--verify", "--quiet", $"refs/remotes/{Git.Remote}/{primaryBranch}^{{commit}}"),
            cancellationToken)).Trim();
    }

    /// <summary>The commit the remote's <paramref name="reference"/> holds, read without changing a ref, or an empty string when it has none.</summary>
    private async Task<string> RemoteBranchAsync(string clone, string reference, CancellationToken cancellationToken)
    {
        string listed = await git.RunAsync(Git.Against(clone, "ls-remote", "--refs", Git.Remote, reference), cancellationToken);
        return Lines(listed)
            .Select(l => l.Split('\t', 2))
            .Where(parts => parts is [_, string named] && named == reference)
            .Select(parts => parts[0].Trim())
            .FirstOrDefault() ?? string.Empty;
    }

    /// <summary>The commit <paramref name="reference"/> holds in the clone, or an empty string when it holds none.</summary>
    private async Task<string> RefAsync(string clone, string reference, CancellationToken cancellationToken) =>
        (await git.RunAsync(Git.Against(clone, "for-each-ref", "--format=%(objectname)", reference), cancellationToken)).Trim();

    /// <summary>The paths of the changes git status reports in the worktree at <paramref name="workPath"/>.</summary>
    private async Task<string[]> ChangesAsync(string workPath, CancellationToken cancellationToken)
    {
        string status = await git.RunAsync(Git.In(workPath, "status", "--porcelain", "--untracked-files=all"), cancellationToken);
        return [.. Lines(status).Select(l => l.Length > 3
            ? l[3..]
            : l)];
    }

    /// <summary>Where the commit <paramref name="local"/> stands against <paramref name="remote"/>, which differs from it.</summary>
    private async Task<Ancestry> AncestryAsync(string clone, string local, string remote, CancellationToken cancellationToken) =>
        await IsAncestorAsync(clone, local, remote, cancellationToken)
            ? Ancestry.Behind
            : await IsAncestorAsync(clone, remote, local, cancellationToken)
                ? Ancestry.Ahead
                : Ancestry.Diverged;

    private async Task<bool> IsAncestorAsync(string clone, string ancestor, string descendant, CancellationToken cancellationToken)
    {
        CommandLine check = Git.Against(clone, "merge-base", "--is-ancestor", ancestor, descendant);
        CommandResult result = await git.TryRunAsync(check, cancellationToken);
        return result switch
        {
            { Succeeded: true } => true,
            { ExitCode: 1, TimedOut: false } => false,
            _ => throw new GitCommandException(check, result),
        };
    }

    /// <summary>Where a local branch's commit stands against the remote's branch of the same name.</summary>
    private enum Ancestry
    {
        /// <summary>The remote's commit contains the local one, so the local branch moves forward to it.</summary>
        Behind,

        /// <summary>The local commit contains the remote's, so a push only adds to it.</summary>
        Ahead,

        /// <summary>Each has commits the other does not.</summary>
        Diverged,
    }

    private Task<IReadOnlyList<ListedWorktree>> ListAsync(string clone, CancellationToken cancellationToken) =>
        ListAsync(clone, Git.Environment, cancellationToken);

    private async Task<IReadOnlyList<ListedWorktree>> ListAsync(string clone, IReadOnlyDictionary<string, string> environment, CancellationToken cancellationToken) =>
        ListedWorktree.Parse(await git.RunAsync(Git.Against(clone, "worktree", "list", "--porcelain") with { Environment = environment }, cancellationToken));

    /// <summary>
    /// Removes a listed worktree after logging the paths of the uncommitted changes in it that the removal
    /// discards. The <c>git status</c> that lists them runs as a read-only checkout's commands do, with no
    /// hook, <c>core.fsmonitor</c>, or filter driver run (<see cref="UnhookedEnvironment"/>,
    /// <see cref="UnfilteredEnvironmentAsync"/>); when the filter settings cannot be read, or the status
    /// fails, the changes are logged as unlisted and the worktree is removed all the same. The removal
    /// runs with no hook and <c>core.fsmonitor</c> off too, as the status does.
    /// </summary>
    private async Task DiscardAsync(string clone, ListedWorktree entry, Guid flowRunId, CancellationToken cancellationToken)
    {
        if (!entry.Prunable && Directory.Exists(entry.Path)
            && await StatusAsync(clone, entry, flowRunId, cancellationToken) is { } status)
        {
            string[] changed = status.Succeeded ? [.. Lines(status.StandardOutput).Select(l => l.Length > 3 ? l[3..] : l)] : [];
            if (!status.Succeeded)
            {
                logger.LogWarning(
                    "The uncommitted changes in the worktree of flow run {FlowRun} at {Path} could not be listed (git status exited with code {Code}); the removal discards them unlisted.",
                    ShortId.Of(flowRunId), entry.Path, status.ExitCode);
            }
            else if (status.Truncated)
            {
                logger.LogWarning(
                    "Removing the worktree of flow run {FlowRun} at {Path} discards more uncommitted changes than can be listed; the last of them are to: {Changes}",
                    ShortId.Of(flowRunId), entry.Path, string.Join(", ", changed));
            }
            else if (changed.Length > 0)
            {
                logger.LogWarning(
                    "Removing the worktree of flow run {FlowRun} at {Path} discards uncommitted changes to: {Changes}",
                    ShortId.Of(flowRunId), entry.Path, string.Join(", ", changed));
            }
        }

        await RemoveEntryAsync(clone, entry, UnhookedEnvironment(clone), cancellationToken);
    }

    /// <summary>
    /// The <c>git status</c> of a worktree about to be removed, run with no hook, <c>core.fsmonitor</c>, or
    /// filter driver; null, with the changes logged as unlisted, when its filter settings cannot be read.
    /// </summary>
    private async Task<CommandResult?> StatusAsync(string clone, ListedWorktree entry, Guid flowRunId, CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<string, string> unfiltered;
        try
        {
            unfiltered = await UnfilteredEnvironmentAsync(entry.Path, UnhookedEnvironment(clone), cancellationToken);
        }
        catch (GitCommandException failure)
        {
            logger.LogWarning(
                "The uncommitted changes in the worktree of flow run {FlowRun} at {Path} could not be listed (its filter settings could not be read: {Reason}); the removal discards them unlisted.",
                ShortId.Of(flowRunId), entry.Path, failure.Message);
            return null;
        }

        return await git.TryRunAsync(Git.In(entry.Path, "status", "--porcelain", "--untracked-files=all") with { Environment = unfiltered }, cancellationToken);
    }

    /// <summary>
    /// Removes a worktree entry from the clone. An entry whose directory is gone is pruned, which is
    /// all git keeps of it, after it is unlocked when locked; any other is removed forcibly, its
    /// uncommitted changes and a lock included.
    /// </summary>
    private Task RemoveEntryAsync(string clone, ListedWorktree entry, CancellationToken cancellationToken) =>
        RemoveEntryAsync(clone, entry, Git.Environment, cancellationToken);

    /// <summary><see cref="RemoveEntryAsync(string, ListedWorktree, CancellationToken)"/>, with its commands run under <paramref name="environment"/>.</summary>
    private async Task RemoveEntryAsync(string clone, ListedWorktree entry, IReadOnlyDictionary<string, string> environment, CancellationToken cancellationToken)
    {
        bool gone = entry.Prunable || entry.Locked is not null && !Directory.Exists(entry.Path);
        if (!gone)
        {
            await git.RunAsync(Git.Against(clone, "worktree", "remove", "--force", "--force", entry.Path) with { Environment = environment }, cancellationToken);
            return;
        }

        if (entry.Locked is not null)
        {
            await git.RunAsync(Git.Against(clone, "worktree", "unlock", entry.Path) with { Environment = environment }, cancellationToken);
        }

        await git.RunAsync(Git.Against(clone, "worktree", "prune") with { Environment = environment }, cancellationToken);
    }

    private static IEnumerable<string> Lines(string text) =>
        text.ReplaceLineEndings("\n").Split('\n').Where(l => l.Length > 0);

    private async Task<Held> LockAsync(string clone, CancellationToken cancellationToken)
    {
        SemaphoreSlim gate = locks.GetOrAdd(clone, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        return new Held(gate);
    }

    /// <summary>One clone's turn at running git commands, given back when disposed.</summary>
    private sealed class Held(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }
}
