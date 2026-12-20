using Coanda.Core.Projects.Events;
using Coanda.Core.Registry;

namespace Coanda.Core.Projects;

/// <summary>
/// The rules for registering a project and for switching modules on for it, as pure decisions: the
/// event that records it, or a <see cref="DomainException"/> quoting the rule. The caller has already
/// checked the name the way every project command does, and hands in the record the name already has,
/// if any, and the names of the projects already registered, so a name differing from one of them only
/// in letter case is refused: the node home gives each project a directory named after it, and on a
/// filesystem that ignores case the two would share one, and one clone of a repository. Nothing here
/// contacts a remote, and nothing here knows a module's settings.
/// </summary>
public static class ProjectDecider
{
    /// <summary>
    /// The rule a command quotes when the project it names has no record, with the command that registers it, or,
    /// when the name may not stand in a copied command (<see cref="CopiedCommandNames.MayCarry"/>), why none is given.
    /// </summary>
    public static string Unregistered(string project) =>
        CopiedCommandNames.MayCarry(project)
            ? $"Project '{project}' is not registered; register it with coa project add {project} [--repo <url>]."
            : $"Project '{project}' is not registered; register it first. {CopiedCommandNames.Withheld("coa project add")}";

    /// <summary>
    /// Registers a project with one repo at each of <paramref name="remotes"/>, in the order given, each
    /// recorded exactly as given and named by <see cref="ProjectRepo.NameOf"/>, or with no repos when
    /// <paramref name="remotes"/> is null or empty. A name is required. A project with no repos has no carrier
    /// for its ledger: its record stays on the node, and its parcels cannot be claimed
    /// (<see cref="Parcels.ClaimDecider.Claim"/>).
    /// </summary>
    /// <remarks>
    /// The remotes are refused, in this order: one that is null, empty, or only whitespace, which is a mistake
    /// rather than a choice of no repos; one that breaks the credentials rule (<see cref="RemoteCredentials.Carries"/>),
    /// since every remote is recorded as given and replicated to every repo's remote, named only by its position
    /// among the remotes given, counted from one, with nothing quoted from any of them; and two whose names are the
    /// same, compared ordinally, since a repo's clone and its module settings are keyed by its name. The
    /// credentials check comes before the collision check, so the collision refusal, which quotes both remotes,
    /// never quotes credentials.
    /// </remarks>
    public static ProjectRegistered Register(
        string name,
        IReadOnlyList<string>? remotes,
        Project? existing,
        string registeredBy,
        DateTimeOffset now,
        IEnumerable<string>? registeredNames = null)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new DomainException("A project name is required; none was given.");
        }

        string trimmed = name.Trim();
        if (existing is not null)
        {
            throw new DomainException(existing.Repos.Count == 0
                ? $"Project '{trimmed}' is already registered, with no repos."
                : $"Project '{trimmed}' is already registered, with the repos {string.Join(", ", existing.Repos.Select(r => $"{r.Name} ({r.Remote})"))}.");
        }

        if ((registeredNames ?? []).FirstOrDefault(n => string.Equals(n, trimmed, StringComparison.OrdinalIgnoreCase)) is { } differingInCase)
        {
            throw new DomainException(
                $"Project '{trimmed}' differs from the registered project '{differingInCase}' only in letter case; the node keeps each project's clone and work in a directory named after it, and on a filesystem that ignores case the two would share them, so choose another name.");
        }

        return new ProjectRegistered(Ids.New(), trimmed, Repos(trimmed, remotes ?? []), registeredBy, now);
    }

    /// <summary>The repos at <paramref name="remotes"/>, refused as <see cref="Register"/> says.</summary>
    private static IReadOnlyList<ProjectRepo> Repos(string project, IReadOnlyList<string> remotes)
    {
        // A request read from the wire can carry a null element, whatever the annotations say.
        if (remotes.Any(string.IsNullOrWhiteSpace))
        {
            throw new DomainException(
                $"Project '{project}' was given a blank remote among its repos; name each repo's remote, or give none to register the project with no repos.");
        }

        // The blank check has run, so the position counts every remote given.
        if (remotes.Index().FirstOrDefault(r => RemoteCredentials.Carries(r.Item)) is (int index, { }))
        {
            throw new DomainException(
                $"Project '{project}' cannot be registered: the {Ordinal(index + 1)} remote it was given breaks the credentials rule, which refuses any remote whose text holds http:// or https://, in any letter case, anywhere in it, with an @ anywhere after that occurrence, and a URL of another scheme whose user information holds a password. A project's remotes are recorded exactly as given and replicated to every repo's remote, so give that remote without credentials and let git's credential helper supply them.");
        }

        List<ProjectRepo> repos = [];
        foreach (string remote in remotes)
        {
            ProjectRepo repo = ProjectRepo.FromRemote(remote);
            if (repos.FirstOrDefault(r => string.Equals(r.Name, repo.Name, StringComparison.Ordinal)) is { } earlier)
            {
                string given = string.Equals(earlier.Remote, remote, StringComparison.Ordinal)
                    ? $"the remote '{remote}' twice, both naming the repo '{repo.Name}'"
                    : $"the remotes '{earlier.Remote}' and '{remote}', which both name the repo '{repo.Name}'";
                throw new DomainException(
                    $"Project '{project}' was given {given}; a repo's clone and its settings are keyed by its name, so give each repository once, by one remote.");
            }

            repos.Add(repo);
        }

        return repos;
    }

    /// <summary>The English ordinal of <paramref name="position"/>, counted from one: "first", "second", "11th", "22nd".</summary>
    private static string Ordinal(int position) =>
        position switch
        {
            1 => "first",
            2 => "second",
            3 => "third",
            4 => "fourth",
            5 => "fifth",
            6 => "sixth",
            7 => "seventh",
            8 => "eighth",
            9 => "ninth",
            10 => "tenth",
            _ when position % 100 is 11 or 12 or 13 => $"{position}th",
            _ => (position % 10) switch
            {
                1 => $"{position}st",
                2 => $"{position}nd",
                3 => $"{position}rd",
                _ => $"{position}th",
            },
        };

    /// <summary>
    /// Names the set of modules switched on for the project, replacing the set it held. The project must
    /// have a record and each module must be named by a module's name (lowercase letters and digits in
    /// runs joined by single hyphens); a module named twice is recorded once, and the set is recorded in
    /// ordinal order. An empty set switches every module off.
    /// </summary>
    public static ProjectModulesSet SetModules(
        string project, Project? registered, IReadOnlyList<string>? modules, string setBy, DateTimeOffset now)
    {
        if (registered is null)
        {
            throw new DomainException(Unregistered(project));
        }

        IReadOnlyList<string> named = modules ?? [];

        // A request read from the wire can carry a null element, whatever the annotations say.
        foreach (string module in named)
        {
            if (!ModuleNames.IsModuleName(module))
            {
                throw new DomainException(
                    $"Project '{registered.Name}' was given '{module}' as a module to switch on; a module's name is {ModuleNames.Rule}.");
            }
        }

        return new ProjectModulesSet(
            registered.Id, registered.Name, [.. named.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)], setBy, now);
    }
}
