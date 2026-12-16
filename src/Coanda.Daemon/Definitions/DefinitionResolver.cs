using Coanda.Core.Definitions;
using Coanda.Core.Projects;
using Coanda.Core.Types;
using Coanda.Daemon.Projects;
using Coanda.Daemon.Store;
using Fisher;
using JasperFx.Events.Documents;

namespace Coanda.Daemon.Definitions;

/// <summary>
/// Reads the published definitions that govern a project: its own, from the project's tenant, and
/// the owner-scope ones and the module-scope ones of the modules switched on for it, from the node
/// tenant no project name reaches. The choice among them is <see cref="DefinitionResolution"/>.
/// </summary>
public sealed class DefinitionResolver(IDocumentStore store)
{
    public async Task<Definition?> ResolveAsync(string project, DefinitionKind kind, string name, CancellationToken cancellationToken)
    {
        IReadOnlyList<Definition> published = await PublishedAsync(project, kind, cancellationToken);
        return DefinitionResolution.Resolve(published, project, kind, name);
    }

    /// <summary>
    /// The module, switched off for <paramref name="project"/>, that ships a published module-scope definition of
    /// <paramref name="kind"/> named <paramref name="name"/>, or null when none does. A kind and name is held by one
    /// module at most, since an import refuses one another module holds. It says why resolution returns no such
    /// definition only when resolution returns none, which the caller has established.
    /// </summary>
    public async Task<string?> SwitchedOffModuleOfAsync(string project, DefinitionKind kind, string name, CancellationToken cancellationToken)
    {
        Tenants.RequireProject(project);

        IReadOnlyList<Definition> fromNode = await PublishedInAsync(Tenants.Node, kind, cancellationToken);
        Project? registered = await ProjectService.FindAsync(store, project, cancellationToken);
        return fromNode
            .Where(d => d.Scope == DefinitionScope.Module && !SwitchedOnFor(registered, d) && DefinitionResolution.SameName(d.Name, name))
            .Select(d => d.Module)
            .FirstOrDefault();
    }

    public async Task<IReadOnlyList<Definition>> ResolveAllAsync(string project, DefinitionKind kind, CancellationToken cancellationToken)
    {
        IReadOnlyList<Definition> published = await PublishedAsync(project, kind, cancellationToken);
        return DefinitionResolution.ResolveAll(published, project, kind);
    }

    public async Task<ParcelType?> ResolveParcelTypeAsync(string project, string name, CancellationToken cancellationToken)
    {
        Definition? definition = await ResolveAsync(project, DefinitionKind.ParcelType, name, cancellationToken);
        return definition is null ? null : ParcelType.FromJson(definition.Content);
    }

    /// <summary>
    /// The parcel type version a parcel keeps: the definition whose content hash the parcel
    /// recorded at its creation or its last migration (see <see cref="ResolveByHashAsync"/>). Null when no held definition has that hash.
    /// </summary>
    public async Task<ParcelType?> ResolveParcelTypeByHashAsync(string project, string contentHash, CancellationToken cancellationToken)
    {
        Definition? found = await ResolveByHashAsync(project, DefinitionKind.ParcelType, contentHash, cancellationToken);
        return found is null ? null : ParcelType.FromJson(found.Content);
    }

    /// <summary>
    /// The definition of the kind, in this project, owner, or module scope, whose content hash a
    /// record kept: a parcel its type's, a flow run its flow's. A version retired since is still
    /// returned, so a record keeps the rules it began under; a draft never is, as nothing began
    /// under one. Null when no held definition has that hash.
    /// </summary>
    public async Task<Definition?> ResolveByHashAsync(string project, DefinitionKind kind, string contentHash, CancellationToken cancellationToken)
    {
        Tenants.RequireProject(project);

        IReadOnlyList<Definition> fromProject = await HeldInAsync(project, kind, cancellationToken);
        IReadOnlyList<Definition> fromNode = await HeldInAsync(Tenants.Node, kind, cancellationToken);
        Definition[] visible =
        [
            .. fromProject.Where(d => d.Scope == DefinitionScope.Project && string.Equals(d.Project, project, StringComparison.Ordinal)),
            .. fromNode.Where(d => d.Scope != DefinitionScope.Project),
        ];
        return visible.FirstOrDefault(d => string.Equals(d.ContentHash, contentHash, StringComparison.Ordinal));
    }

    /// <summary>
    /// The module-scope definition of <paramref name="fork"/>'s kind its fork base names: the one with
    /// the fork base's name, module, and content hash. The module version the fork base records is not
    /// matched, because a node records an unchanged content under the first module version it imported
    /// it at, so two nodes can hold the same base under different module versions. A fork base recorded
    /// before it carried a content hash names its base by the version number this node's store gave it,
    /// and resolves by that number, as it always did. Null when the definition has no fork base or the
    /// store holds none it names. No product path calls this yet: it is the read the fork notice will
    /// make, and until then only tests use it, so it stays internal to the daemon.
    /// </summary>
    internal async Task<Definition?> ForkedFromAsync(Definition fork, CancellationToken cancellationToken)
    {
        if (fork.ForkBase is not { } forkBase)
        {
            return null;
        }

        IReadOnlyList<Definition> fromNode = await HeldInAsync(Tenants.Node, fork.Kind, cancellationToken);
        return fromNode.FirstOrDefault(forkBase.IsBaseOf);
    }

