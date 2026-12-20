using Coanda.Modules.Software.Repositories;
using Coanda.Sdk.Commands;

namespace Coanda.Modules.Software.Steps;

/// <summary>The levers the module's pauses carry: what a person acts on to get a paused flow run moving again.</summary>
public static class Levers
{
    /// <summary>Names the step a resume performs again, in the words the core's own pauses use.</summary>
    public static string PerformAgain(string step) => $"Resume the flow run to perform step '{step}' again.";

    /// <summary>
    /// Names the software module's setting <paramref name="setting"/> a step needs and the command that
    /// gives it a value in the project, after which a resume performs the step again. <paramref name="exampleNames"/>
    /// are the names placed inside <paramref name="example"/>; when one of them, the project, or the setting may not
    /// stand in a copied command, the lever gives no command and says why (<see cref="CopiedCommand.Withheld"/>).
    /// </summary>
    public static string SetSetting(string step, string project, string setting, string example, IReadOnlyList<string> exampleNames) =>
        SoftwareSettings.SetCommand(project, setting, example, exampleNames) is { } command
            ? $"Give the software module's setting '{setting}' a value in project '{project}' ({command}), then resume the flow run to perform step '{step}' again."
            : $"Give the software module's setting '{setting}' a value in project '{project}', then resume the flow run to perform step '{step}' again. {CopiedCommand.Withheld(SoftwareSettings.SetVerbs)}";

    /// <summary>
    /// Names the task's repos field and the command that sets it to the one repo the task works in, after
    /// which a resume performs the step again. When the parcel or the project may not stand in a copied command,
    /// the lever gives no command and says why.
    /// </summary>
    public static string NameRepo(string step, string project, string parcel, IReadOnlyList<string> repos)
    {
        string set = $"Set the task's '{SoftwareSettings.ReposField}' field to the one repo it works in, which is one of {string.Join(", ", repos.Select(r => $"'{r}'"))}";
        string resume = $"then resume the flow run to perform step '{step}' again.";
        return CopiedCommand.MayCarryAll(parcel, SoftwareSettings.ReposField, project)
            ? $"{set} (coa parcel set {parcel} {SoftwareSettings.ReposField} --item <repo> --project {project}), {resume}"
            : $"{set}, {resume} {CopiedCommand.Withheld("coa parcel set")}";
    }

    /// <summary>
    /// Names the way out of a flow run on a parcel whose type version declares no repos field in a project
    /// with more than one repo: nothing can name the repo while the parcel keeps that version, so the flow run is stopped.
    /// </summary>
    public static string NoReposField(string step) =>
        $"Stop the flow run; performing step '{step}' again would find no '{SoftwareSettings.ReposField}' field to name the repo by and pause the same way, while a task that keeps a type version declaring the field, created under it or migrated onto it (coa parcel migrate), can name it.";

    /// <summary>
    /// Names the way out of a flow run whose checkout step, in a project with several repos, found a repo
    /// whose name cannot be a folder of the work path: a repo keeps its name, so the flow run is stopped.
    /// </summary>
    public static string RepoNameUnusable(string step) =>
        $"Stop the flow run; a repo keeps the name it was registered with, so performing step '{step}' again would find the same name and pause the same way.";

    /// <summary>
    /// Names the way out of a flow run whose pull request's head is in a repository other than the one the
    /// parcel works in: a pull request's head repository never changes, so performing the step again refuses it the same way.
    /// </summary>
    public static string HeadElsewhere(string step) =>
        $"Stop the flow run; the pull request's head is in another repository, which never changes, so performing step '{step}' again would refuse it the same way.";

    /// <summary>
    /// Names the way out of a flow run in a project with no repos: no command adds a repo to a registered
    /// project, so nothing can give the step a repo to act on, and the flow run is stopped.
    /// </summary>
    public static string NoRepos(string step, string project) =>
        $"Stop the flow run; project '{project}' has no repo to act on, so performing step '{step}' again would pause the same way.";

