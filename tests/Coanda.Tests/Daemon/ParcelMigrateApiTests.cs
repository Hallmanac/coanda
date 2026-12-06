using Coanda.Cli;
using Coanda.Core;
using Coanda.Core.Definitions;
using Coanda.Core.Parcels;
using Coanda.Core.Parcels.Events;
using Coanda.Core.Registry;
using Coanda.Core.Types;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Definitions;
using Coanda.Daemon.Parcels;
using Coanda.Tests.Daemon.FlowRuns;
using Fisher;
using JasperFx.Events;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Daemon;

/// <summary>
/// The parcel.migrate command through the daemon's migrate route: an open parcel moves onto the version of its type
/// the project holds now and records one event naming both versions, a parcel already there records nothing, and
/// every refusal records nothing and names its reason. People may migrate; agents and modules may not.
/// </summary>
public sealed class ParcelMigrateApiTests
{
    private const string Project = "alpha";
    private static readonly CancellationToken None = CancellationToken.None;

    private static readonly ParcelType Earlier = new()
    {
        Name = "chore",
        Stages = ["todo", "doing", "paused", "closed"],
        EntryStages = ["todo", "doing"],
        TerminalStage = "closed",
        Resolutions = ["completed"],
        PausedStage = "paused",
        Moves = new Dictionary<string, IReadOnlyList<string>> { ["todo"] = ["doing"] },
        Fields = [new FieldDeclaration { Name = "notes", Kind = FieldKinds.Text }],
    };

    private static readonly ParcelType Later = Earlier with { Resolutions = ["completed", "dropped"] };

    private static Task<ParcelMigrateResult> MigrateAsync(DaemonClient client, Guid parcelId) =>
        client.PostAsync<ParcelMigrateResult>("/parcels/migrate", new ParcelMigrateRequest(Project, parcelId), None);

