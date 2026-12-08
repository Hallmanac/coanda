using Coanda.Core;
using Coanda.Core.FlowRuns;
using Coanda.Core.Parcels;
using Coanda.Core.Parcels.Events;
using Coanda.Core.Projects;
using Coanda.Core.Registry;
using Coanda.Core.Types;
using Coanda.Daemon.Definitions;
using Coanda.Daemon.FlowRuns;
using Coanda.Daemon.Modules;
using Coanda.Daemon.Projects;
using Coanda.Daemon.Store;
using Fisher;
using JasperFx;
using JasperFx.Events.Documents;

namespace Coanda.Daemon.Parcels;

/// <summary>
/// The daemon's side of every parcel command and query: open a session for the project (the
/// tenant), ask the decider, append, save. The registry check is the caller's first line. A parcel
/// is created only in a project that has a record. A new parcel's type is whatever
/// <see cref="DefinitionResolver"/> resolves for its project; an existing parcel keeps the version
/// whose hash it recorded, until a migration moves it onto the version the project holds now. Every move runs the gates its type binds to it, from the daemon's gates,
/// the shipped gate set when it is given none.
/// </summary>
public sealed class ParcelService(IDocumentStore store, TimeProvider clock, GateSet? gates = null)
{
    private readonly DefinitionResolver definitions = new(store);
    private readonly GateSet gates = gates ?? GateSet.Shipped;

    public Task<Parcel> AddAsync(Principal principal, string project, string typeName, string title, string? stage, CancellationToken cancellationToken) =>
        AddAsync(principal, project, typeName, title, stage, origin: null, cancellationToken);

    /// <summary>Creates a parcel recording <paramref name="origin"/>, what created it when a person's add did not.</summary>
    public Task<Parcel> AddAsync(
        Principal principal, string project, string typeName, string title, string? stage, string? origin, CancellationToken cancellationToken) =>
        AddAsync(principal, project, typeName, title, stage, origin, derivedFrom: null, cancellationToken);

    /// <summary>
    /// Creates a parcel recording <paramref name="origin"/>, and, when <paramref name="derivedFrom"/> names a
    /// parcel, a derived-from relation to it in the same save, directly after the creation on the new parcel's
    /// stream. The relation names a parcel of the project this node holds and, when it names a flow run, one this
    /// node holds that runs on that parcel (<see cref="ParcelDecider.DeriveFrom"/>); a relation refused creates no parcel.
    /// </summary>
    public Task<Parcel> AddAsync(
        Principal principal, string project, string typeName, string title, string? stage, string? origin, DerivedFrom? derivedFrom,
        CancellationToken cancellationToken) =>
        AddAsync(principal, project, typeName, title, stage, origin, derivedFrom, fields: [], blockedBy: [], cancellationToken);

    /// <summary>
    /// Creates a parcel as <see cref="AddAsync(Principal, string, string, string, string?, string?, DerivedFrom?, CancellationToken)"/>
    /// does, recording a blocked-by relation to each parcel <paramref name="blockedBy"/> names, in order, after any
    /// derived-from relation, and holding each of <paramref name="fields"/>' values: one field-set per value, in order,
    /// after the relations. All of them are appended in the save that creates the parcel, so no reader finds the parcel
    /// without them. Each blocked-by is held to the rules any relation is held to (<see cref="ParcelDecider.Relate"/>),
    /// and each value to the rules a set-field holds it to, as <paramref name="principal"/> under no dispatch
    /// (<see cref="ParcelDecider.RequireMaySetField"/>, <see cref="ParcelDecider.SetField"/>); a relation or a value
    /// refused creates no parcel.
    /// </summary>
    public Task<Parcel> AddAsync(
        Principal principal, string project, string typeName, string title, string? stage, string? origin, DerivedFrom? derivedFrom,
        IReadOnlyList<(string Field, FieldValue Value)> fields, IReadOnlyList<Guid> blockedBy, CancellationToken cancellationToken) =>
        AddAsync(principal, project, typeName, title, stage, origin, derivedFrom, fields, blockedBy, repos: [], cancellationToken);