    /// <summary>
    /// Names the software module's credential profile setting, whose selected profile yields no GitHub
    /// token, and the command that selects one, after which a resume performs the step again. The profile
    /// selected is the only place a token is read from, so no other account stands in for it.
    /// </summary>
    public static string SelectProfile(string step, string project, string? tokenPath)
    {
        bool given = CopiedCommand.MayCarryAll(project, SoftwareSteps.Module);
        string profiles = $"one of this node's credential profiles that holds a GitHub token for the software module's setting '{CredentialProfileSetting}' in project '{project}'";
        string select = given
            ? $"{profiles} (coa project module select-profile {project} {SoftwareSteps.Module} <profile>)"
            : profiles;
        string fix = tokenPath is null
            ? $"Select {select}"
            : $"Put a GitHub token in {tokenPath}, or select {select}";
        string resume = $"{fix}, then resume the flow run to perform step '{step}' again.";
        return given
            ? resume
            : $"{resume} {CopiedCommand.Withheld("coa project module select-profile")}";
    }

    /// <summary>The name the credential profile setting goes by wherever a module's settings are listed by name.</summary>
    public const string CredentialProfileSetting = "credential-profile";

    /// <summary>
    /// Names the way out of a flow run whose push someone else's update of the branch on the remote
    /// refused: a resume pushes with the same lease and is refused the same way, while a new flow run's
    /// worktree step fetches the branch and builds on what the remote holds.
    /// </summary>
    public static string RemoteBranchMoved(string step) =>
        $"Stop the flow run and start a new one on the parcel; someone else updated its branch on the remote, so performing step '{step}' again would push with the same lease and be refused the same way, while a new flow run's worktree step fetches the branch and builds on the remote's commits.";

    /// <summary>
    /// Names the recoveries from a push refused because the branch's head is not <paramref name="reviewed"/>,
    /// the head the flow run's latest review-diff result recorded. The review-diff step records the work
    /// path's HEAD, while the push sends <paramref name="branch"/> as the clone holds it, so the two differ
    /// when a commit was made on the branch after the diff, and also when the work path's HEAD was detached
    /// or on a branch a session made, where the parcel's branch is behind the recorded head. Performing the
    /// step again as things stand would find the same head and pause the same way, so the lever offers two
    /// ways that pass the check, true in each of those states: moving the parcel's branch to the recorded
    /// head and checking it out in the flow run's work path with one git command, which leaves the branch
    /// holding what the reviewers' diff was taken from and no commit the recorded head does not, then
    /// resuming; or stopping the flow run, which removes its worktree but leaves the branch in the clone,
    /// and starting a new one on the parcel, whose build step builds on the parcel's branch as that flow
    /// run's worktree step checks it out before its gates, review diff, and reviews run on what the branch
    /// then holds. The step that recorded the head is named <paramref name="reviewStep"/>, the flow run's own
    /// name for it, since a project's flow may name its review-diff step otherwise.
    /// </summary>
    public static string ReviewedHeadMoved(string step, string workPath, string branch, string reviewed, string reviewStep) =>
        $"Performing step '{step}' again as things stand would find the same head and pause the same way. "
        + $"Either move {branch} to {reviewed}, the head step '{reviewStep}' recorded, and check it out in the flow run's work path (git -C {workPath} checkout -B {branch} {reviewed}), which leaves {branch} holding no commit that {reviewed} does not, then resume the flow run to perform step '{step}' again; "
        + $"or stop the flow run and start a new one on the parcel, whose build step builds on {branch} as that flow run's worktree step checks it out, before its gates, review diff, and reviews run on what {branch} then holds.";

