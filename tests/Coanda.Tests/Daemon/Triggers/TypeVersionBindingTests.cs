using System.Text.Json;
using Coanda.Cli;
using Coanda.Core;
using Coanda.Core.Definitions;
using Coanda.Core.Flows;
using Coanda.Core.Parcels;
using Coanda.Core.Parcels.Events;
using Coanda.Core.Registry;
using Coanda.Core.Types;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Definitions;
using Coanda.Daemon.Parcels;
using Coanda.Daemon.Store;
using Coanda.Daemon.SystemSteps;
using Coanda.Daemon.Triggers;
using Coanda.Tests.Daemon.FlowRuns;
using Fisher;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Coanda.Tests.Daemon.Triggers;

/// <summary>
/// A parcel entering a stage starts the flow that the version of its type it was created under binds there, whatever a
/// later version of the type binds. Each case publishes two versions of the project's own type 'chore', creates a parcel
/// under each, and has them enter 'doing'.
/// </summary>
public sealed class TypeVersionBindingTests
{
    private const string Project = "alpha";
    private const string Stage = "doing";
    private const string EarlierFlow = "earlier-flow";
    private const string LaterFlow = "later-flow";
    private const string WaitingFlow = "waiting-flow";
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly Principal Owner = Principal.LocalOwner;

    private static readonly ParcelType Chore = new()
    {
        Name = "chore",
        Stages = ["todo", Stage, SoftwareTypes.Paused, SoftwareTypes.Closed],
        EntryStages = ["todo", Stage],
        TerminalStage = SoftwareTypes.Closed,
        Resolutions = ["completed"],
        PausedStage = SoftwareTypes.Paused,
        Moves = new Dictionary<string, IReadOnlyList<string>> { ["todo"] = [Stage] },
    };

    public static TheoryData<string?, string?> Bindings => new()
    {
        { EarlierFlow, LaterFlow },
        { EarlierFlow, null },
        { null, LaterFlow },
    };

    [Theory]
    [MemberData(nameof(Bindings))]
    public async Task A_parcel_moved_into_a_stage_starts_the_flow_its_own_type_version_binds_there(string? earlierBinds, string? laterBinds)
    {
        (ParcelType earlier, ParcelType later) = Versions(earlierBinds, laterBinds);
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp);
        using var client = new DaemonClient(temp.Home);
        await Publishing.TypeAsync(daemon, Project, earlier);
        ParcelView underEarlier = await AddAsync(client, "Created under the earlier version", "todo");
        await Publishing.TypeAsync(daemon, Project, later);
        ParcelView underLater = await AddAsync(client, "Created under the later version", "todo");
        Assert.Equal(earlier.Hash, underEarlier.TypeHash);
        Assert.Equal(later.Hash, underLater.TypeHash);

        await MoveAsync(client, underEarlier.Id);
        await MoveAsync(client, underLater.Id);
        await HandledAsync(client);

        Assert.Equal(Started(earlierBinds), await FlowsOfAsync(client, underEarlier.Id));
        Assert.Equal(Started(laterBinds), await FlowsOfAsync(client, underLater.Id));
        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_parcel_created_into_a_stage_whose_creation_is_handled_after_a_later_version_starts_the_flow_its_own_version_binds()
    {
        (ParcelType earlier, ParcelType later) = Versions(EarlierFlow, LaterFlow);
        using var temp = new TemporaryHome();
        await using (RunningDaemon first = await StartAsync(temp))
        {
            await Publishing.TypeAsync(first, Project, earlier);
            await first.StopAsync(None);
        }

        // Both creations are recorded, and the later version published, while no daemon runs, so the loop reads
        // each creation only once the later version is the type's current one.
        Guid underEarlier;
        Guid underLater;
        await using (IDocumentStore store = StoreConfiguration.Open(temp.Home.DatabasePath))
        {
            var parcels = new ParcelService(store, TimeProvider.System);
            underEarlier = (await parcels.AddAsync(Owner, Project, Chore.Name, "Created under the earlier version", Stage, None)).Id;
            var definitions = new DefinitionService(store, TimeProvider.System);
            Definition draft = await definitions.DraftParcelTypeAsync(Owner, DefinitionScope.Project, Project, later, null, None);
            await definitions.PublishAsync(Owner, Project, draft.Id, None);
            underLater = (await parcels.AddAsync(Owner, Project, Chore.Name, "Created under the later version", Stage, None)).Id;
        }

        await using RunningDaemon second = await Daemons.StartAsync(temp.Home, None);
        using var client = new DaemonClient(temp.Home);
        Assert.Equal(EarlierFlow, (await FlowRunDriver.BoundAsync(client, Project, underEarlier)).FlowName);
        Assert.Equal(LaterFlow, (await FlowRunDriver.BoundAsync(client, Project, underLater)).FlowName);
        await second.StopAsync(None);
    }

