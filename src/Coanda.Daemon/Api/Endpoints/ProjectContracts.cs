using Coanda.Core.Projects;
using Coanda.Daemon.Modules;

namespace Coanda.Daemon.Api.Endpoints;

/// <summary>
/// Registers a project with one repo at each of <see cref="Remotes"/>, or with no repos when it is absent, null,
/// or empty, and records <see cref="Settings"/>, each a replicated setting of a module the registration switches
/// on, in the same save. An empty, blank, or null remote, one carrying credentials, an <c>http</c> or <c>https</c> remote with an
/// <c>@</c> anywhere after its scheme even when it carries none (<see cref="RemoteCredentials.Carries"/>), and two
/// remotes naming the same repo are refused (<see cref="ProjectDecider.Register"/>). Every setting is checked against its module's
/// settings schema, and one that fails registers nothing.
/// </summary>
public sealed record ProjectAddRequest(string Name, IReadOnlyList<string>? Remotes = null, IReadOnlyList<ModuleSettingValue>? Settings = null);

/// <summary>Names the credential profile of the running daemon's configuration that a project's agent steps spawn with.</summary>
public sealed record ProjectSetProfileRequest(string Project, string Profile);

/// <summary>One of a project's repos: the name it goes by and its git remote.</summary>
public sealed record ProjectRepoView(string Name, string Remote)
{
    public static ProjectRepoView From(ProjectRepo repo) => new(repo.Name, repo.Remote);
}

/// <summary>
/// A registered project: its name, its repos, who registered it and when, <see cref="Profile"/>, the
/// credential profile its agent steps spawn with on this node, or null when it names none, and
/// <see cref="Modules"/>, the modules its record switches on, by name. A module's settings for the
/// project are shown by the module settings call, never here.
/// </summary>
public sealed record ProjectView(
    string Name,
    IReadOnlyList<ProjectRepoView> Repos,
    string RegisteredBy,
    DateTimeOffset RegisteredAt,
    string? Profile,
    IReadOnlyList<string> Modules)
{
    public static ProjectView From(Project project, string? profile) =>
        new(project.Name, [.. project.Repos.Select(ProjectRepoView.From)], project.RegisteredBy, project.RegisteredAt, profile, [.. project.Modules]);
}