    /// <summary>
    /// Creates a parcel as <see cref="AddAsync(Principal, string, string, string, string?, string?, DerivedFrom?, IReadOnlyList{ValueTuple{string, FieldValue}}, IReadOnlyList{Guid}, CancellationToken)"/>
    /// does, and, when <paramref name="repos"/> names any repository, one more field-set after the other values, setting the
    /// type's tag field (<see cref="ParcelType.TagField"/>) to those names, in the same save. This is the derive-parcels
    /// step's path for a derived task's repository, and the one way past the set-field rule's refusal of a field a module
    /// owns (<see cref="ParcelDecider.RequireMaySetField"/>), which <paramref name="fields"/> stays held to: the tag is
    /// set by <paramref name="principal"/> whoever owns it, but only to names that are each exactly one of the project's
    /// repository names, compared ordinally, and none named twice, on a type that marks a tag field. The value is
    /// otherwise held to the rules any value is (<see cref="ParcelDecider.SetField"/>). A name refused creates no parcel.
    /// </summary>
    public async Task<Parcel> AddAsync(
        Principal principal, string project, string typeName, string title, string? stage, string? origin, DerivedFrom? derivedFrom,
        IReadOnlyList<(string Field, FieldValue Value)> fields, IReadOnlyList<Guid> blockedBy, IReadOnlyList<string> repos,
        CancellationToken cancellationToken)
    {
        CommandRegistry.Require("parcel.add", principal);
        string tenant = Tenants.RequireProject(project);
        Project registered = await RequireRegisteredAsync(tenant, cancellationToken);
        ParcelType type = await RequireTypeAsync(tenant, typeName, cancellationToken);
        FieldDeclaration? tag = repos.Count == 0
            ? null
            : RequireTag(type, registered, repos);
        DateTimeOffset now = clock.GetUtcNow();
        ParcelCreated created = ParcelDecider.Create(type, gates, tenant, title, stage, principal.Id, now, origin);
        Parcel parcel = Parcel.Create(created);
        List<object> events = [created];

        await using IDocumentSession session = store.LightweightSession(created.Project);
        if (derivedFrom is not null)
        {
            Parcel? related = await session.LoadAsync<Parcel>(derivedFrom.ParcelId, cancellationToken);
            FlowRun? flowRun = await FlowRunOfAsync(session, derivedFrom.FlowRunId, cancellationToken);
            ParcelRelationRecorded relation = ParcelDecider.DeriveFrom(created, derivedFrom, related, flowRun, now);
            parcel.Apply(relation);
            events.Add(relation);
        }

        foreach (Guid blocker in blockedBy)
        {
            Parcel? related = await session.LoadAsync<Parcel>(blocker, cancellationToken);
            ParcelRelationRecorded relation = ParcelDecider.Relate(parcel, RelationKinds.BlockedBy, blocker, related, null, null, principal.Id, now);
            parcel.Apply(relation);
            events.Add(relation);
        }

        foreach ((string field, FieldValue value) in fields)
        {
            ParcelDecider.RequireMaySetField(type, field, principal, underDispatch: false);
            ParcelFieldSet set = ParcelDecider.SetField(type, parcel, field, value, principal.Id, now);
            parcel.Apply(set);
            events.Add(set);
        }

        if (tag is not null)
        {
            ParcelFieldSet set = ParcelDecider.SetField(type, parcel, tag.Name, FieldValue.OfItems([.. repos]), principal.Id, now);
            parcel.Apply(set);
            events.Add(set);
        }

        session.Events.StartStream<Parcel>(created.ParcelId, [.. events]);
        await session.SaveChangesAsync(cancellationToken);
        return parcel;
    }