    [Fact]
    public async Task A_waited_entry_handled_again_after_a_later_version_starts_the_flow_its_own_version_binds()
    {
        (ParcelType earlier, ParcelType later) = Versions(EarlierFlow, LaterFlow);
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp);
        using var client = new DaemonClient(temp.Home);
        IDocumentStore store = daemon.Services.GetRequiredService<IDocumentStore>();
        ParcelService parcels = daemon.Services.GetRequiredService<ParcelService>();
        Parcel blocker = await parcels.AddAsync(Owner, Project, "task", "Blocks both", null, None);

        await Publishing.TypeAsync(daemon, Project, earlier);
        ParcelView underEarlier = await AddAsync(client, "Waits under the earlier version", "todo");
        await parcels.RelateAsync(Owner, Project, underEarlier.Id, RelationKinds.BlockedBy, blocker.Id, null, None);
        await MoveAsync(client, underEarlier.Id);
        await UntilWaitingAsync(store, underEarlier.Id);

        await Publishing.TypeAsync(daemon, Project, later);
        ParcelView underLater = await AddAsync(client, "Waits under the later version", "todo");
        await parcels.RelateAsync(Owner, Project, underLater.Id, RelationKinds.BlockedBy, blocker.Id, null, None);
        await MoveAsync(client, underLater.Id);
        await UntilWaitingAsync(store, underLater.Id);

        await parcels.CloseAsync(Owner, Project, blocker.Id, "completed", "Done", None);

        Assert.Equal(EarlierFlow, (await FlowRunDriver.BoundAsync(client, Project, underEarlier.Id)).FlowName);
        Assert.Equal(LaterFlow, (await FlowRunDriver.BoundAsync(client, Project, underLater.Id)).FlowName);
        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_parcel_migrated_after_its_flow_run_is_stopped_starts_the_flow_its_new_version_binds_when_it_enters_the_stage_again()
    {
        ParcelType earlier = Chore with { FlowBindings = Binding(WaitingFlow) };
        ParcelType later = Chore with { FlowBindings = Binding(LaterFlow), Resolutions = ["completed", "dropped"] };
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp);
        await Publishing.FlowAsync(daemon, Project, Waiting(WaitingFlow));
        using var client = new DaemonClient(temp.Home);
        await Publishing.TypeAsync(daemon, Project, earlier);
        ParcelView migrated = await AddAsync(client, "Migrated", "todo");
        ParcelView kept = await AddAsync(client, "Not migrated", "todo");
        await Publishing.TypeAsync(daemon, Project, later);

        foreach (ParcelView parcel in new[] { migrated, kept })
        {
            await MoveAsync(client, parcel.Id);
            FlowRunView waiting = await FlowRunDriver.BoundAsync(client, Project, parcel.Id);
            Assert.Equal(WaitingFlow, waiting.FlowName);
            await FlowRunDriver.StopAsync(client, Project, waiting.Id, "Taking the parcel onto the later version.");
        }

        ParcelMigrateResult result = await client.PostAsync<ParcelMigrateResult>("/parcels/migrate", new ParcelMigrateRequest(Project, migrated.Id), None);
        Assert.Equal((earlier.Hash, later.Hash), (result.FromTypeHash, result.ToTypeHash));