    /// <summary>
    /// Names the recovery from a push refused because a commit it would send tracks <c>.coanda</c>. Neither
    /// performing the step again nor adding a commit that deletes <c>.coanda</c> is a way out, since the
    /// push checks every commit it would send that origin's remote-tracking refs in the clone do not reach,
    /// and both leave the offending one among them. The person stops the flow run, which removes its
    /// worktree, then either rewrites the branch in a worktree of their own cut from the node's clone, which
    /// is bare, editing only the commits that add or change a path there, since once the first is rewritten
    /// the later ones no longer hold the paths and a <c>git rm -r</c> at their stop would fail, and removing
    /// the paths with <c>git rm -r</c>, which also deletes them from the worktree, and removes that
    /// worktree, because one left holding the branch at a path that is no flow run's work path pauses the
    /// next worktree step, or deletes the branch in the clone, so the next worktree starts from the remote's
    /// branch when the remote holds one and from the primary branch otherwise. The worktree step accepts a
    /// rewritten branch while the remote still holds the commit this node last pushed for the parcel, and a
    /// new flow run's gates and reviews run on it before its open-pr pushes it. The text names the clone's
    /// path once and every command refers to it as <c>&lt;clone&gt;</c>, as they refer to the worktree's
    /// path as <c>&lt;path&gt;</c>, so the lever stays within what the window carries of one value however
    /// long the clone's path is. Its command listing the commits a push would send runs the check's own
    /// <c>rev-list</c> arguments (<see cref="ProjectClones.UnpushedArguments"/>) with the branch's name in
    /// place of its head.
    /// </summary>
    public static string CoandaPushed(string step, string clone, string branch) =>
        $"Performing step '{step}' again, or adding a commit that deletes .coanda, would be refused the same way, since the push checks every commit it would send that origin's remote-tracking refs in the clone do not reach. "
        + $"First, stop the flow run. Then rewrite {branch} so that none of the commits a push of it would send tracks .coanda: add a worktree of it from the node's clone at {clone}, called <clone> below, at a path outside the daemon's work paths (git --git-dir=<clone> worktree add <path> {branch}), "
        + $"and rewrite there, without pushing, the commits a push would send, which git --git-dir=<clone> {string.Join(' ', ProjectClones.UnpushedArguments(branch))} lists (git rebase -i <the oldest of them>^, marking to edit each one that adds or changes a path under .coanda in any letter case, which git log --name-only shows, and at each stop removing with git rm -r whatever is still tracked there, which also deletes it from the worktree; a stop where nothing is left there, because an earlier edit already removed it, needs only git rebase --continue, and a conflict over a path there that an earlier edit deleted is resolved with git rm as well; drop any commit left empty). "
        + "Remove that worktree afterwards (git --git-dir=<clone> worktree remove <path>). "
        + $"Alternatively, delete the branch in the clone (git --git-dir=<clone> branch -D {branch}); the next worktree then starts from the remote's branch when the remote holds one, and from the primary branch otherwise. "
        + "Finally, start a new flow run on the parcel, whose gates and reviews run on the rewritten branch.";

    /// <summary>
    /// Names the way out of a rebase that found the flow run's worktree or branch other than the step
    /// left them: a resume finds them the same way and pauses again.
    /// </summary>
    public static string RebaseRefused(string step) =>
        $"Stop the flow run; performing step '{step}' again would find the branch and its worktree as they are now and pause the same way.";

    /// <summary>
    /// Names the git commands that give <paramref name="user"/>, the user the daemon runs as, the
    /// committer identity a rebase's commits need, after which a resume performs the step again.
    /// </summary>
    public static string CommitterIdentity(string step, string user) =>
        $"Give the user the daemon runs as ({user}) a committer identity, by running as that user git config --global user.name \"<name>\" and git config --global user.email \"<email>\", then resume the flow run to perform step '{step}' again.";

    /// <summary>
    /// Names the recovery from a rebase onto the primary branch that stopped on a conflict. Resolving
    /// a conflict is a code change, so it goes through build, whose gates and three reviews run on it:
    /// the person rebases the branch in a worktree of their own cut from the node's clone, which is
    /// bare, fetching the primary branch first because the clone's copy of it is only as fresh as its
    /// last fetch, and removes that worktree before moving the task back, because a worktree left
    /// holding the branch at a path that is no flow run's work path pauses the build's worktree step. That
    /// step accepts the rewritten branch while the remote still holds the commit this node last pushed
    /// for the parcel, and the build's open-pr pushes it.
    /// </summary>
    public static string RebaseConflict(string clone, string branch, string primaryBranch) =>
        $"Stop the flow run. Then add a worktree of {branch} from the node's clone at {clone}, at a path outside the daemon's work paths (git --git-dir={clone} worktree add <path> {branch}); "
        + $"in it, fetch {primaryBranch} (git fetch origin {primaryBranch}) and rebase {branch} onto it (git rebase origin/{primaryBranch}), resolving the conflicts, without pushing. "
        + $"Remove that worktree (git --git-dir={clone} worktree remove <path>), and move the task back to build, so the build flow gates, reviews, and pushes the resolved branch and a merge follows.";
}