    /// <summary>
    /// Records on the parcel a relation of <paramref name="kind"/> to <paramref name="relatedParcelId"/>, another
    /// parcel of the project this node holds, naming <paramref name="flowRunId"/> when it is given. A derived-from
    /// is recorded only when its parcel is created, so here it is refused (<see cref="ParcelDecider.Relate"/>).
    /// </summary>
    public async Task<Parcel> RelateAsync(
        Principal principal, string project, Guid parcelId, string kind, Guid relatedParcelId, Guid? flowRunId, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("parcel.relate", principal);
        string tenant = Tenants.RequireProject(project);

        await using IDocumentSession session = store.LightweightSession(tenant);
        var stream = await session.Events.FetchForWriting<Parcel>(parcelId, cancellationToken);
        Parcel parcel = stream.Aggregate ?? throw NotFound(parcelId, project);
        Parcel? related = await session.LoadAsync<Parcel>(relatedParcelId, cancellationToken);
        FlowRun? flowRun = await FlowRunOfAsync(session, flowRunId, cancellationToken);
        ParcelRelationRecorded relation = ParcelDecider.Relate(parcel, kind, relatedParcelId, related, flowRunId, flowRun, principal.Id, clock.GetUtcNow());
        stream.AppendOne(relation);
        await SaveGuardedAsync(session, parcelId, cancellationToken);

        parcel.Apply(relation);
        return parcel;
    }

    /// <summary>A move made on nobody's flow run's behalf, as a person's move through the API is.</summary>
    public Task<Parcel> MoveAsync(Principal principal, string project, Guid parcelId, string to, CancellationToken cancellationToken) =>
        MoveAsync(principal, project, parcelId, to, forFlowRun: null, cancellationToken);

    /// <summary>
    /// Moves the parcel on behalf of <paramref name="forFlowRun"/>, or of no flow run when it is null. The flow run is
    /// named explicitly and never read from the principal's id: a parcel a live flow run holds moves only for that flow run.
    /// </summary>
    public async Task<Parcel> MoveAsync(
        Principal principal, string project, Guid parcelId, string to, Guid? forFlowRun, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("parcel.move", principal);
        string tenant = Tenants.RequireProject(project);
        SessionScope.RequireBoundProject(principal, tenant);

        await using IDocumentSession session = store.LightweightSession(tenant);
        await RequireOwnParcelAsync(session, principal, parcelId, cancellationToken);
        var stream = await session.Events.FetchForWriting<Parcel>(parcelId, cancellationToken);
        Parcel parcel = stream.Aggregate ?? throw NotFound(parcelId, project);
        ParcelType type = await RequireKeptTypeAsync(tenant, parcel, cancellationToken);
        ParcelMoved moved = ParcelDecider.Move(type, gates, parcel, to, principal.Id, clock.GetUtcNow(), forFlowRun);
        stream.AppendOne(moved);
        await SaveGuardedAsync(session, parcelId, cancellationToken);

        parcel.Apply(moved);
        return parcel;
    }

    /// <summary>
    /// Moves the parcel onto the version of its type the project resolves now by name (<see cref="ParcelDecider.Migrate"/>),
    /// reading nothing of the version it keeps, so a parcel whose version this node no longer holds migrates too. A
    /// parcel already at that version is left as it is, and the migration says so by recording nothing. A refusal
    /// records nothing either.
    /// </summary>
    public async Task<ParcelMigration> MigrateAsync(Principal principal, string project, Guid parcelId, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("parcel.migrate", principal);
        string tenant = Tenants.RequireProject(project);

        await using IDocumentSession session = store.LightweightSession(tenant);
        var stream = await session.Events.FetchForWriting<Parcel>(parcelId, cancellationToken);
        Parcel parcel = stream.Aggregate ?? throw NotFound(parcelId, project);
        string kept = parcel.TypeHash;
        ParcelType current = await definitions.ResolveParcelTypeAsync(tenant, parcel.TypeName, cancellationToken)
            ?? throw new DomainException(
                $"Project '{tenant}' resolves no version of parcel type '{parcel.TypeName}', so there is none to migrate parcel {Ids.Short(parcel.Id)} onto; it keeps '{parcel.TypeName}@{kept}'.");
        if (ParcelDecider.Migrate(current, parcel, principal.Id, clock.GetUtcNow()) is not { } migrated)
        {
            return new ParcelMigration(parcel, kept, kept, Recorded: false);
        }

        stream.AppendOne(migrated);
        await SaveGuardedAsync(session, parcelId, cancellationToken);

        parcel.Apply(migrated);
        return new ParcelMigration(parcel, migrated.FromTypeHash, migrated.ToTypeHash, Recorded: true);
    }

