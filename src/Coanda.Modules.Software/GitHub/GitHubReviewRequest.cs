namespace Coanda.Modules.Software.GitHub;

/// <summary>
/// One <c>review_requested</c> issue event on a pull request: the event's own id, the numeric id of the
/// account requested, null when a team was, and the account that made the request, null when GitHub names none.
/// </summary>
public sealed record GitHubReviewRequest(long Id, long? RequestedReviewerId, GitHubAccount? Requester);
