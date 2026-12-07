using System.Globalization;
using System.Text.RegularExpressions;
using Coanda.Modules.Software.GitHub;
using Coanda.Sdk.Client;
using Coanda.Sdk.Contract;
using Microsoft.Extensions.Logging;

namespace Coanda.Modules.Software.Events;

/// <summary>
/// The module's producer of <see cref="Kind"/> events: while it holds a <see cref="Kind"/> watch for a
/// project, it checks that project every interval and records one event for each open pull request in one
/// of the project's GitHub repos on which the account the project's GitHub token acts as is a requested reviewer.
/// </summary>
/// <remarks>
/// <para>
/// A check reads the token the steps read in the project and the account it acts as (<c>GET /user</c>), then
/// lists the open pull requests of each of the project's repos whose remote names a github.com repository,
/// and of no other repository. A pull request qualifies when GitHub shows it open, based in that same
/// repository, with the token's account among its requested reviewers by numeric id; a team requested to
/// review is not an account, so a request made only to a team, or only to another account, qualifies nothing.
/// </para>
/// <para>
/// The event names no parcel and carries the repo's name, the pull request's number, the requester's login
/// and numeric account id, and <c>&lt;repo&gt;#&lt;number&gt;</c> as a reference composed from the first
/// two. The requester is the one GitHub names on the pull request's <c>review_requested</c> issue event with
/// the highest id among those requesting the token's account, every page of its issue events read, and the
/// external id is built from the repo, the number, and that event's id: a request still standing records
/// nothing new, and a request made again after it was answered or withdrawn is a new issue event and records
/// a new event. Nothing else of the pull request, its title, body, and branches included, is recorded.
/// </para>
/// <para>
/// A pull request requesting the token's account with no such issue event records nothing and is logged
/// as a warning. A failure reading one repo or one pull request is logged and the check goes on to the
/// next; a failure reading the project, the settings, the token, or its account is logged and the project
/// waits for its next check. Disposing stops every project's checks.
/// </para>
/// </remarks>
public sealed partial class ReviewRequests(
    Func<CoreApiClient> core,
    Func<GitHubClient> github,
    GitHubToken tokens,
    TimeProvider clock,
    TimeSpan interval,
    ILogger<ReviewRequests> logger) : IAsyncDisposable
{
    /// <summary>The kind of event the module records when the project's token account is asked to review a pull request.</summary>
    public const string Kind = $"{SoftwareSteps.Module}/review-requested";

    /// <summary>The event field naming the repo, as the project registers it.</summary>
    public const string RepoField = "repo";

    /// <summary>The event field naming the pull request by its number.</summary>
    public const string PullRequestField = "pull-request";

    /// <summary>The event field holding the requester's login.</summary>
    public const string RequesterField = "requester";

    /// <summary>The event field holding the requester's numeric GitHub account id.</summary>
    public const string RequesterIdField = "requester-id";

    /// <summary>The event field holding <c>&lt;repo&gt;#&lt;number&gt;</c>.</summary>
    public const string ReferenceField = "reference";

    private readonly WatchedChecks checks = new(Kind, clock, interval);

    /// <summary>
    /// Holds <paramref name="request"/>'s watches as the project's whole set, replacing the set an earlier
    /// request carried. A project whose set holds a <see cref="Kind"/> watch is checked every interval from
    /// now; one whose set no longer holds one stops being checked, and once this returns no check of it runs.
    /// </summary>
    public Task WatchAsync(WatchRequest request, CancellationToken cancellationToken) =>
        checks.WatchAsync(request, CheckAsync, cancellationToken);

    /// <summary>
    /// Checks <paramref name="project"/> once and records an event for each pull request that qualifies. It
    /// throws only on cancellation; every other failure is logged.
    /// </summary>
    public async Task CheckAsync(string project, CancellationToken cancellationToken)
    {
        CoreApiClient api = core();
        GitHubClient client = github();
        List<(CoreRepo Repo, GitHubRepository Repository)> repos = [];
        string token;
        GitHubAccount account;
        try
        {
            CoreProject record = await api.ProjectAsync(project, cancellationToken);
            foreach (CoreRepo repo in record.Repos)
            {
                if (GitHubRepository.Parse(repo.Remote) is { } repository)
                {
                    repos.Add((repo, repository));
                }
            }

            if (repos.Count == 0)
            {
                return;
            }

            CoreModuleSettings settings = await api.ModuleSettingsAsync(project, SoftwareSteps.Module, cancellationToken);
            token = await tokens.ReadAsync(settings.CredentialProfile, cancellationToken);
            account = await client.AccountAsync(token, cancellationToken);
        }
        catch (Exception failure) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(failure, "Checking project {Project} for review requests failed reading the project, the module's settings, the GitHub token, or the account it acts as; the next check tries again.", project);
            return;
        }

        foreach ((CoreRepo repo, GitHubRepository repository) in repos)
        {
            IReadOnlyList<GitHubOpenPullRequest> open;
            try
            {
                open = await client.OpenPullRequestsAsync(repository, token, cancellationToken);
            }
            catch (Exception failure) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogError(failure, "Checking repo {Repo} of project {Project} for review requests failed listing its open pull requests; the next check tries again.", repo.Name, project);
                continue;
            }

            foreach (GitHubOpenPullRequest pullRequest in open.Where(p => Requests(p, repository, account)))
            {
                try
                {
                    if (await RequestedAsync(client, project, repo, repository, pullRequest.Number, account, token, cancellationToken) is { } requested)
                    {
                        await api.RecordEventAsync(requested, cancellationToken);
                        // Recording the same request again is a no-op the core answers alike, so this is noted only at debug.
                        logger.LogDebug(
                            "Recorded {Kind} in project {Project}: pull request {PullRequest} of repo {Repo} requests the review of the token's account.",
                            Kind, project, pullRequest.Number, repo.Name);
                    }
                }
                catch (Exception failure) when (!cancellationToken.IsCancellationRequested)
                {
                    logger.LogError(failure, "Checking pull request {PullRequest} of repo {Repo} in project {Project} for a review request failed; the next check tries again.", pullRequest.Number, repo.Name, project);
                }
            }
        }
    }

    public ValueTask DisposeAsync() => checks.DisposeAsync();

    /// <summary>The external id of the event for the review request GitHub recorded as issue event <paramref name="issueEvent"/> on pull request <paramref name="number"/> of <paramref name="repo"/>.</summary>
    public static string ExternalIdOf(string repo, int number, long issueEvent) =>
        string.Create(CultureInfo.InvariantCulture, $"{repo}#{number}@{issueEvent}");

    /// <summary>The reference an event carries for pull request <paramref name="number"/> of <paramref name="repo"/>.</summary>
    public static string ReferenceOf(string repo, int number) =>
        string.Create(CultureInfo.InvariantCulture, $"{repo}#{number}");

    /// <summary>Whether <paramref name="pullRequest"/> is open, based in <paramref name="repository"/>, and requests <paramref name="account"/>'s review.</summary>
    private static bool Requests(GitHubOpenPullRequest pullRequest, GitHubRepository repository, GitHubAccount account) =>
        pullRequest.IsOpen
        && pullRequest.Number > 0
        && string.Equals(pullRequest.BaseRepository, repository.ToString(), StringComparison.OrdinalIgnoreCase)
        && pullRequest.RequestedReviewerIds.Contains(account.Id);

    /// <summary>
    /// The event to record for pull request <paramref name="number"/>, from its latest review request of
    /// <paramref name="account"/>, or null, logged, when its issue events hold none.
    /// </summary>
    private async Task<RecordedEvent?> RequestedAsync(
        GitHubClient client,
        string project,
        CoreRepo repo,
        GitHubRepository repository,
        int number,
        GitHubAccount account,
        string token,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<GitHubReviewRequest> requests = await client.ReviewRequestsAsync(repository, number, token, cancellationToken);
        GitHubReviewRequest? latest = requests.Where(r => r.RequestedReviewerId == account.Id).MaxBy(r => r.Id);
        if (latest is null)
        {
            logger.LogWarning(
                "Pull request {PullRequest} of repo {Repo} in project {Project} requests the review of the token's account, but none of its issue events records that request; nothing is recorded for it.",
                number, repo.Name, project);
            return null;
        }

        GitHubAccount requester = latest.Requester is { } named && Login().IsMatch(named.Login)
            ? named
            : throw new InvalidOperationException(
                string.Create(CultureInfo.InvariantCulture, $"GitHub names no requester with a login on issue event {latest.Id}, the latest review request of the token's account."));
        return new RecordedEvent(
            project,
            Kind,
            ExternalIdOf(repo.Name, number, latest.Id),
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [RepoField] = repo.Name,
                [PullRequestField] = number.ToString(CultureInfo.InvariantCulture),
                [RequesterField] = requester.Login,
                [RequesterIdField] = requester.Id.ToString(CultureInfo.InvariantCulture),
                [ReferenceField] = ReferenceOf(repo.Name, number),
            },
            null);
    }

    /// <summary>
    /// A GitHub login: letters, digits, hyphens, and underscores, starting with a letter or digit, at most 39 of
    /// them, with a bot's <c>[bot]</c> after them. The underscore is there for managed user accounts, whose logins
    /// are a handle, an underscore, and the enterprise's short code.
    /// </summary>
    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9_\-]{0,38}(?:\[bot\])?\z")]
    private static partial Regex Login();
}