    private static Task<ParcelView> AddAsync(DaemonClient client, string title, string? stage = null) =>
        client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, Earlier.Name, title, stage), None);

    [Fact]
    public async Task An_open_parcel_moves_onto_the_version_held_now_recording_one_event_and_a_second_migration_records_nothing()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp);
        using var client = new DaemonClient(temp.Home);
        ParcelView parcel = await AddAsync(client, "Migrate me");
        await client.PostAsync<ParcelView>("/parcels/set-field", new ParcelSetFieldRequest(Project, parcel.Id, "notes", FieldValue.OfText("Kept.")), None);
        await Publishing.TypeAsync(daemon, Project, Later);

        // Before the migration the parcel closes only with its own version's resolutions.
        await Assert.ThrowsAsync<DomainException>(
            () => client.PostAsync<ParcelView>("/parcels/close", new ParcelCloseRequest(Project, parcel.Id, "dropped", "Not needed."), None));

        ParcelMigrateResult migrated = await MigrateAsync(client, parcel.Id);

        Assert.Equal((true, "chore", Earlier.Hash, Later.Hash), (migrated.Migrated, migrated.Type, migrated.FromTypeHash, migrated.ToTypeHash));
        ParcelView shown = await client.GetAsync<ParcelView>($"/parcels/{parcel.Id}?project={Project}", None);
        Assert.Equal(Later.Hash, shown.TypeHash);
        Assert.Equal((parcel.Stage, FieldValue.OfText("Kept.")), (shown.Stage, Assert.Single(shown.Fields).Value));
        IEvent last = (await EventsAsync(daemon, parcel.Id))[^1];
        ParcelMigrated recorded = Assert.IsType<ParcelMigrated>(last.Data);
        Assert.Equal((parcel.Id, "chore", Earlier.Hash, Later.Hash, parcel.CreatedBy), (recorded.ParcelId, recorded.TypeName, recorded.FromTypeHash, recorded.ToTypeHash, recorded.MigratedBy));

        // Already at the version held now, the parcel is left as it is.
        int count = (await EventsAsync(daemon, parcel.Id)).Count;
        ParcelMigrateResult again = await MigrateAsync(client, parcel.Id);
        Assert.Equal((false, Later.Hash, Later.Hash), (again.Migrated, again.FromTypeHash, again.ToTypeHash));
        Assert.Equal(count, (await EventsAsync(daemon, parcel.Id)).Count);

        // The parcel now closes with the later version's resolutions.
        ParcelView closed = await client.PostAsync<ParcelView>("/parcels/close", new ParcelCloseRequest(Project, parcel.Id, "dropped", "Not needed."), None);
        Assert.Equal("dropped", closed.Resolution);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_parcel_whose_version_this_node_no_longer_holds_is_migrated()
    {
        string unheld = $"sha256:{new string('b', 64)}";
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp);
        using var client = new DaemonClient(temp.Home);
        Guid parcelId = Ids.New();
        await using (IDocumentSession session = daemon.Services.GetRequiredService<IDocumentStore>().LightweightSession(Project))
        {
            session.Events.StartStream<Parcel>(parcelId, new ParcelCreated(parcelId, Project, Earlier.Name, unheld, "todo", "From elsewhere", "peer", DateTimeOffset.UtcNow));
            await session.SaveChangesAsync(None);
        }

        await Assert.ThrowsAsync<DomainException>(
            () => client.PostAsync<ParcelView>("/parcels/move", new ParcelMoveRequest(Project, parcelId, "doing"), None));

        ParcelMigrateResult migrated = await MigrateAsync(client, parcelId);

        Assert.Equal((true, unheld, Earlier.Hash), (migrated.Migrated, migrated.FromTypeHash, migrated.ToTypeHash));
        Assert.Equal("doing", (await client.PostAsync<ParcelView>("/parcels/move", new ParcelMoveRequest(Project, parcelId, "doing"), None)).Stage);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task Each_refusal_names_its_reason_and_records_nothing()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp);
        using var client = new DaemonClient(temp.Home);
        IDocumentStore store = daemon.Services.GetRequiredService<IDocumentStore>();
        ParcelView doing = await AddAsync(client, "Doing", "doing");
        ParcelView held = await AddAsync(client, "Held");
        ParcelView closed = await AddAsync(client, "Closed");
        ParcelView noted = await AddAsync(client, "Noted");
        await client.PostAsync<ParcelView>("/parcels/close", new ParcelCloseRequest(Project, closed.Id, "completed", "Done."), None);
        await client.PostAsync<ParcelView>("/parcels/set-field", new ParcelSetFieldRequest(Project, noted.Id, "notes", FieldValue.OfText("A text.")), None);
        Guid flowRun = Ids.New();
        await using (IDocumentSession session = store.LightweightSession(Project))
        {
            session.Events.Append(held.Id, new ParcelFlowRunAttached(held.Id, flowRun, DateTimeOffset.UtcNow));
            await session.SaveChangesAsync(None);
        }

        // The version held now has no 'doing', and declares 'notes' a list.
        ParcelType renamed = Later with
        {
            Stages = ["todo", "working", "paused", "closed"],
            EntryStages = ["todo"],
            Moves = new Dictionary<string, IReadOnlyList<string>> { ["todo"] = ["working"] },
            Fields = [new FieldDeclaration { Name = "notes", Kind = FieldKinds.TextList }],
        };
        await Publishing.TypeAsync(daemon, Project, renamed);
        string version = $"'chore@{renamed.Hash}', the version the project holds now";

        (Guid Parcel, string Message)[] refusals =
        [
            (doing.Id, $"Parcel {Ids.Short(doing.Id)} is at stage 'doing', which {version}, does not have; its stages are todo, working, paused, closed. A parcel migrates only onto a version that has its current stage by name."),
            (held.Id, $"Parcel {Ids.Short(held.Id)} is held by flow run {Ids.Short(flowRun)}, and a parcel a live flow run holds is migrated by nobody; stop flow run {Ids.Short(flowRun)} (flow-run.stop) before migrating the parcel."),
            (closed.Id, $"Parcel {Ids.Short(closed.Id)} is closed (completed); a closed parcel keeps the version of its type it closed under, and nothing migrates it."),
            (noted.Id, $"Parcel {Ids.Short(noted.Id)} holds a value of another kind than {version}, declares its field: field 'notes' holds a text, and the version declares it a list of text. A parcel migrates only onto a version that declares each field it holds a value in with that value's kind."),
        ];
        await AssertRefusedAsync(daemon, client, refusals);

        // A version whose terminal stage carries the name of the parcel's stage.
        ParcelType ending = Earlier with
        {
            Stages = ["todo", "done", "paused", "doing"],
            EntryStages = ["todo"],
            TerminalStage = "doing",
            Moves = new Dictionary<string, IReadOnlyList<string>> { ["todo"] = ["done"] },
        };
        await Publishing.TypeAsync(daemon, Project, ending);
        await AssertRefusedAsync(
            daemon,
            client,
            [(doing.Id, $"Parcel {Ids.Short(doing.Id)} is at stage 'doing', which is the terminal stage of 'chore@{ending.Hash}', the version the project holds now; an open parcel there could only be closed, so it is not migrated.")]);

        // A project that resolves no version of the type.
        await RetireAsync(daemon, ending.Name);
        await AssertRefusedAsync(
            daemon,
            client,
            [(doing.Id, $"Project '{Project}' resolves no version of parcel type 'chore', so there is none to migrate parcel {Ids.Short(doing.Id)} onto; it keeps 'chore@{Earlier.Hash}'.")]);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task Owner_and_member_principals_may_migrate_and_agent_and_module_principals_are_refused()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp);
        using var client = new DaemonClient(temp.Home);
        ParcelView first = await AddAsync(client, "First");
        ParcelView second = await AddAsync(client, "Second");
        await Publishing.TypeAsync(daemon, Project, Later);
        ParcelService parcels = daemon.Services.GetRequiredService<ParcelService>();

        Assert.True((await parcels.MigrateAsync(Principal.LocalOwner, Project, first.Id, None)).Recorded);
        Assert.True((await parcels.MigrateAsync(new Principal("pat", Role.Member), Project, second.Id, None)).Recorded);

        foreach ((Principal principal, string role) in new[] { (new Principal("agent", Role.Agent), "Agent"), (Principal.ForModule("software"), "Module") })
        {
            DomainException refused = await Assert.ThrowsAsync<DomainException>(() => parcels.MigrateAsync(principal, Project, first.Id, None));
            Assert.Equal($"'parcel.migrate' is not open to the {role} role.", refused.Message);
        }

        RegistryEntry entry = CommandRegistry.Require("parcel.migrate", Principal.LocalOwner);
        Assert.Equal(EntryKind.Command, entry.Kind);
        Assert.False(string.IsNullOrWhiteSpace(entry.Description));

        await daemon.StopAsync(None);
    }

    private static async Task AssertRefusedAsync(RunningDaemon daemon, DaemonClient client, IReadOnlyList<(Guid Parcel, string Message)> refusals)
    {
        foreach ((Guid parcel, string message) in refusals)
        {
            int before = (await EventsAsync(daemon, parcel)).Count;
            DomainException refused = await Assert.ThrowsAsync<DomainException>(() => MigrateAsync(client, parcel));
            Assert.Equal(message, refused.Message);
            Assert.Equal(before, (await EventsAsync(daemon, parcel)).Count);
        }
    }

    private static async Task<RunningDaemon> StartAsync(TemporaryHome temp)
    {
        RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await Publishing.TypeAsync(daemon, Project, Earlier);
        return daemon;
    }

    /// <summary>Retires every published definition of the parcel type named <paramref name="name"/> in the project.</summary>
    private static async Task RetireAsync(RunningDaemon daemon, string name)
    {
        DefinitionService definitions = daemon.Services.GetRequiredService<DefinitionService>();
        var resolver = new DefinitionResolver(daemon.Services.GetRequiredService<IDocumentStore>());
        while (await resolver.ResolveAsync(Project, DefinitionKind.ParcelType, name, None) is { } published)
        {
            await definitions.RetireAsync(Principal.LocalOwner, Project, published.Id, None);
        }
    }

    private static async Task<IReadOnlyList<IEvent>> EventsAsync(RunningDaemon daemon, Guid parcelId)
    {
        await using IQuerySession session = daemon.Services.GetRequiredService<IDocumentStore>().QuerySession(Project);
        return await session.Events.FetchStreamAsync(parcelId, token: None);
    }
}