        // Out to the paused stage and back is how a stopped flow's stage is entered again.
        foreach (ParcelView parcel in new[] { migrated, kept })
        {
            await client.PostAsync<ParcelView>("/parcels/move", new ParcelMoveRequest(Project, parcel.Id, Chore.PausedStage), None);
            await MoveAsync(client, parcel.Id);
        }

        await HandledAsync(client);
        Assert.Equal([LaterFlow, WaitingFlow], (await FlowsOfAsync(client, migrated.Id)).Order(StringComparer.Ordinal));
        Assert.Equal([WaitingFlow, WaitingFlow], await FlowsOfAsync(client, kept.Id));
        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_waiting_entry_on_a_parcel_migrated_while_it_waits_starts_nothing_when_its_blocker_closes_and_no_longer_waits()
    {
        (ParcelType earlier, ParcelType later) = Versions(EarlierFlow, LaterFlow);
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp);
        using var client = new DaemonClient(temp.Home);
        IDocumentStore store = daemon.Services.GetRequiredService<IDocumentStore>();
        ParcelService parcels = daemon.Services.GetRequiredService<ParcelService>();
        Parcel blocker = await parcels.AddAsync(Owner, Project, "task", "Blocks both", null, None);

        await Publishing.TypeAsync(daemon, Project, earlier);
        ParcelView migrated = await AddAsync(client, "Migrated while it waits", "todo");
        ParcelView kept = await AddAsync(client, "Not migrated", "todo");
        foreach (ParcelView parcel in new[] { migrated, kept })
        {
            await parcels.RelateAsync(Owner, Project, parcel.Id, RelationKinds.BlockedBy, blocker.Id, null, None);
            await MoveAsync(client, parcel.Id);
            await UntilWaitingAsync(store, parcel.Id);
        }

        await Publishing.TypeAsync(daemon, Project, later);
        ParcelMigration migration = await parcels.MigrateAsync(Owner, Project, migrated.Id, None);
        Assert.Equal(later.Hash, migration.Parcel.TypeHash);

        await parcels.CloseAsync(Owner, Project, blocker.Id, "completed", "Done", None);
        Assert.Equal(EarlierFlow, (await FlowRunDriver.BoundAsync(client, Project, kept.Id)).FlowName);
        await HandledAsync(client);

        // The entry was made under the version the parcel left, so neither that version's flow nor the new one's starts.
        Assert.Empty(await FlowRunDriver.OfParcelAsync(client, Project, migrated.Id));
        await using (IQuerySession session = store.QuerySession(Project))
        {
            Assert.Null(await session.LoadAsync<WaitingEntries>(migrated.Id, None));
        }

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_held_parcel_that_migrates_has_its_hold_ended()
    {
        (ParcelType earlier, ParcelType later) = Versions(EarlierFlow, LaterFlow);
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp);
        using var client = new DaemonClient(temp.Home);
        IDocumentStore store = daemon.Services.GetRequiredService<IDocumentStore>();
        ParcelService parcels = daemon.Services.GetRequiredService<ParcelService>();
        Parcel blocker = await parcels.AddAsync(Owner, Project, "task", "Abandoned blocker", null, None);
        await parcels.CloseAsync(Owner, Project, blocker.Id, "abandoned", "Dropped", None);

        await Publishing.TypeAsync(daemon, Project, earlier);
        ParcelView held = await AddAsync(client, "Held, then migrated", "todo");
        await parcels.RelateAsync(Owner, Project, held.Id, RelationKinds.BlockedBy, blocker.Id, null, None);
        await MoveAsync(client, held.Id);
        await FlowRunDriver.UntilAsync(async () => await HeldAsync(store, held.Id) is not null, "the parcel is held");