    /// <summary>Records a value in one of the parcel's fields, replacing the value it held, under the type version the parcel keeps.</summary>
    public Task<Parcel> SetFieldAsync(
        Principal principal, string project, Guid parcelId, string field, FieldValue value, CancellationToken cancellationToken) =>
        SetFieldAsync(principal, project, parcelId, field, value, dispatch: null, cancellationToken);

    /// <summary>
    /// Records a value in one of the parcel's fields under <paramref name="dispatch"/>, when it names
    /// one: the flow run that recorded it would take an outcome under its id now, and runs on this
    /// parcel. Whether the principal may set the field at all is read from the type version the parcel
    /// keeps (<see cref="ParcelDecider.RequireMaySetField"/>): a field a module owns is set
    /// by that module, with no dispatch, and by the owner alone; any other field is set by a Module
    /// principal only by naming a dispatch of one of its own module's steps
    /// (<see cref="FlowRunDecider.RequireHeldBy"/>).
    /// </summary>
    public async Task<Parcel> SetFieldAsync(
        Principal principal, string project, Guid parcelId, string field, FieldValue value, NamedDispatch? dispatch, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("parcel.set-field", principal);
        string tenant = Tenants.RequireProject(project);
        SessionScope.RequireBoundProject(principal, tenant);
        await ModuleScope.RequireSwitchedOnAsync(store, principal, tenant, cancellationToken);

        await using IDocumentSession session = store.LightweightSession(tenant);
        await RequireOwnParcelAsync(session, principal, parcelId, cancellationToken);
        var stream = await session.Events.FetchForWriting<Parcel>(parcelId, cancellationToken);
        Parcel parcel = stream.Aggregate ?? throw NotFound(parcelId, project);
        ParcelType type = await RequireKeptTypeAsync(tenant, parcel, cancellationToken);
        ParcelDecider.RequireMaySetField(type, field, principal, underDispatch: dispatch is not null);
        if (dispatch is not null)
        {
            await RequireDispatchOnAsync(session, principal, tenant, parcel, dispatch, cancellationToken);
        }

        ParcelFieldSet set = ParcelDecider.SetField(type, parcel, field, value, principal.Id, clock.GetUtcNow());
        stream.AppendOne(set);
        await SaveGuardedAsync(session, parcelId, cancellationToken);

        parcel.Apply(set);
        return parcel;
    }

    public async Task<Parcel> CloseAsync(Principal principal, string project, Guid parcelId, string resolution, string reason, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("parcel.close", principal);
        string tenant = Tenants.RequireProject(project);

        await using IDocumentSession session = store.LightweightSession(tenant);
        var stream = await session.Events.FetchForWriting<Parcel>(parcelId, cancellationToken);
        Parcel parcel = stream.Aggregate ?? throw NotFound(parcelId, project);
        ParcelType type = await RequireKeptTypeAsync(tenant, parcel, cancellationToken);
        ParcelClosed closed = ParcelDecider.Close(type, gates, parcel, resolution, reason, principal.Id, clock.GetUtcNow());
        stream.AppendOne(closed);
        await SaveGuardedAsync(session, parcelId, cancellationToken);

        parcel.Apply(closed);
        return parcel;
    }

