namespace Coanda.Modules.Software.GitHub;

/// <summary>A GitHub account: its numeric id, which never changes, and its login, which can be renamed and reused.</summary>
public sealed record GitHubAccount(long Id, string Login);
