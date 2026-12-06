using Coanda.Core;
using Coanda.Core.Registry;

namespace Coanda.Daemon.Modules;

/// <summary>
/// The projects this node watches: those whose watches it hands its modules, and in which it accepts a
/// module's external events. The host supplies them (<see cref="Api.DaemonOptions.WatchedProjects"/>), from
/// the node configuration's <c>watchedProjects</c>. Null names, as when the configuration says nothing about
/// watching, watch every project; a list watches the projects it names, an entry naming a project when,
/// trimmed, it equals the project's name without regard to letter case.
/// </summary>
public sealed class WatchedProjects
{
    /// <summary>Every project is watched, as on a node whose configuration says nothing about watching.</summary>
    public static readonly WatchedProjects All = new(null);

    private readonly HashSet<string>? names;

    public WatchedProjects(IReadOnlyList<string>? names)
    {
        Given = names is null ? null : [.. names.Select(n => n.Trim())];
        this.names = Given is null ? null : new HashSet<string>(Given, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The names the list gives, each trimmed, in its order; null when no list is given and every project is watched.</summary>
    public IReadOnlyList<string>? Given { get; }

    /// <summary>
    /// What this node watches, for its start's log: every project, no project, or the projects the list names.
    /// </summary>
    public string Description => Given switch
    {
        null => "every project, since the node configuration gives no \"watchedProjects\"",
        [] => "no project, since the node configuration's \"watchedProjects\" is empty",
        _ => $"the projects {string.Join(", ", Given.Select(n => $"'{n}'"))}, which the node configuration's \"watchedProjects\" names",
    };

    /// <summary>
    /// The entries of the list that name none of <paramref name="projects"/>, compared as <see cref="Watches"/>
    /// compares them, in the list's order; none when no list is given.
    /// </summary>
    public IReadOnlyList<string> NamingNoneOf(IEnumerable<string> projects)
    {
        var known = new HashSet<string>(projects.Select(p => p.Trim()), StringComparer.OrdinalIgnoreCase);
        return [.. (Given ?? []).Where(n => !known.Contains(n))];
    }

    /// <summary>Whether this node watches the project named <paramref name="project"/>.</summary>
    public bool Watches(string project) =>
        names is null || names.Contains(project.Trim());

    /// <summary>
    /// Refuses a Module principal's external event in the project <paramref name="tenant"/> unless this node
    /// watches it; every other principal passes untouched.
    /// </summary>
    public void RequireWatchedForModule(Principal principal, string tenant)
    {
        if (principal.Role == Role.Module && !Watches(tenant))
        {
            throw new DomainException(
                $"This node does not watch project '{tenant}', so module '{principal.Module}' cannot record an external event in it here; \"watchedProjects\" in the node configuration decides which projects a node watches.");
        }
    }
}
