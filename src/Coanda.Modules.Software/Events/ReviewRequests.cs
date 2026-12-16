using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Coanda.Modules.Software.GitHub;
using Coanda.Sdk.Client;
using Coanda.Sdk.Contract;
using Microsoft.Extensions.Logging;

namespace Coanda.Modules.Software.Events;

/// <summary>
/// The module's producer of <see cref="Kind"/> events: while it holds a <see cref="Kind"/> watch for a
/// project, it checks that project every interval and records one event for each open pull request in one
/// of the project's GitHub repos on which the account the project's GitHub token acts as is a requested reviewer,
/// when the event matches at least one of those watches' filters.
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
/// two. It also carries two facts as <c>true</c> or <c>false</c>: <see cref="RequesterListedField"/>, whether the
/// requester's id is in the project's <see cref="SoftwareSettings.ReviewRequesters"/> as this check read it,
/// and <see cref="HeadInRepoField"/>, whether GitHub reports the pull request's head repository and it is the
/// repository the repo's remote names, compared without regard to letter case. The requester is the one GitHub
/// names on the pull request's <c>review_requested</c> issue event with the highest id among those requesting
/// the token's account, every page of its issue events read, and the external id is built from the repo, the
/// number, and that event's id: a request still standing records nothing new, and a request made again after it
/// was answered or withdrawn is a new issue event and records a new event. Nothing else of the pull request, its
/// title, body, and branches included, is recorded.
/// </para>
/// <para>
/// An event is recorded only when it matches at least one of the project's <see cref="Kind"/> watches, each
/// filter's field holding exactly the filter's value, so a watch with no filters takes every request. One that
/// matches none is not recorded at all, and so is not yet the core's: a request still standing when a later
/// check finds it matching, as when its account is listed after it was made, is recorded then. A request not
/// recorded is logged at information the first time a check finds it and at debug while it stays standing, and a
/// new request on the same pull request is logged at information again. A pull request whose head-in-repo fact,
/// known from the listing, already rules out every held watch has none of its issue events read; it is logged at
/// information the first time and at debug while it stays open and requesting the token's account.
/// </para>
/// <para>
/// A project whose <see cref="SoftwareSettings.ReviewRequesters"/> lists no account, and each of whose
/// <see cref="Kind"/> watches filters <see cref="RequesterListedField"/> on <c>true</c>, can have no request
/// recorded, so its check reads neither its token nor GitHub once it has read the settings. A watch with no
/// filter on that field still takes an unlisted requester, and a project holding one is checked as any other.
/// The first check that skips the project logs it at information, and each later one at debug, until a check
/// reads the settings and does not skip.
/// </para>
/// <para>
/// A pull request requesting the token's account with no such issue event records nothing and is logged
/// as a warning. A failure reading one repo or one pull request is logged and the check goes on to the
/// next; a failure reading the project, the settings, the token, or its account is logged and the project
/// waits for its next check. Each of those failures is logged at error, except that one whose message is
/// the message of the last failure logged at error for the same project, repo, or pull request, with no
/// successful check of it in between, is logged at debug, so a failure that persists across checks is
/// reported once and not every interval. When a project's checks stop, everything remembered about it is
/// forgotten, so a restart reports afresh. Disposing stops every project's checks.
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

    /// <summary>
    /// The event field holding <c>true</c> when the requester's numeric id is in the project's
    /// <see cref="SoftwareSettings.ReviewRequesters"/> as the check read it, and <c>false</c> otherwise.
    /// </summary>
    public const string RequesterListedField = "requester-listed";

    /// <summary>
    /// The event field holding <c>true</c> when the pull request's head repository, as GitHub reports it, is the
    /// repository the repo's remote names, compared without regard to letter case, and <c>false</c> otherwise,
    /// including when GitHub reports none.
    /// </summary>
    public const string HeadInRepoField = "head-in-repo";

    private readonly WatchedChecks checks = new(Kind, clock, interval, logger);
    private readonly RepeatedFailures<string> projectFailures = new();
    private readonly RepeatedFailures<(string Project, string Repo)> repoFailures = new();
    private readonly RepeatedFailures<(string Project, string Repo, int Number)> pullRequestFailures = new();
    private readonly RepeatedNotices<string> skipping = new();
    private readonly RepeatedNotices<(string Project, string Repo, int Number)> unrecorded = new();
    private readonly RepeatedNotices<(string Project, string Repo, int Number)> headRuledOut = new();

    /// <summary>
    /// Holds <paramref name="request"/>'s watches as the project's whole set, replacing the set an earlier
    /// request carried. A project whose set holds a <see cref="Kind"/> watch is checked every interval from
    /// now; one whose set no longer holds one stops being checked, and once this returns no check of it runs and
    /// nothing the checks remembered about it is held.
    /// </summary>
    public Task WatchAsync(WatchRequest request, CancellationToken cancellationToken) =>
        checks.WatchAsync(request, CheckAsync, Forget, cancellationToken);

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
        IReadOnlySet<long> listed;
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
                projectFailures.Succeeded(project);
                return;
            }

            CoreModuleSettings settings = await api.ModuleSettingsAsync(project, SoftwareSteps.Module, cancellationToken);
            listed = RequestersOf(settings);
            if (listed.Count == 0 && !checks.MayMatch(project, RequesterListedField, Fact(false)))
            {
                logger.Log(
                    skipping.LevelOf(project, string.Empty),
                    "Project {Project} lists no review requester and each of its {Kind} watches takes only a listed requester, so no request can be recorded and nothing is read from GitHub.",
                    project,
                    Kind);
                projectFailures.Succeeded(project);
                return;
            }

            skipping.Forget(project);

            token = await tokens.ReadAsync(settings.CredentialProfile, cancellationToken);
            account = await client.AccountAsync(token, cancellationToken);
            projectFailures.Succeeded(project);
        }
        catch (Exception failure) when (!cancellationToken.IsCancellationRequested)
        {
            logger.Log(
                projectFailures.LevelOf(project, failure),
                failure,
                "Checking project {Project} for review requests failed reading the project, the module's settings, the GitHub token, or the account it acts as; the next check tries again.",
                project);
            return;
        }

        foreach ((CoreRepo repo, GitHubRepository repository) in repos)
        {
            IReadOnlyList<GitHubOpenPullRequest> open;
            try
            {
                open = await client.OpenPullRequestsAsync(repository, token, cancellationToken);
                repoFailures.Succeeded((project, repo.Name));
            }
            catch (Exception failure) when (!cancellationToken.IsCancellationRequested)
            {
                logger.Log(
                    repoFailures.LevelOf((project, repo.Name), failure),
                    failure,
                    "Checking repo {Repo} of project {Project} for review requests failed listing its open pull requests; the next check tries again.",
                    repo.Name,
                    project);
                continue;
            }

            GitHubOpenPullRequest[] requesting = [.. open.Where(p => Requests(p, repository, account))];
            // A pull request no longer open, or no longer requesting the account, is checked no more.
            bool Gone((string Project, string Repo, int Number) key) =>
                key.Project == project && key.Repo == repo.Name && !requesting.Any(p => p.Number == key.Number);
            pullRequestFailures.Forget(Gone);
            unrecorded.Forget(Gone);
            headRuledOut.Forget(Gone);
            foreach (GitHubOpenPullRequest pullRequest in requesting)
            {
                (string Project, string Repo, int Number) key = (project, repo.Name, pullRequest.Number);
                if (!HeadIn(pullRequest, repository) && !checks.MayMatch(project, HeadInRepoField, Fact(false)))
                {
                    // Its head not being in the repo rules out every held watch, so none of its issue events is read.
                    logger.Log(
                        headRuledOut.LevelOf(key, string.Empty),
                        "Pull request {PullRequest} of repo {Repo} in project {Project} requests the review of the token's account, but its head is not in the repo and none of the project's {Kind} watches takes such a pull request; none of its issue events is read and nothing is recorded for it.",
                        pullRequest.Number,
                        repo.Name,
                        project,
                        Kind);
                    unrecorded.Forget(key);
                    pullRequestFailures.Succeeded(key);
                    continue;
                }

                headRuledOut.Forget(key);
                try
                {
                    await CheckPullRequestAsync(api, client, project, repo, repository, pullRequest, account, listed, token, cancellationToken);
                    pullRequestFailures.Succeeded(key);
                }
                catch (Exception failure) when (!cancellationToken.IsCancellationRequested)
                {
                    logger.Log(
                        pullRequestFailures.LevelOf(key, failure),
                        failure,
                        "Checking pull request {PullRequest} of repo {Repo} in project {Project} for a review request failed; the next check tries again.",
                        pullRequest.Number,
                        repo.Name,
                        project);
                }
            }
        }
    }

    public ValueTask DisposeAsync() => checks.DisposeAsync();

    /// <summary>Records the event for <paramref name="pullRequest"/>'s review request when it has one that matches a held watch.</summary>
    private async Task CheckPullRequestAsync(
        CoreApiClient api,
        GitHubClient client,
        string project,
        CoreRepo repo,
        GitHubRepository repository,
        GitHubOpenPullRequest pullRequest,
        GitHubAccount account,
        IReadOnlySet<long> listed,
        string token,
        CancellationToken cancellationToken)
    {
        if (await RequestedAsync(client, project, repo, repository, pullRequest, account, listed, token, cancellationToken) is not { } requested)
        {
            return;
        }

        (string Project, string Repo, int Number) key = (project, repo.Name, pullRequest.Number);
        if (!checks.Matches(project, requested.Fields))
        {
            // Logged at information once for each request, so an owner sees the request the watches turned away.
            logger.Log(
                unrecorded.LevelOf(key, requested.ExternalId),
                "Pull request {PullRequest} of repo {Repo} in project {Project} requests the review of the token's account, but the request matches none of the project's {Kind} watches ({RequesterListed} {Listed}, {HeadInRepo} {InRepo}); nothing is recorded for it.",
                pullRequest.Number,
                repo.Name,
                project,
                Kind,
                RequesterListedField,
                requested.Fields[RequesterListedField],
                HeadInRepoField,
                requested.Fields[HeadInRepoField]);
            return;
        }

        unrecorded.Forget(key);
        await api.RecordEventAsync(requested, cancellationToken);
        // Recording the same request again is a no-op the core answers alike, so this is noted only at debug.
        logger.LogDebug(
            "Recorded {Kind} in project {Project}: pull request {PullRequest} of repo {Repo} requests the review of the token's account.",
            Kind, project, pullRequest.Number, repo.Name);
    }

    /// <summary>The external id of the event for the review request GitHub recorded as issue event <paramref name="issueEvent"/> on pull request <paramref name="number"/> of <paramref name="repo"/>.</summary>
    public static string ExternalIdOf(string repo, int number, long issueEvent) =>
        string.Create(CultureInfo.InvariantCulture, $"{repo}#{number}@{issueEvent}");

    /// <summary>The reference an event carries for pull request <paramref name="number"/> of <paramref name="repo"/>.</summary>
    public static string ReferenceOf(string repo, int number) =>
        string.Create(CultureInfo.InvariantCulture, $"{repo}#{number}");

    /// <summary>
    /// The numeric account ids <paramref name="settings"/> list under <see cref="SoftwareSettings.ReviewRequesters"/>:
    /// none when the setting has no value. The daemon holds the value to the setting's schema, a list of unique
    /// positive whole numbers, and any item that is not one is passed over. Each is read as a 64-bit whole number.
    /// </summary>
    public static IReadOnlySet<long> RequestersOf(CoreModuleSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        HashSet<long> ids = [];
        if (settings.ValueOf(SoftwareSettings.ReviewRequesters) is { ValueKind: JsonValueKind.Array } value)
        {
            foreach (JsonElement item in value.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Number
                    && item.TryGetDecimal(out decimal number)
                    && number >= 1
                    && number <= long.MaxValue
                    && number == decimal.Truncate(number))
                {
                    ids.Add((long)number);
                }
            }
        }

        return ids;
    }

    /// <summary>Whether <paramref name="pullRequest"/> is open, based in <paramref name="repository"/>, and requests <paramref name="account"/>'s review.</summary>
    private static bool Requests(GitHubOpenPullRequest pullRequest, GitHubRepository repository, GitHubAccount account) =>
        pullRequest.IsOpen
        && pullRequest.Number > 0
        && string.Equals(pullRequest.BaseRepository, repository.ToString(), StringComparison.OrdinalIgnoreCase)
        && pullRequest.RequestedReviewerIds.Contains(account.Id);

    /// <summary>
    /// The event to record for <paramref name="pullRequest"/>, from its latest review request of
    /// <paramref name="account"/>, or null, logged, when its issue events hold none. The requester is listed
    /// when <paramref name="listed"/> holds its id.
    /// </summary>
    private async Task<RecordedEvent?> RequestedAsync(
        GitHubClient client,
        string project,
        CoreRepo repo,
        GitHubRepository repository,
        GitHubOpenPullRequest pullRequest,
        GitHubAccount account,
        IReadOnlySet<long> listed,
        string token,
        CancellationToken cancellationToken)
    {
        int number = pullRequest.Number;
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
                [RequesterListedField] = Fact(listed.Contains(requester.Id)),
                [HeadInRepoField] = Fact(HeadIn(pullRequest, repository)),
            },
            null);
    }

    /// <summary>
    /// Whether GitHub reports <paramref name="pullRequest"/>'s head repository and it is <paramref name="repository"/>,
    /// compared without regard to letter case: the <see cref="HeadInRepoField"/> fact, known from the listing alone.
    /// </summary>
    private static bool HeadIn(GitHubOpenPullRequest pullRequest, GitHubRepository repository) =>
        pullRequest.HeadRepository is { } head
        && string.Equals(head, repository.ToString(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Forgets everything the checks remembered about <paramref name="project"/>, once its checks have stopped: its
    /// failures, the requests and pull requests logged as not recorded, and whether it was being skipped.
    /// </summary>
    private void Forget(string project)
    {
        projectFailures.Forget(key => key == project);
        repoFailures.Forget(key => key.Project == project);
        pullRequestFailures.Forget(key => key.Project == project);
        skipping.Forget(project);
        unrecorded.Forget(key => key.Project == project);
        headRuledOut.Forget(key => key.Project == project);
    }

    /// <summary>A fact as an event field holds it: <c>true</c> or <c>false</c>, as a trigger's filter writes it.</summary>
    private static string Fact(bool holds) => holds ? "true" : "false";

    /// <summary>
    /// A GitHub login: letters, digits, hyphens, and underscores, starting with a letter or digit, at most 39 of
    /// them, with a bot's <c>[bot]</c> after them. The underscore is there for managed user accounts, whose logins
    /// are a handle, an underscore, and the enterprise's short code.
    /// </summary>
    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9_\-]{0,38}(?:\[bot\])?\z")]
    private static partial Regex Login();
}