    /// <summary>
    /// Every definition of every kind and status the project sees: the project's own, from its tenant, and
    /// the owner-scope and module-scope ones, from the node tenant, drafts and retired versions included,
    /// ordered by kind, name (whatever its case, as names are matched), scope from nearest, and version. Unlike
    /// <see cref="PublishedAsync"/>, it does not filter by module switch, so a module-scope definition of a
    /// module switched off for the project is listed though it governs nothing there.
    /// </summary>
    public async Task<IReadOnlyList<Definition>> GoverningAsync(string project, CancellationToken cancellationToken)
    {
        Tenants.RequireProject(project);

        IReadOnlyList<Definition> fromProject = await AllInAsync(project, cancellationToken);
        IReadOnlyList<Definition> fromNode = await AllInAsync(Tenants.Node, cancellationToken);
        return
        [
            .. fromProject.Where(d => d.Scope == DefinitionScope.Project && string.Equals(d.Project, project, StringComparison.Ordinal))
                .Concat(fromNode.Where(d => d.Scope != DefinitionScope.Project))
                .OrderBy(d => d.Kind)
                .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(d => d.Scope)
                .ThenBy(d => d.VersionNumber),
        ];
    }

    public async Task<IReadOnlyList<ParcelType>> ResolveParcelTypesAsync(string project, CancellationToken cancellationToken)
    {
        IReadOnlyList<Definition> resolved = await ResolveAllAsync(project, DefinitionKind.ParcelType, cancellationToken);
        return [.. resolved.Select(d => ParcelType.FromJson(d.Content))];
    }

    /// <summary>
    /// The published definitions of the kind that can govern <paramref name="project"/>: the project-scope
    /// ones of the project from its tenant, and the owner-scope and module-scope ones from the node tenant. A
    /// module-scope or owner-scope definition in the project's tenant, which an earlier import may have
    /// stored, governs nothing: only this node's own module and owner definitions hold those scopes. A
    /// module-scope definition governs only while its module is switched on for the project, so a module that
    /// is off there contributes nothing a name resolves to. It is left out before resolution chooses, so an off
    /// module's definition never takes a name's slot from a module-scope one of the same name that does govern.
    /// </summary>
    private async Task<IReadOnlyList<Definition>> PublishedAsync(string project, DefinitionKind kind, CancellationToken cancellationToken)
    {
        Tenants.RequireProject(project);

        IReadOnlyList<Definition> fromProject = await PublishedInAsync(project, kind, cancellationToken);
        IReadOnlyList<Definition> fromNode = await PublishedInAsync(Tenants.Node, kind, cancellationToken);
        Project? registered = await ProjectService.FindAsync(store, project, cancellationToken);
        return
        [
            .. fromProject.Where(d => d.Scope == DefinitionScope.Project && string.Equals(d.Project, project, StringComparison.Ordinal)),
            .. fromNode.Where(d => d.Scope != DefinitionScope.Project && SwitchedOnFor(registered, d)),
        ];
    }

    /// <summary>
    /// Whether <paramref name="definition"/>'s module, when it is module scope, is switched on for the
    /// project <paramref name="registered"/> records; a project with no record has none switched on.
    /// Every other scope is not a module's to switch.
    /// </summary>
    private static bool SwitchedOnFor(Project? registered, Definition definition) =>
        definition.Scope != DefinitionScope.Module
            || (definition.Module is { } module && registered?.IsSwitchedOn(module) == true);

    private async Task<IReadOnlyList<Definition>> PublishedInAsync(string tenant, DefinitionKind kind, CancellationToken cancellationToken)
    {
        IReadOnlyList<Definition> held = await HeldInAsync(tenant, kind, cancellationToken);
        return [.. held.Where(d => d.Status == DefinitionStatus.Published)];
    }

    /// <summary>Every published or retired definition of the kind in the tenant; drafts were never in force.</summary>
    private async Task<IReadOnlyList<Definition>> HeldInAsync(string tenant, DefinitionKind kind, CancellationToken cancellationToken)
    {
        // Filtered here rather than in the query: Fisher's SQLite LINQ does not match a
        // string-stored enum against an enum constant, and a node holds few definitions.
        IReadOnlyList<Definition> all = await AllInAsync(tenant, cancellationToken);
        return [.. all.Where(d => d.Kind == kind && d.Status != DefinitionStatus.Draft)];
    }

    private async Task<IReadOnlyList<Definition>> AllInAsync(string tenant, CancellationToken cancellationToken)
    {
        await using IQuerySession session = store.QuerySession(tenant);
        return await session.Query<Definition>().ToListAsync(cancellationToken);
    }
}
