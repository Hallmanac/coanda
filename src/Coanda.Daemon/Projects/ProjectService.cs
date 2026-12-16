using Coanda.Core;
using Coanda.Core.Modules;
using Coanda.Core.Modules.Events;
using Coanda.Core.Projects;
using Coanda.Core.Projects.Events;
using Coanda.Core.Registry;
using Coanda.Daemon.Executors;
using Coanda.Daemon.FlowRuns;
using Coanda.Daemon.Modules;
using Coanda.Daemon.Store;
using Coanda.Daemon.Transport;
using Coanda.Sdk.Contract;
using Fisher;
using JasperFx.Events;
using JasperFx.Events.Documents;

namespace Coanda.Daemon.Projects;

/// <summary>
/// The daemon's side of every project command and query: pass the registry, check the name the way
/// every project command does, ask the decider, append, save. A project's record lives in its own
/// tenant, and so do the modules switched on for it and their replicated settings; the credential
/// profile it names is a node-local setting in the node tenant. Writes are serialized so that two
/// concurrent adds of one name cannot both pass the duplicate check, and two settings of one project's
/// profile cannot both start its stream.
/// </summary>
public sealed class ProjectService(
    IDocumentStore store,
    TimeProvider clock,
    CredentialProfiles profiles,
    IModuleSettingsSchemas schemas,
    DefaultModules defaults,
    RepoClones? clones,
    NodeOwner? owner)
{
    private readonly SemaphoreSlim writes = new(1, 1);

    /// <summary>A project service that records no owner id when it registers a project, for a store opened without the daemon.</summary>
    public ProjectService(
        IDocumentStore store, TimeProvider clock, CredentialProfiles profiles, IModuleSettingsSchemas schemas, DefaultModules defaults, RepoClones? clones)
        : this(store, clock, profiles, schemas, defaults, clones, null)
    {
    }

    /// <summary>A project service that makes no clone when it registers a project, for a store opened without the daemon.</summary>
    public ProjectService(IDocumentStore store, TimeProvider clock, CredentialProfiles profiles, IModuleSettingsSchemas schemas, DefaultModules defaults)
        : this(store, clock, profiles, schemas, defaults, null, null)
    {
    }

    /// <summary>The rule a command quotes when the project it names has no record.</summary>
    public static string Unregistered(string project) => ProjectDecider.Unregistered(project);

    /// <summary>
    /// The principal that switches the default modules on for a project registered before modules
    /// were: the daemon itself, in the Owner role.
    /// </summary>
    public static readonly Principal UpgradePrincipal = new("coanda-upgrade", Role.Owner);

    /// <summary>
    /// Registers a project with one repo at each of <paramref name="remotes"/>, or with no repos when it is null or
    /// empty (<see cref="ProjectDecider.Register"/>, which refuses a blank remote, one carrying credentials, an
    /// <c>http</c> or <c>https</c> remote with an <c>@</c> anywhere after its scheme even when it carries none
    /// (<see cref="RemoteCredentials.Carries"/>), and two naming the same repo, each before anything is saved), switching on for it the modules
    /// the host names as the node's defaults (<see cref="DefaultModules"/>), and records
    /// <paramref name="settings"/>, each a replicated setting of one of those modules, in the same save.
    /// Each setting is decided against its module's settings schema and the switch-on this registration
    /// records, so a setting its schema refuses, one naming a module the registration does not switch on,
    /// and one named twice each register nothing. Once the registration is saved, the core makes the
    /// clone of each of the project's repos (<see cref="RepoClones.EnsureAsync"/>) before this returns; a clone it
    /// cannot make is logged and leaves the registration as it is. A node with no owner id record records
    /// the id that registered the project as its owner id (<see cref="NodeOwner"/>): registering is open to the
    /// Owner role alone, which a call reaches only as the node's owner, so that id is the owner's own, and the
    /// record keeps it from then on. An id the owner may not record (<see cref="NodeOwner.RefusalOf"/>) is refused
    /// before anything is saved, so the project is not registered.
    /// </summary>
    public async Task<Project> AddAsync(
        Principal principal,
        string name,
        IReadOnlyList<string>? remotes,
        IReadOnlyList<ModuleSettingValue> settings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        CommandRegistry.Require("project.add", principal);
        string tenant = Tenants.RequireProject(name);

        Project added;
        await writes.WaitAsync(cancellationToken);
        try
        {
            if (owner?.RefusalOf(owner.Id) is { } refused)
            {
                throw new DomainException($"Project '{tenant}' was not registered: {refused}");
            }

            Project? existing = await FindAsync(store, tenant, cancellationToken);
            IReadOnlyList<string> registeredNames = existing is null ? await NamesAsync(store, cancellationToken) : [];
            ProjectRegistered registered = ProjectDecider.Register(tenant, remotes, existing, principal.Id, clock.GetUtcNow(), registeredNames);

            Project project = Project.Create(registered);
            ProjectModulesSet switchedOn = ProjectDecider.SetModules(tenant, project, defaults.Names, principal.Id, registered.RegisteredAt);
            project.Apply(switchedOn);
            IReadOnlyList<(Guid SettingsId, ModuleSettingSet[] Events)> recorded =
                await DecideSettingsAsync(project, settings, principal, registered.RegisteredAt, cancellationToken);

            await using IDocumentSession session = store.LightweightSession(tenant);
            session.Events.StartStream<Project>(registered.ProjectId, registered, switchedOn);
            foreach ((Guid settingsId, ModuleSettingSet[] events) in recorded)
            {
                session.Events.StartStream<ModuleSettings>(settingsId, events);
            }

            await session.SaveChangesAsync(cancellationToken);
            added = project;
            if (owner is { Recorded: false })
            {
                owner.Record(owner.Id);
            }
        }
        finally
        {
            writes.Release();
        }

        if (clones is not null)
        {
            await clones.EnsureAsync(added, cancellationToken);
        }

        return added;
    }

    /// <summary>
    /// Runs <paramref name="work"/> holding the gate this service's registrations hold, so a join (<c>NodeJoiner</c>)
    /// and a registration never interleave: neither can pass its name and owner checks while the other is between
    /// its checks and its save, which would store two registrations of one name or pin the owner id under a join
    /// that already checked it.
    /// </summary>
    public async Task<T> RegisteringAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        await writes.WaitAsync(cancellationToken);
        try
        {
            return await work();
        }
        finally
        {
            writes.Release();
        }
    }

    /// <summary>
    /// The settings streams a registration starts, one per module named, each with the events that give
    /// its settings their values, decided against the switch-on <paramref name="project"/> already carries.
    /// </summary>
    private async Task<IReadOnlyList<(Guid SettingsId, ModuleSettingSet[] Events)>> DecideSettingsAsync(
        Project project, IReadOnlyList<ModuleSettingValue> settings, Principal principal, DateTimeOffset now, CancellationToken cancellationToken)
    {
        List<(Guid, ModuleSettingSet[])> streams = [];

        // A request read from the wire can carry a null element, whatever the annotations say.
        foreach (IGrouping<string, ModuleSettingValue> named in settings.Select(s => s ?? throw new DomainException("A registration's setting was given as null.")).GroupBy(s => s.Module, StringComparer.Ordinal))
        {
            string module = ModuleNames.Require(named.Key);
            if (!project.IsSwitchedOn(module))
            {
                string switchedOn = project.Modules.Count == 0
                    ? "and this one switches on no module"
                    : string.Join(", ", project.Modules.Select(m => $"'{m}'"));
                throw new DomainException(
                    $"Project '{project.Name}' was given a setting of module '{module}', which its registration does not switch on; a registration records the settings of the modules it switches on, {switchedOn}.");
            }

            SettingsSchema schema = schemas.Find(module)
                ?? throw new DomainException(
                    $"This node holds no settings schema for module '{module}', so project '{project.Name}' cannot be registered with its settings; a module declares its settings.");
            if (named.GroupBy(s => s.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice)
            {
                throw new DomainException($"Project '{project.Name}' was given setting '{twice.Key}' of module '{module}' more than once; give each setting once.");
            }

            Guid settingsId = Ids.New();
            List<ModuleSettingSet> events = [];
            foreach (ModuleSettingValue setting in named)
            {
                events.Add(await ModuleSettingsService.DecideAsync(
                    schema, settingsId, project.Name, module, setting.Name, setting.Value, principal.Id, now, cancellationToken));
            }

            streams.Add((settingsId, [.. events]));
        }

        return streams;
    }

    /// <summary>
    /// Names the credential profile the project's agent steps spawn with, replacing any it named.
    /// The name must be one the running daemon's configuration holds. Recorded in the node tenant.
    /// </summary>
    public async Task<ProjectProfile> SetProfileAsync(Principal principal, string name, string profile, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("project.set-profile", principal);
        string tenant = Tenants.RequireProject(name);

        await writes.WaitAsync(cancellationToken);
        try
        {
            Project? registered = await FindAsync(store, tenant, cancellationToken);
            ProjectProfile? existing = await FindProfileAsync(store, tenant, cancellationToken);
            ProjectProfileSet set = ProjectProfileDecider.Set(
                tenant, registered, existing, profile, profiles.Names, principal.Id, clock.GetUtcNow());

            await using IDocumentSession session = store.LightweightSession(Tenants.Node);
            if (existing is null)
            {
                session.Events.StartStream<ProjectProfile>(set.SettingId, set);
            }
            else
            {
                session.Events.Append(set.SettingId, set);
            }

            await session.SaveChangesAsync(cancellationToken);
            return ProjectProfile.Create(set);
        }
        finally
        {
            writes.Release();
        }
    }

    /// <summary>The name of the credential profile the project names, or null when it names none.</summary>
    public async Task<string?> ProfileOfAsync(Principal principal, string name, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("project.show", principal);
        string tenant = Tenants.RequireProject(name);
        SessionScope.RequireBoundProject(principal, tenant);
        await ModuleScope.RequireSwitchedOnAsync(store, principal, tenant, cancellationToken);
        ProjectProfile? setting = await FindProfileAsync(store, tenant, cancellationToken);
        return setting?.Profile;
    }

    /// <summary>
    /// The credential profile every project that names one names, keyed by project; for a Module
    /// principal, only those of the projects its module is switched on for, and for a session principal,
    /// only its bound project's.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string>> ProfilesAsync(Principal principal, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("project.list", principal);

        IReadOnlyList<ProjectProfile> settings;
        await using (IQuerySession session = store.QuerySession(Tenants.Node))
        {
            settings = await session.Query<ProjectProfile>().ToListAsync(cancellationToken);
        }

        IReadOnlySet<string>? visible = principal.Role == Role.Module || principal.Session is not null
            ? (await VisibleAsync(store, principal, cancellationToken)).Select(p => p.Name).ToHashSet(StringComparer.Ordinal)
            : null;
        return settings
            .Where(s => visible is null || visible.Contains(s.Project))
            .ToDictionary(s => s.Project, s => s.Profile, StringComparer.Ordinal);
    }

    /// <summary>The project's record, or null when the name has none.</summary>
    public async Task<Project?> ShowAsync(Principal principal, string name, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("project.show", principal);
        string tenant = Tenants.RequireProject(name);
        SessionScope.RequireBoundProject(principal, tenant);
        await ModuleScope.RequireSwitchedOnAsync(store, principal, tenant, cancellationToken);
        return await FindAsync(store, tenant, cancellationToken);
    }

    /// <summary>
    /// Every project registered on the node, ordered by name with ordinal comparison; for a Module
    /// principal, every project its module is switched on for, and for a session principal, its bound
    /// project alone.
    /// </summary>
    public async Task<IReadOnlyList<Project>> ListAsync(Principal principal, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("project.list", principal);
        IReadOnlyList<Project> projects = await VisibleAsync(store, principal, cancellationToken);
        return [.. projects.OrderBy(p => p.Name, StringComparer.Ordinal)];
    }

    /// <summary>
    /// Replaces the set of modules switched on for the project with <paramref name="modules"/>, recorded
    /// in the project's own record, so the set replicates with the project.
    /// </summary>
    public async Task<Project> SetModulesAsync(
        Principal principal, string name, IReadOnlyList<string> modules, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("project.set-modules", principal);
        string tenant = Tenants.RequireProject(name);

        await writes.WaitAsync(cancellationToken);
        try
        {
            Project? registered = await FindAsync(store, tenant, cancellationToken);
            ProjectModulesSet set = ProjectDecider.SetModules(tenant, registered, modules, principal.Id, clock.GetUtcNow());

            await using IDocumentSession session = store.LightweightSession(tenant);
            var stream = await session.Events.FetchForWriting<Project>(set.ProjectId, cancellationToken);
            Project project = stream.Aggregate ?? throw new DomainException(ProjectDecider.Unregistered(tenant));
            stream.AppendOne(set);
            await session.SaveChangesAsync(cancellationToken);

            project.Apply(set);
            return project;
        }
        finally
        {
            writes.Release();
        }
    }

    /// <summary>
    /// Switches the module <paramref name="module"/> on for the project, leaving its other modules as they
    /// were. The new set is computed from the project's record under the service's write lock, so two
    /// switches on this node never lose one another. A module this node does not host, one not named in
    /// <paramref name="hosted"/>, is refused with nothing recorded, and a module the project already has on
    /// records nothing and says so.
    /// </summary>
    public Task<ProjectModuleSwitched> SwitchOnAsync(
        Principal principal, string name, string module, IReadOnlyCollection<string> hosted, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("project-module.on", principal);
        return SwitchAsync(principal, name, module, on: true, hosted, cancellationToken);
    }

    /// <summary>
    /// Switches the module <paramref name="module"/> off for the project, leaving its other modules as they
    /// were, under the service's write lock as <see cref="SwitchOnAsync"/> does. A module need not be hosted
    /// to be switched off, and a module the project does not have on records nothing and says so.
    /// </summary>
    public Task<ProjectModuleSwitched> SwitchOffAsync(
        Principal principal, string name, string module, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("project-module.off", principal);
        return SwitchAsync(principal, name, module, on: false, [], cancellationToken);
    }

    private async Task<ProjectModuleSwitched> SwitchAsync(
        Principal principal, string name, string module, bool on, IReadOnlyCollection<string> hosted, CancellationToken cancellationToken)
    {
        string tenant = Tenants.RequireProject(name);
        string named = ModuleNames.Require(module);

        await writes.WaitAsync(cancellationToken);
        try
        {
            Project registered = await FindAsync(store, tenant, cancellationToken)
                ?? throw new DomainException(ProjectDecider.Unregistered(tenant));
            if (on && !hosted.Contains(named, StringComparer.Ordinal))
            {
                throw new DomainException(
                    $"Module '{named}' cannot be switched on for project '{registered.Name}': this node does not host it, and this node {HostedModules.Listing(hosted)}.");
            }

            if (registered.IsSwitchedOn(named) == on)
            {
                return new ProjectModuleSwitched(registered.Name, named, on, Changed: false, registered.Modules);
            }

            IReadOnlyList<string> modules = on
                ? [.. registered.Modules, named]
                : [.. registered.Modules.Where(m => !string.Equals(m, named, StringComparison.Ordinal))];
            ProjectModulesSet set = ProjectDecider.SetModules(tenant, registered, modules, principal.Id, clock.GetUtcNow());

            await using IDocumentSession session = store.LightweightSession(tenant);
            IEventStream<Project> stream = await session.Events.FetchForWriting<Project>(set.ProjectId, cancellationToken);
            stream.AppendOne(set);
            await session.SaveChangesAsync(cancellationToken);

            return new ProjectModuleSwitched(registered.Name, named, on, Changed: true, set.Modules);
        }
        finally
        {
            writes.Release();
        }
    }

    /// <summary>
    /// Records the id this node acts as as its owner id when the home holds no owner id record but the store holds
    /// a project this node registered itself, as a node that registered projects before the record existed does.
    /// Such a node has acted as that id all along, so its later records and the ones before agree, and a join
    /// cannot then quietly take another id as the owner's (<see cref="NodeOwner.RefusalOf"/>). A project whose
    /// registration was imported from another node's line does not count. The daemon runs it at start, so an id
    /// the owner may not record (<see cref="NodeOwner.RefusalOf"/>) records nothing rather than stopping the start.
    /// </summary>
    public async Task RecordOwnerAsync(CancellationToken cancellationToken)
    {
        if (owner is not { Recorded: false } || owner.RefusalOf(owner.Id) is not null)
        {
            return;
        }

        IReadOnlyList<Project> projects;
        await using (IQuerySession query = store.QuerySession(Tenants.Node))
        {
            projects = await query.Query<Project>().AnyTenant().ToListAsync(cancellationToken);
        }

        foreach (Project project in projects)
        {
            await using IQuerySession session = store.QuerySession(project.Name);
            IReadOnlyList<IEvent> events = await session.Events.FetchStreamAsync(project.Id, token: cancellationToken);
            if (events.Any(e => e.Data is ProjectRegistered) && !await ImportedAsync(store, session, events, cancellationToken))
            {
                owner.Record(owner.Id);
                return;
            }
        }
    }

    /// <summary>
    /// Switches the default modules (<see cref="DefaultModules"/>) on for every project registered on the node
    /// before modules were, which is every project whose record has never named its modules, with
    /// nothing configured, so such a project runs the flows it ran before. A project whose modules
    /// were named, even as none, is left as it is, and so is a project whose registration was imported from
    /// another node's line: its modules are the owner's to switch on, and arrive with the owner's lines. The
    /// daemon runs it at start.
    /// </summary>
    public async Task SwitchOnDefaultsAsync(CancellationToken cancellationToken)
    {
        await writes.WaitAsync(cancellationToken);
        try
        {
            IReadOnlyList<Project> projects;
            await using (IQuerySession query = store.QuerySession(Tenants.Node))
            {
                projects = await query.Query<Project>().AnyTenant().ToListAsync(cancellationToken);
            }

            foreach (Project project in projects)
            {
                await using IDocumentSession session = store.LightweightSession(project.Name);
                IReadOnlyList<IEvent> events = await session.Events.FetchStreamAsync(project.Id, token: cancellationToken);
                if (events.Any(e => e.Data is ProjectModulesSet) || await ImportedAsync(store, session, events, cancellationToken))
                {
                    continue;
                }

                ProjectModulesSet set = ProjectDecider.SetModules(
                    project.Name, project, [.. project.Modules, .. defaults.Names], UpgradePrincipal.Id, clock.GetUtcNow());
                session.Events.Append(project.Id, set);
                await session.SaveChangesAsync(cancellationToken);
            }
        }
        finally
        {
            writes.Release();
        }
    }

    /// <summary>
    /// Whether the registration among <paramref name="events"/>, a project stream's, was stored from another node's
    /// line: its ledger record names an origin other than the one this store exports under, or the store has
    /// exported no line yet and so holds no line of its own.
    /// </summary>
    internal static async Task<bool> ImportedAsync(IDocumentStore store, IQuerySession session, IReadOnlyList<IEvent> events, CancellationToken cancellationToken)
    {
        if (events.FirstOrDefault(e => e.Data is ProjectRegistered) is not { } registration)
        {
            return false;
        }

        if (await session.LoadAsync<LedgerLine>(registration.Id, cancellationToken) is not { } line)
        {
            return false;
        }

        await using IQuerySession node = store.QuerySession(Tenants.Node);
        LedgerOrigin? self = await node.LoadAsync<LedgerOrigin>(LedgerOrigin.DocumentId, cancellationToken);
        return self is null || line.Origin != self.NodeId;
    }

    /// <summary>
    /// Every project registered on the node that <paramref name="principal"/> may act in: all of them,
    /// for a Module principal those its module is switched on for, or for a session principal its bound
    /// project. Read without a registry check.
    /// </summary>
    internal static async Task<IReadOnlyList<Project>> VisibleAsync(IDocumentStore store, Principal principal, CancellationToken cancellationToken)
    {
        await using IQuerySession session = store.QuerySession(Tenants.Node);
        IReadOnlyList<Project> projects = await session.Query<Project>().AnyTenant().ToListAsync(cancellationToken);
        return [.. projects.Where(p => ModuleScope.IsSwitchedOn(principal, p) && SessionScope.MayActIn(principal, p.Name))];
    }

    /// <summary>The name of every project registered on the node, read without a registry check.</summary>
    private static async Task<IReadOnlyList<string>> NamesAsync(IDocumentStore store, CancellationToken cancellationToken)
    {
        await using IQuerySession session = store.QuerySession(Tenants.Node);
        IReadOnlyList<Project> projects = await session.Query<Project>().AnyTenant().ToListAsync(cancellationToken);
        return [.. projects.Select(p => p.Name)];
    }

    /// <summary>
    /// The record held in <paramref name="tenant"/>, a name <see cref="Tenants.RequireProject"/> has
    /// already returned, or null when it holds none. Read without a registry check, for a service
    /// that has passed its own.
    /// </summary>
    internal static async Task<Project?> FindAsync(IDocumentStore store, string tenant, CancellationToken cancellationToken)
    {
        await using IQuerySession session = store.QuerySession(tenant);
        IReadOnlyList<Project> found = await session.Query<Project>().ToListAsync(cancellationToken);
        return found.Count == 0 ? null : found[0];
    }

    /// <summary>
    /// The profile setting of the project <paramref name="tenant"/> names, a name
    /// <see cref="Tenants.RequireProject"/> has already returned, read from the node tenant, or null
    /// when it names none. Read without a registry check, for a caller that has passed its own.
    /// </summary>
    private static async Task<ProjectProfile?> FindProfileAsync(IDocumentStore store, string tenant, CancellationToken cancellationToken)
    {
        await using IQuerySession session = store.QuerySession(Tenants.Node);
        IReadOnlyList<ProjectProfile> found = await session.Query<ProjectProfile>().Where(p => p.Project == tenant).ToListAsync(cancellationToken);
        return found.Count == 0 ? null : found[0];
    }
}