        // The hold names the flow the version the parcel leaves binds, so the migration ends it.
        await Publishing.TypeAsync(daemon, Project, later);
        await parcels.MigrateAsync(Owner, Project, held.Id, None);
        await FlowRunDriver.UntilAsync(async () => await HeldAsync(store, held.Id) is null, "the migrated parcel's hold ends");
        Assert.Empty(await FlowRunDriver.OfParcelAsync(client, Project, held.Id));
        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task An_entry_the_loop_reads_only_after_the_parcel_has_migrated_starts_nothing()
    {
        (ParcelType earlier, ParcelType later) = Versions(EarlierFlow, LaterFlow);
        using var temp = new TemporaryHome();
        Guid migrated;
        Guid kept;
        await using (RunningDaemon first = await StartAsync(temp))
        {
            await Publishing.TypeAsync(first, Project, earlier);
            using var client = new DaemonClient(temp.Home);
            migrated = (await AddAsync(client, "Migrated before its move is read", "todo")).Id;
            kept = (await AddAsync(client, "Not migrated", "todo")).Id;
            await first.StopAsync(None);
        }

        // Both moves, the later version, and the migration are recorded while no daemon runs, so the loop reads each
        // move only once the parcel it moved has migrated, or not.
        await using (IDocumentStore store = StoreConfiguration.Open(temp.Home.DatabasePath))
        {
            var parcels = new ParcelService(store, TimeProvider.System);
            await parcels.MoveAsync(Owner, Project, migrated, Stage, None);
            await parcels.MoveAsync(Owner, Project, kept, Stage, None);
            var definitions = new DefinitionService(store, TimeProvider.System);
            Definition draft = await definitions.DraftParcelTypeAsync(Owner, DefinitionScope.Project, Project, later, null, None);
            await definitions.PublishAsync(Owner, Project, draft.Id, None);
            await parcels.MigrateAsync(Owner, Project, migrated, None);
        }

        await using RunningDaemon second = await Daemons.StartAsync(temp.Home, None);
        using var reader = new DaemonClient(temp.Home);
        Assert.Equal(EarlierFlow, (await FlowRunDriver.BoundAsync(reader, Project, kept)).FlowName);
        await HandledAsync(reader);
        Assert.Empty(await FlowRunDriver.OfParcelAsync(reader, Project, migrated));
        await second.StopAsync(None);
    }

    [Fact]
    public async Task An_entry_whose_type_version_this_node_does_not_hold_starts_nothing_and_warns_naming_the_parcel_type_and_hash()
    {
        (ParcelType earlier, _) = Versions(EarlierFlow, LaterFlow);
        string unknown = $"sha256:{new string('a', 64)}";
        using var temp = new TemporaryHome();
        var logs = new RecordingLogger();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { LoggerProvider = logs }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await Publishing.FlowAsync(daemon, Project, Ending(EarlierFlow));
        await Publishing.TypeAsync(daemon, Project, earlier);
        using var client = new DaemonClient(temp.Home);

        // Creations recorded under a version this node never held, as parcels from a node that imported a newer one would
        // be: one of a type whose earlier version this node holds, and one of a type it holds no version of at all.
        IDocumentStore store = daemon.Services.GetRequiredService<IDocumentStore>();
        Guid newer = await CreatedAsync(store, Chore.Name, unknown);
        Guid unheld = await CreatedAsync(store, "unheld", unknown);

        await HandledAsync(client);

        foreach ((Guid parcel, string type) in new[] { (newer, Chore.Name), (unheld, "unheld") })
        {
            Assert.Empty(await FlowRunDriver.OfParcelAsync(client, Project, parcel));
            Assert.Contains(logs.Entries, entry => entry.Level == LogLevel.Warning
                && entry.Message.Contains(Ids.Short(parcel), StringComparison.Ordinal)
                && entry.Message.Contains($"'{type}'", StringComparison.Ordinal)
                && entry.Message.Contains(unknown, StringComparison.Ordinal));
        }

        await daemon.StopAsync(None);
    }

    /// <summary>Records the creation of a parcel of the type, under the version with the hash, into 'doing'.</summary>
    private static async Task<Guid> CreatedAsync(IDocumentStore store, string type, string typeHash)
    {
        Guid parcel = Guid.CreateVersion7();
        await using IDocumentSession session = store.LightweightSession(Project);
        session.Events.StartStream<Parcel>(
            parcel, new ParcelCreated(parcel, Project, type, typeHash, Stage, "Created under an unknown version", "peer", DateTimeOffset.UtcNow));
        await session.SaveChangesAsync(None);
        return parcel;
    }