    /// <summary>
    /// Records a claim on the parcel naming <paramref name="nodeId"/>, this node, unless this node has already
    /// claimed it, which records nothing and gives false. A closed parcel, and one where this node has seen
    /// another node's claim and made none of its own, are refused (<see cref="ClaimDecider.Claim"/>), and so is
    /// every parcel of a project with no repos, which has no carrier to push the claim to; a refusal stores nothing.
    /// </summary>
    public async Task<(Parcel Parcel, bool Recorded)> ClaimAsync(Principal principal, string project, Guid parcelId, Guid nodeId, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("parcel.claim", principal);
        string tenant = Tenants.RequireProject(project);

        Project registered = await ProjectService.FindAsync(store, tenant, cancellationToken)
            ?? throw new DomainException(ProjectService.Unregistered(tenant));
        await using IDocumentSession session = store.LightweightSession(tenant);
        var stream = await session.Events.FetchForWriting<Parcel>(parcelId, cancellationToken);
        Parcel parcel = stream.Aggregate ?? throw NotFound(parcelId, project);
        IReadOnlyList<StoredClaim> stored = await ParcelClaims.StoredAsync(store, session, parcel, cancellationToken);
        if (ClaimDecider.Claim(registered, parcel, stored, nodeId, principal.Id, clock.GetUtcNow()) is not { } claimed)
        {
            return (parcel, false);
        }

        stream.AppendOne(claimed);
        await SaveGuardedAsync(session, parcelId, cancellationToken);

        parcel.Apply(claimed);
        return (parcel, true);
    }

    public async Task<IReadOnlyList<Parcel>> ListAsync(Principal principal, string project, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("parcel.list", principal);
        string tenant = Tenants.RequireProject(project);
        SessionScope.RequireBoundProject(principal, tenant);
        await ModuleScope.RequireSwitchedOnAsync(store, principal, tenant, cancellationToken);

        await using IQuerySession session = store.QuerySession(tenant);
        IReadOnlyList<Parcel> parcels = await session.Query<Parcel>().OrderBy(p => p.CreatedAt).ToListAsync(cancellationToken);
        return parcels;
    }

    public async Task<Parcel?> ShowAsync(Principal principal, string project, Guid parcelId, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("parcel.show", principal);
        string tenant = Tenants.RequireProject(project);
        SessionScope.RequireBoundProject(principal, tenant);
        await ModuleScope.RequireSwitchedOnAsync(store, principal, tenant, cancellationToken);

        await using IQuerySession session = store.QuerySession(tenant);
        return await session.LoadAsync<Parcel>(parcelId, cancellationToken);
    }

    /// <summary>
    /// The parcel as it stood at <paramref name="version"/> of its stream, folded from its events up to
    /// and including that version, or null when the project holds no such parcel.
    /// </summary>
    public async Task<Parcel?> ShowAtAsync(Principal principal, string project, Guid parcelId, long version, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("parcel.show", principal);
        string tenant = Tenants.RequireProject(project);
        SessionScope.RequireBoundProject(principal, tenant);
        await ModuleScope.RequireSwitchedOnAsync(store, principal, tenant, cancellationToken);

        await using IQuerySession session = store.QuerySession(tenant);
        return await session.Events.AggregateStreamAsync<Parcel>(parcelId, version, token: cancellationToken);
    }

    /// <summary>The parcel in the project whose creation recorded <paramref name="origin"/>, or null when there is none.</summary>
    public async Task<Parcel?> FindByOriginAsync(Principal principal, string project, string origin, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("parcel.list", principal);
        string tenant = Tenants.RequireProject(project);
        SessionScope.RequireBoundProject(principal, tenant);
        await ModuleScope.RequireSwitchedOnAsync(store, principal, tenant, cancellationToken);

        await using IQuerySession session = store.QuerySession(tenant);
        IReadOnlyList<Parcel> found = await session.Query<Parcel>().Where(p => p.Origin == origin).ToListAsync(cancellationToken);
        return found.Count == 0 ? null : found[0];
    }

