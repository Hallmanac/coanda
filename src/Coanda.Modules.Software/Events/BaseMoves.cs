using System.Globalization;
using Coanda.Modules.Software.GitHub;
using Coanda.Modules.Software.Repositories;
using Coanda.Modules.Software.Steps;
using Coanda.Sdk.Client;
using Coanda.Sdk.Contract;
using Microsoft.Extensions.Logging;

namespace Coanda.Modules.Software.Events;

/// <summary>
/// The module's one producer of external events: while it holds a <see cref="Kind"/> watch for a project,
/// it checks that project's parcels every interval and records a <see cref="Kind"/> event for each open
/// parcel whose own pull request the primary branch has moved ahead of.
/// </summary>
/// <remarks>
/// <para>
/// A parcel qualifies when its <c>pull-request</c> field names, by a positive whole number, a pull request
/// GitHub reports open on the parcel's repo, based on the repo's primary branch, from the parcel's own
/// branch (<see cref="ProjectClones.BranchOf"/>) in that same repository, and whose head GitHub's
/// comparison of the primary branch with it reports behind. The repo is the one the parcel's repos field
/// names, or the project's only repo (<see cref="StepTargets.ChosenRepo"/>); the primary branch is the
/// one the module's setting names, or the remote's default; and GitHub is read with the token the steps
/// read in the project. A check writes no field of any parcel and changes no clone: it only records.
/// </para>
/// <para>
/// The event names the parcel and carries the repo's name, the pull request's number, and the comparison's
/// base commit, the primary branch's head as GitHub compared it. Its external id is built from the same
/// three, so checking the same base again records nothing new, and a further move of the base records a
/// new event. What follows an event is the trigger's; a parcel holding a live flow run is reported all the same.
/// </para>
/// <para>
/// A failure checking one parcel is logged and the check goes on to the next; a failure reading the
/// project, the settings, or the parcels is logged and the project waits for its next check. Disposing
/// stops every project's checks.
/// </para>
/// </remarks>
public sealed class BaseMoves(
    Func<CoreApiClient> core,
    Func<GitHubClient> github,
    GitHubToken tokens,
    ProjectClones clones,
    TimeProvider clock,
    TimeSpan interval,
    ILogger<BaseMoves> logger) : IAsyncDisposable
{
    /// <summary>The kind of event the module records when a parcel's base has moved.</summary>
    public const string Kind = $"{SoftwareSteps.Module}/base-moved";

    /// <summary>The event field naming the repo.</summary>
    public const string RepoField = "repo";

    /// <summary>The event field naming the pull request by its number.</summary>
    public const string PullRequestField = "pull-request";

    /// <summary>The event field holding the primary branch's head as the comparison reported it.</summary>
    public const string BaseField = "base";

    private readonly SemaphoreSlim changing = new(1, 1);
    private readonly Dictionary<string, IReadOnlyList<Watch>> watches = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Checking> checking = new(StringComparer.Ordinal);
    private bool disposed;

    /// <summary>
    /// Holds <paramref name="request"/>'s watches as the project's whole set, replacing the set an earlier
    /// request carried. A project whose set holds a <see cref="Kind"/> watch is checked every interval from
    /// now; one whose set no longer holds one stops being checked, and once this returns no check of it runs.
    /// </summary>
    public async Task WatchAsync(WatchRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await changing.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            watches[request.Project] = [.. request.Watches];
            bool wanted = watches[request.Project].Any(w => string.Equals(w.Kind, Kind, StringComparison.Ordinal));
            bool running = checking.ContainsKey(request.Project);
            if (wanted && !running)
            {
                checking[request.Project] = Checking.Start(token => LoopAsync(request.Project, token));
            }
            else if (!wanted && running)
            {
                Checking stopped = checking[request.Project];
                checking.Remove(request.Project);
                await stopped.StopAsync();
            }
        }
        finally
        {
            changing.Release();
        }
    }

    /// <summary>
    /// Checks <paramref name="project"/>'s parcels once and records an event for each that qualifies. It
    /// throws only on cancellation; every other failure is logged.
    /// </summary>
    public async Task CheckAsync(string project, CancellationToken cancellationToken)
    {
        CoreApiClient api = core();
        CoreProject record;
        CoreModuleSettings settings;
        IReadOnlyList<CoreParcel> parcels;
        try
        {
            record = await api.ProjectAsync(project, cancellationToken);
            settings = await api.ModuleSettingsAsync(project, SoftwareSteps.Module, cancellationToken);
            parcels = await api.ParcelsAsync(project, cancellationToken);
        }
        catch (Exception failure) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(failure, "Checking project {Project} for moved bases failed reading the project, the module's settings, or its parcels; the next check tries again.", project);
            return;
        }

        var check = new Check(record, settings);
        foreach (CoreParcel parcel in parcels)
        {
            try
            {
                if (await QualifyingAsync(check, parcel, cancellationToken) is { } moved)
                {
                    await api.RecordEventAsync(moved, cancellationToken);
                    // Recording the same base again is a no-op the core answers alike, so this is noted only at debug.
                    logger.LogDebug(
                        "Recorded {Kind} for parcel {Parcel} in project {Project}: pull request {PullRequest} of repo {Repo} is behind {Base}.",
                        Kind, ShortId.Of(parcel.Id), project, moved.Fields[PullRequestField], moved.Fields[RepoField], moved.Fields[BaseField]);
                }
            }
            catch (Exception failure) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogError(failure, "Checking parcel {Parcel} in project {Project} for a moved base failed; the next check tries again.", ShortId.Of(parcel.Id), project);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        List<Checking> stopping;
        await changing.WaitAsync();
        try
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            stopping = [.. checking.Values];
            checking.Clear();
        }
        finally
        {
            changing.Release();
        }

        foreach (Checking stopped in stopping)
        {
            await stopped.StopAsync();
        }
    }

    /// <summary>The event to record for <paramref name="parcel"/>, or null when its base has not moved ahead of its own pull request.</summary>
    private async Task<RecordedEvent?> QualifyingAsync(Check check, CoreParcel parcel, CancellationToken cancellationToken)
    {
        if (parcel.IsClosed
            || parcel.ValueOf(OpenPrStep.PullRequestField)?.Reference is not { } reference
            || !int.TryParse(reference.Id, NumberStyles.None, CultureInfo.InvariantCulture, out int number)
            || number <= 0
            || StepTargets.ChosenRepo(parcel, check.Project.Repos) is not { } repo
            || GitHubRepository.Parse(repo.Remote) is not { } repository)
        {
            return null;
        }

        string primary = await check.PrimaryBranchAsync(repo, clones, cancellationToken);
        string token = await check.TokenAsync(tokens, cancellationToken);
        GitHubClient client = github();
        GitHubPullRequestState pullRequest = await client.PullRequestAsync(repository, number, token, cancellationToken);
        if (!pullRequest.IsOpen
            || pullRequest.Merged
            || !string.Equals(pullRequest.BaseRef, primary, StringComparison.Ordinal)
            || !string.Equals(pullRequest.HeadRef, ProjectClones.BranchOf(parcel.Id), StringComparison.Ordinal)
            || !string.Equals(pullRequest.HeadRepository, repository.ToString(), StringComparison.OrdinalIgnoreCase)
            || pullRequest.HeadSha.Length == 0)
        {
            return null;
        }

        GitHubComparison comparison = await client.CompareAsync(repository, primary, pullRequest.HeadSha, token, cancellationToken);
        if (comparison.BehindBy <= 0)
        {
            return null;
        }

        string numbered = number.ToString(CultureInfo.InvariantCulture);
        return new RecordedEvent(
            check.Project.Name,
            Kind,
            ExternalIdOf(repo.Name, number, comparison.BaseCommit),
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [RepoField] = repo.Name,
                [PullRequestField] = numbered,
                [BaseField] = comparison.BaseCommit,
            },
            parcel.Id);
    }

    /// <summary>The external id of the event for pull request <paramref name="number"/> of <paramref name="repo"/> behind the base commit <paramref name="baseCommit"/>.</summary>
    public static string ExternalIdOf(string repo, int number, string baseCommit) =>
        string.Create(CultureInfo.InvariantCulture, $"{repo}#{number}@{baseCommit}");

    private async Task LoopAsync(string project, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await Task.Delay(interval, clock, cancellationToken);
            await CheckAsync(project, cancellationToken);
        }
    }

    /// <summary>
    /// What one check of a project reads once and shares across its parcels: the remote's default branch
    /// of each repo whose primary branch the setting does not name, and the token. A read that fails fails
    /// every parcel that needs it in this check, without being read again until the next check.
    /// </summary>
    private sealed class Check(CoreProject project, CoreModuleSettings settings)
    {
        private readonly Dictionary<string, Task<DefaultBranch>> defaults = new(StringComparer.Ordinal);
        private Task<string>? token;

        public CoreProject Project { get; } = project;

        /// <summary>The repo's primary branch: the one the setting names, or the remote's default.</summary>
        public async Task<string> PrimaryBranchAsync(CoreRepo repo, ProjectClones clones, CancellationToken cancellationToken)
        {
            if (StepTargets.NamedPrimaryBranch(settings, repo.Name) is { } named)
            {
                return named;
            }

            if (!defaults.TryGetValue(repo.Name, out Task<DefaultBranch>? reading))
            {
                reading = clones.DefaultBranchAsync(Project.Name, repo.Name, cancellationToken);
                defaults[repo.Name] = reading;
            }

            DefaultBranch remoteDefault = await reading;
            return remoteDefault switch
            {
                DefaultBranch.Named found => found.Branch,
                DefaultBranch.Unnamed unnamed => throw new InvalidOperationException(
                    $"Repo '{repo.Name}' has no primary branch: the setting '{SoftwareSettings.PrimaryBranch}' names none for it, and {unnamed.Reason}."),
                DefaultBranch.Unreached unreached => throw new InvalidOperationException(
                    $"Repo '{repo.Name}' has no primary branch the check could read: the setting '{SoftwareSettings.PrimaryBranch}' names none for it, and the remote's default branch could not be read: {unreached.Reason}"),
                _ => throw new InvalidOperationException($"A default branch read ended in a way the check does not know: {remoteDefault.GetType().Name}."),
            };
        }

        /// <summary>The token the steps read in the project.</summary>
        public Task<string> TokenAsync(GitHubToken tokens, CancellationToken cancellationToken) =>
            token ??= tokens.ReadAsync(settings.CredentialProfile, cancellationToken);
    }

    /// <summary>One project's checks running, and the means to stop them.</summary>
    private sealed class Checking
    {
        private readonly CancellationTokenSource stopping = new();
        private Task running = Task.CompletedTask;

        public static Checking Start(Func<CancellationToken, Task> loop)
        {
            var checking = new Checking();
            CancellationToken token = checking.stopping.Token;
            checking.running = Task.Run(() => loop(token), CancellationToken.None);
            return checking;
        }

        /// <summary>Stops the checks and waits for the one running, if any, to end.</summary>
        public async Task StopAsync()
        {
            await stopping.CancelAsync();
            try
            {
                await running;
            }
            catch (OperationCanceledException)
            {
                // Stopping is how the loop ends.
            }
            finally
            {
                stopping.Dispose();
            }
        }
    }
}
