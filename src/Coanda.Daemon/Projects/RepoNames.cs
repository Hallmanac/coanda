using Coanda.Core.Projects;

namespace Coanda.Daemon.Projects;

/// <summary>How a refusal naming a repository the project does not hold says which repositories it does hold.</summary>
internal static class RepoNames
{
    /// <summary>
    /// A sentence listing <paramref name="project"/>'s repository names, in the order it holds them, or saying it
    /// holds none.
    /// </summary>
    public static string Describe(Project project) => project.Repos.Count == 0
        ? $"project '{project.Name}' holds no repository."
        : $"project '{project.Name}' holds the repositories {string.Join(", ", project.Repos.Select(repo => $"'{repo.Name}'"))}.";
}