    /// <summary>The parcel type that resolution returns for the project by name, or null when it returns none.</summary>
    public async Task<ParcelType?> ResolveTypeAsync(Principal principal, string project, string name, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("type.list", principal);
        string tenant = Tenants.RequireProject(project);
        SessionScope.RequireBoundProject(principal, tenant);
        await ModuleScope.RequireSwitchedOnAsync(store, principal, tenant, cancellationToken);
        return await definitions.ResolveParcelTypeAsync(tenant, name, cancellationToken);
    }

    /// <summary>The version of a parcel type that the project holds by its hash, or null when it holds none; a parcel reads its fields from the version it keeps.</summary>
    public async Task<ParcelType?> TypeVersionAsync(Principal principal, string project, string typeHash, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("parcel.show", principal);
        string tenant = Tenants.RequireProject(project);
        SessionScope.RequireBoundProject(principal, tenant);
        await ModuleScope.RequireSwitchedOnAsync(store, principal, tenant, cancellationToken);
        return await definitions.ResolveParcelTypeByHashAsync(tenant, typeHash, cancellationToken);
    }

    /// <summary>The parcel types that resolution returns for the project, ordered by name.</summary>
    public async Task<IReadOnlyList<ParcelType>> TypesAsync(Principal principal, string project, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("type.list", principal);
        string tenant = Tenants.RequireProject(project);
        SessionScope.RequireBoundProject(principal, tenant);
        await ModuleScope.RequireSwitchedOnAsync(store, principal, tenant, cancellationToken);
        return await definitions.ResolveParcelTypesAsync(tenant, cancellationToken);
    }

    /// <summary>
    /// A parcel is created only in a registered project. A registered project may have no repo, which this
    /// check does not prevent: a software step that acts on a repo pauses when it finds none, and the checkout
    /// step answers done without a checkout for a parcel whose type names no repo.
    /// </summary>
    private async Task<Project> RequireRegisteredAsync(string project, CancellationToken cancellationToken) =>
        await ProjectService.FindAsync(store, project, cancellationToken)
            ?? throw new DomainException(ProjectService.Unregistered(project));

    /// <summary>
    /// The tag field of <paramref name="type"/> that <paramref name="repos"/> is set in, or a <see cref="DomainException"/>
    /// when the type marks none, or when a name is not exactly one of <paramref name="project"/>'s repository names,
    /// compared ordinally, or is named twice.
    /// </summary>
    private static FieldDeclaration RequireTag(ParcelType type, Project project, IReadOnlyList<string> repos)
    {
        FieldDeclaration tag = type.TagField
            ?? throw new DomainException($"Parcel type '{type.Name}' marks no tag field, so a parcel of it is created naming no repository.");
        foreach ((string name, int index) in repos.Select((name, index) => (name, index)))
        {
            if (!project.Repos.Any(repo => string.Equals(repo.Name, name, StringComparison.Ordinal)))
            {
                throw new DomainException($"The name '{name}' is not exactly the name of one of the project's repositories; {RepoNames.Describe(project)}");
            }

            if (repos.Take(index).Contains(name, StringComparer.Ordinal))
            {
                throw new DomainException($"The repository '{name}' is named more than once for one parcel.");
            }
        }

        return tag;
    }

    private async Task<ParcelType> RequireTypeAsync(string project, string name, CancellationToken cancellationToken)
    {
        ParcelType? type = await definitions.ResolveParcelTypeAsync(project, name, cancellationToken);
        if (type is not null)
        {
            return type;
        }

        IReadOnlyList<ParcelType> installed = await definitions.ResolveParcelTypesAsync(project, cancellationToken);
        throw new DomainException($"'{name}' is not an installed parcel type; installed: {string.Join(", ", installed.Select(t => t.Name))}.");
    }