    /// <summary>Two versions of the chore type, binding the named flow at 'doing', or none when it is null.</summary>
    private static (ParcelType Earlier, ParcelType Later) Versions(string? earlierBinds, string? laterBinds)
    {
        ParcelType earlier = Chore with { FlowBindings = Binding(earlierBinds) };
        // The later version also lists one more resolution, so the two differ even when they bind the same.
        ParcelType later = Chore with { FlowBindings = Binding(laterBinds), Resolutions = ["completed", "dropped"] };
        return (earlier, later);
    }

    private static IReadOnlyList<FlowBinding> Binding(string? flow) =>
        flow is null
            ? []
            : [new FlowBinding(Stage, flow)];

    private static string[] Started(string? flow) =>
        flow is null
            ? []
            : [flow];

    /// <summary>A flow on the chore type that waits no time and ends.</summary>
    private static Flow Ending(string name) => new()
    {
        Name = name,
        Accepts = [Chore.Name],
        Outcome = "done",
        Budget = 1m,
        SpawnCap = 1,
        Steps =
        [
            new FlowStep
            {
                Name = "wait",
                SystemStep = CoreSystemSteps.Timer,
                Arguments = new Dictionary<string, JsonElement> { [TimerSystemStep.SecondsArgument] = FlowValue.Of(0) },
                Transitions = [new FlowTransition { Field = "verdict", Value = FlowValue.Of("done"), VisitCap = 1, Target = Flow.End }],
            },
        ],
    };

    /// <summary>A flow on the chore type that waits an hour, so its flow run stays live until it is stopped.</summary>
    private static Flow Waiting(string name)
    {
        Flow flow = Ending(name);
        return flow with
        {
            Steps =
            [
                flow.Steps[0] with
                {
                    Arguments = new Dictionary<string, JsonElement> { [TimerSystemStep.SecondsArgument] = FlowValue.Of(3600) },
                },
            ],
        };
    }

    /// <summary>A daemon with the project registered and both flows published.</summary>
    private static async Task<RunningDaemon> StartAsync(TemporaryHome temp)
    {
        RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await Publishing.FlowAsync(daemon, Project, Ending(EarlierFlow));
        await Publishing.FlowAsync(daemon, Project, Ending(LaterFlow));
        return daemon;
    }

    private static Task<ParcelView> AddAsync(DaemonClient client, string title, string stage) =>
        client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, Chore.Name, title, stage), None);

    private static Task<ParcelView> MoveAsync(DaemonClient client, Guid parcel) =>
        client.PostAsync<ParcelView>("/parcels/move", new ParcelMoveRequest(Project, parcel, Stage), None);

    private static async Task<string[]> FlowsOfAsync(DaemonClient client, Guid parcel) =>
        [.. (await FlowRunDriver.OfParcelAsync(client, Project, parcel)).Select(f => f.FlowName)];

    /// <summary>
    /// Waits until the loop has handled every entry recorded so far: it handles entries in order, so once a task moved
    /// into build after them has its flow run, each of them was handled.
    /// </summary>
    private static async Task HandledAsync(DaemonClient client) =>
        await FlowRunDriver.BoundAsync(client, Project, (await FlowRunDriver.TaskAtBuildAsync(client, Project, "Marks the record handled")).Id);

    private static async Task<HeldParcel?> HeldAsync(IDocumentStore store, Guid parcel)
    {
        await using IQuerySession session = store.QuerySession(Project);
        return await session.LoadAsync<HeldParcel>(parcel, None);
    }

    private static Task UntilWaitingAsync(IDocumentStore store, Guid parcel) =>
        FlowRunDriver.UntilAsync(
            async () =>
            {
                await using IQuerySession session = store.QuerySession(Project);
                return await session.LoadAsync<WaitingEntries>(parcel, None) is not null;
            },
            "the entry waits");
}
