namespace Coanda.Modules.Software.GitHub;

/// <summary>
/// A pull request as GitHub lists a repository's open ones: its number, its state, the full names
/// (<c>owner/name</c>) of its base repository and of its head repository when GitHub gives them, and the
/// numeric ids of the accounts requested to review it. GitHub gives no head repository when the one the
/// head came from has been deleted.
/// </summary>
public sealed record GitHubOpenPullRequest(int Number, string State, string? BaseRepository, string? HeadRepository, IReadOnlyList<long> RequestedReviewerIds)
{
    public bool IsOpen => string.Equals(State, "open", StringComparison.Ordinal);
}