    /// <summary>A parcel keeps the type version it was created under until a migration moves it onto a newer one; a newer version applies to new parcels only.</summary>
    private async Task<ParcelType> RequireKeptTypeAsync(string project, Parcel parcel, CancellationToken cancellationToken)
    {
        ParcelType? type = await definitions.ResolveParcelTypeByHashAsync(project, parcel.TypeHash, cancellationToken);
        return type
            ?? throw new DomainException($"The '{parcel.TypeName}' type version {parcel.TypeHash} that parcel {Ids.Short(parcel.Id)} keeps is no longer held.");
    }

    /// <summary>
    /// Holds a session principal to the parcel its bound flow run runs on, read in the project's tenant, and,
    /// as a flow-run write is held, to that flow run as read here still expecting its launch
    /// (<see cref="SessionScope.RequireOwnParcel"/>). The flow run is read before the parcel's write and
    /// outside its optimistic save, so a launch that ends between this read and that save is not caught.
    /// A principal with no session reads nothing and passes.
    /// </summary>
    private static async Task RequireOwnParcelAsync(
        IQuerySession session, Principal principal, Guid parcelId, CancellationToken cancellationToken)
    {
        if (principal.Session is not { } bound)
        {
            return;
        }

        FlowRun? boundFlowRun = await session.LoadAsync<FlowRun>(bound.FlowRunId, cancellationToken);
        SessionScope.RequireOwnParcel(principal, parcelId, boundFlowRun);
    }

    /// <summary>
    /// Refuses a write on <paramref name="parcel"/> under <paramref name="dispatch"/> unless the flow run
    /// that names it would take an outcome under its id now, holding it for the principal's module when
    /// the principal is a Module principal, and that flow run runs on <paramref name="parcel"/>.
    /// </summary>
    private static async Task RequireDispatchOnAsync(
        IQuerySession session, Principal principal, string tenant, Parcel parcel, NamedDispatch dispatch, CancellationToken cancellationToken)
    {
        FlowRun flowRun = await session.LoadAsync<FlowRun>(dispatch.FlowRunId, cancellationToken)
            ?? throw new DomainException(
                $"No flow run {Ids.Short(dispatch.FlowRunId)} in project '{tenant}', so it holds no dispatch {Ids.Short(dispatch.DispatchId)}.");

        if (principal.Role == Role.Module)
        {
            FlowRunDecider.RequireHeldBy(flowRun, dispatch.DispatchId, principal.Module ?? string.Empty);
        }
        else
        {
            FlowRunDecider.RequireOutcomeAccepted(flowRun, dispatch.DispatchId);
        }

        if (flowRun.ParcelId != parcel.Id)
        {
            throw new DomainException(
                $"Dispatch {Ids.Short(dispatch.DispatchId)} is flow run {Ids.Short(flowRun.Id)}'s, which runs on parcel {Ids.Short(flowRun.ParcelId)}, not parcel {Ids.Short(parcel.Id)}; a write under a dispatch is made on its flow run's parcel only.");
        }
    }

    /// <summary>The flow run <paramref name="flowRunId"/> names as the project's record holds it, or null when it names none or the record holds none.</summary>
    private static async Task<FlowRun?> FlowRunOfAsync(IQuerySession session, Guid? flowRunId, CancellationToken cancellationToken) =>
        flowRunId is Guid id
            ? await session.LoadAsync<FlowRun>(id, cancellationToken)
            : null;

    /// <summary>
    /// Saves a write to an existing parcel, turning a failed version check (another write, a flow run's
    /// attach say, reached the parcel's stream after this one read it) into a refusal.
    /// </summary>
    private static async Task SaveGuardedAsync(IDocumentSession session, Guid parcelId, CancellationToken cancellationToken)
    {
        try
        {
            await session.SaveChangesAsync(cancellationToken);
        }
        catch (ConcurrencyException)
        {
            throw new DomainException(
                $"Parcel {Ids.Short(parcelId)} changed while this change was being recorded, so nothing was. Read it again and retry.");
        }
    }

    private static DomainException NotFound(Guid parcelId, string project) =>
        new($"No parcel {Ids.Short(parcelId)} in project '{project}'.");
}
