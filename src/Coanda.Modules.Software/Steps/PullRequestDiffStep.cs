using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Coanda.Modules.Software.GitHub;
using Coanda.Modules.Software.Repositories;
using Coanda.Sdk.Client;
using Coanda.Sdk.Contract;

namespace Coanda.Modules.Software.Steps;

/// <summary>
/// Makes the flow run's work path a detached checkout of the head of the pull request the parcel's
/// <c>pull-request</c> field names, in the GitHub repository of the repo the parcel works in
/// (<see cref="StepTargets.RepoAsync"/>), and writes the pull request's diff and commit history beside it,
/// for a reviewer that reads only the work path and cannot run git. It answers done with the
/// <c>pull-request</c> number, the <c>head</c> it checked out, and the <c>base</c> it diffed from.
/// <para>
/// The step inspects the pull request on GitHub first, and refuses one whose head is in a repository other
/// than the parcel's, compared without regard to letter case, or whose head repository GitHub reports as
/// absent, before any git fetch runs or any worktree is added: that pauses with a lever to stop the flow run,
/// since the head's repository never changes. A pull request that is not open, a field with no value or no
/// positive number, a remote that is not a github.com repository, and a GitHub request that fails each pause
/// to be performed again, before any fetch; a GitHub token the project's credential profile cannot give
/// pauses with the lever <see cref="GatedMergeStep"/> gives for it. The checkout, the diff, and the log are
/// <see cref="ProjectClones.CheckOutPullRequestAsync"/>'s, which fetches the head by
/// <c>refs/pull/&lt;number&gt;/head</c> and refuses a head other than the one GitHub reported.
/// </para>
/// <para>
/// <see cref="DiffPath"/> holds the diff from the merge base of the head and the pull request's base
/// branch, as just fetched, to the head. <see cref="LogPath"/> holds every commit reachable from the head and
/// not from that merge base, merges included, newest first, each as a record of these lines:
/// <c>commit &lt;full commit id&gt;</c>, <c>author &lt;name&gt; &lt;&lt;email&gt;&gt;</c>,
/// <c>date &lt;author date in strict ISO 8601&gt;</c>, an empty line, and the full commit message with every
/// line indented by four spaces, followed by an empty line that ends the record
/// (<see cref="ProjectClones.PullRequestLogFormat"/>). Both files are removed once the repo is chosen,
/// before the pull request is inspected, and are written only once both have been produced for the head
/// inspected, so neither is at its path unless the step answers done; one that cannot be produced or
/// written pauses with the perform-again lever.
/// The checkout is removed at the flow run's end or stop as the read-only checkout's is.
/// </para>
/// </summary>
public sealed class PullRequestDiffStep(ProjectClones clones, GitHubToken tokens, Func<GitHubClient> github) : ISoftwareStep
{
    /// <summary>The diff's file name under <see cref="ReviewDiffFile.DirectoryName"/>.</summary>
    public const string DiffFileName = ReviewDiffFile.FileName;

    /// <summary>The log's file name under <see cref="ReviewDiffFile.DirectoryName"/>.</summary>
    public const string LogFileName = "review.log";

    /// <summary>The diff, relative to the work path.</summary>
    public const string DiffPath = ReviewDiffFile.DirectoryName + "/" + DiffFileName;

    /// <summary>The log, relative to the work path.</summary>
    public const string LogPath = ReviewDiffFile.DirectoryName + "/" + LogFileName;

    public string Name => SoftwareSteps.PullRequestDiff;

