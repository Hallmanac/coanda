namespace Coanda.Modules.Software.GitHub;

/// <summary>
/// A pull request as GitHub lists a repository's open ones: its number, its state, the full name of its
/// base repository (<c>owner/name</c>) when GitHub gives one, and the numeric ids of the accounts requested
/// to review it.
/// </summary>
public sealed record GitHubOpenPullRequest(int Number, string State, string? BaseRepository, IReadOnlyList<long> RequestedReviewerIds)
{
    public bool IsOpen => string.Equals(State, "open", StringComparison.Ordinal);
}