    public async Task<DispatchAnswer> DispatchAsync(StepContext context, CancellationToken cancellationToken)
    {
        DispatchRequest request = context.Request;
        CoreProject project;
        try
        {
            project = await context.Core.ProjectAsync(request.Project, cancellationToken);
        }
        catch (CoreApiException missing)
        {
            return await context.PerformAgainAsync($"has no repository to check a pull request out from: {missing.Message}", cancellationToken);
        }

        if ((await StepTargets.RepoAsync(context, project, cancellationToken)).Lacks(out CoreRepo? repo, out DispatchAnswer? pause))
        {
            return pause;
        }

        if (Removed(request.WorkPath) is { } stuck)
        {
            return await context.PerformAgainAsync(
                $"could not remove the {DiffPath} or {LogPath} an earlier performance left in the work path, so a reviewer could read it as this performance's: {stuck}",
                cancellationToken);
        }

        CoreParcel parcel = await context.ParcelAsync(cancellationToken);
        if (parcel.ValueOf(OpenPrStep.PullRequestField)?.Reference is not { } reference)
        {
            return await context.PerformAgainAsync(
                $"has no pull request to check out: the parcel's {OpenPrStep.PullRequestField} field has no value.", cancellationToken);
        }

        if (!int.TryParse(reference.Id, NumberStyles.None, CultureInfo.InvariantCulture, out int number) || number <= 0)
        {
            return await context.PerformAgainAsync(
                $"has no pull request to check out: the parcel's {OpenPrStep.PullRequestField} field holds '{reference.Id}', which is no pull request number.", cancellationToken);
        }

        if (GitHubRepository.Parse(repo.Remote) is not { } repository)
        {
            return await context.PerformAgainAsync(
                $"checked nothing out: the remote '{GitHubRepository.Redact(repo.Remote)}' of repo '{repo.Name}' in project '{project.Name}' is not a github.com repository in a form the step reads ({GitHubRepository.Forms}).",
                cancellationToken);
        }

        string token;
        try
        {
            token = await tokens.ReadAsync((await context.SettingsAsync(cancellationToken)).CredentialProfile, cancellationToken);
        }
        catch (GitHubProfileTokenException failing)
        {
            return await context.PausedAsync(
                $"checked nothing out: no GitHub token is available, because {failing.Message}",
                step => Levers.SelectProfile(step, project.Name, failing.TokenPath),
                cancellationToken);
        }
        catch (GitHubTokenUnavailableException missing)
        {
            return await context.PerformAgainAsync($"checked nothing out: no GitHub token is available, because {missing.Message}", cancellationToken);
        }

        string named = $"pull request #{number} in {repository}";
        GitHubPullRequestState pullRequest;
        try
        {
            pullRequest = await github().PullRequestAsync(repository, number, token, cancellationToken);
        }
        catch (GitHubRefusedException refused)
        {
            return await context.PerformAgainAsync(
                refused.Status == HttpStatusCode.NotFound
                    ? $"checked nothing out: GitHub knows no {named}: {refused.Message}"
                    : $"checked nothing out: {refused.Message}",
                cancellationToken);
        }
        catch (HttpRequestException unreached)
        {
            return await context.PerformAgainAsync($"checked nothing out: it could not reach GitHub: {unreached.Message}", cancellationToken);
        }

        if (!string.Equals(pullRequest.HeadRepository, repository.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            string where = pullRequest.HeadRepository is { } other
                ? $"in the repository {other}"
                : "in a repository GitHub reports as absent";
            return await context.PausedAsync(
                $"refused {named}: its head is {where}, not in {repository}, the repository the parcel works in, so nothing was fetched or checked out.",
                Levers.HeadElsewhere,
                cancellationToken);
        }

        if (!pullRequest.IsOpen)
        {
            return await context.PerformAgainAsync($"checked nothing out: {named} is {(pullRequest.Merged ? "merged" : "closed")}, not open.", cancellationToken);
        }

        PullRequestCheckout checkout = await clones.CheckOutPullRequestAsync(
            project.Name, repo.Name, number, pullRequest.HeadSha, pullRequest.BaseRef, request.WorkPath, cancellationToken);
        return checkout switch
        {
            PullRequestCheckout.Ready ready => await WriteAsync(context, number, ready, cancellationToken),
            PullRequestCheckout.Refused refused => await context.PerformAgainAsync($"wrote no {DiffPath} or {LogPath}: {refused.Reason}", cancellationToken),
            _ => throw new InvalidOperationException($"A pull request checkout ended in a way the pull request diff step does not know: {checkout.GetType().Name}."),
        };
    }

    /// <summary>Writes the diff and the log, answering done, or, when either cannot be written, pausing once neither is left at its path.</summary>
    private async Task<DispatchAnswer> WriteAsync(StepContext context, int number, PullRequestCheckout.Ready ready, CancellationToken cancellationToken)
    {
        string workPath = context.Request.WorkPath;
        try
        {
            ReviewDiffFile.Write(workPath, DiffFileName, ready.Diff);
            ReviewDiffFile.Write(workPath, LogFileName, ready.Log);
        }
        catch (Exception unwritten) when (unwritten is IOException or UnauthorizedAccessException)
        {
            string left = Removed(workPath) is { } stuck
                ? $", and could not remove what the write left there either: {stuck}"
                : string.Empty;
            return await context.PerformAgainAsync($"could not write {DiffPath} and {LogPath} ({unwritten.Message}){left}", cancellationToken);
        }

        return Results.DoneWith(Name, ("pull-request", JsonValue.Create(number)), ("head", ready.Head), ("base", ready.Base));
    }

    /// <summary>Removes both files from the work path, returning null once both are gone, or why one could not be removed.</summary>
    private static string? Removed(string workPath)
    {
        try
        {
            ReviewDiffFile.Remove(workPath, DiffFileName);
            ReviewDiffFile.Remove(workPath, LogFileName);
            return null;
        }
        catch (Exception failed) when (failed is IOException or UnauthorizedAccessException)
        {
            return failed.Message;
        }
    }
}
