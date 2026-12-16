using Coanda.Core;
using Coanda.Core.Definitions;
using Coanda.Core.FlowRuns;
using Coanda.Core.Parcels;
using Coanda.Core.Parcels.Events;
using Coanda.Core.Registry;
using Coanda.Core.Types;
using Coanda.Daemon.Definitions;
using Coanda.Daemon.FlowRuns;
using Coanda.Daemon.Parcels;
using Coanda.Daemon.Store;
using Coanda.Modules.Software;
using Fisher;
using Fisher.Services;
using JasperFx.Events;

namespace Coanda.Tests.Daemon.FlowRuns;

/// <summary>
/// A stage entry's flow run start that loses its save to another write on the parcel's stream reads the parcel again:
/// it starts the flow run unless the parcel has moved or migrated since the entry or now holds another live flow run.
/// Each test lands that write from inside the start's own save, before its version check, with a session listener.
/// </summary>
public sealed class StageEntryStartConcurrencyTests
{
    private const string Project = "alpha";
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly Principal Owner = Principal.LocalOwner;

    /// <summary>A later version of the task type, the shipped one without its owned fields, for a parcel to migrate onto.</summary>
    private static readonly ParcelType LaterTask = SoftwareTypes.UnownedTask;

    [Fact]
    public async Task A_field_set_landing_inside_an_entrys_start_reads_the_parcel_again_and_starts_the_flow_run()
    {
        using var temp = new TemporaryHome();
        var interjection = new Interjection();
        await using IDocumentStore store = await OpenAsync(temp, interjection);
        var parcels = new ParcelService(store, TimeProvider.System);
        var flowRuns = new FlowRunService(store, TimeProvider.System);
        (Guid parcel, long entry) = await EnteredBuildAsync(store, parcels);

        interjection.Arm(1, landed => parcels.SetFieldAsync(Owner, Project, parcel, TaskFields.Objective, FieldValue.OfText($"Set during the start ({landed})."), None));
        FlowRun? started = await flowRuns.StartForEntryAsync(Owner, Project, parcel, "build", entry, None);

        Assert.Equal(1, interjection.Fired);
        Assert.NotNull(started);
        Parcel? shown = await parcels.ShowAsync(Owner, Project, parcel, None);
        Assert.Equal("Set during the start (1).", shown?.ValueOf(TaskFields.Objective)?.Text);
        Assert.Equal(started.Id, shown?.LiveFlowRunId);
        Assert.Equal([started.Id], await FlowRunsOfAsync(store, parcel));
    }

    [Fact]
    public async Task A_move_landing_inside_an_entrys_start_makes_it_start_nothing()
    {
        using var temp = new TemporaryHome();
        var interjection = new Interjection();
        await using IDocumentStore store = await OpenAsync(temp, interjection);
        var parcels = new ParcelService(store, TimeProvider.System);
        var flowRuns = new FlowRunService(store, TimeProvider.System);
        (Guid parcel, long entry) = await EnteredBuildAsync(store, parcels);
        await parcels.SetFieldAsync(Owner, Project, parcel, TaskFields.PullRequest, TaskFields.PullRequestValue, None);

        interjection.Arm(1, _ => parcels.MoveAsync(Owner, Project, parcel, "review", None));
        FlowRun? started = await flowRuns.StartForEntryAsync(Owner, Project, parcel, "build", entry, None);

        Assert.Equal(1, interjection.Fired);
        Assert.Null(started);
        Assert.Empty(await FlowRunsOfAsync(store, parcel));
        // the landed move is the last thing the parcel's stream holds
        Assert.IsType<ParcelMoved>((await EventsOfAsync(store, parcel))[^1].Data);
        Assert.Null((await parcels.ShowAsync(Owner, Project, parcel, None))?.LiveFlowRunId);
    }

    [Fact]
    public async Task A_migration_landing_inside_an_entrys_start_makes_it_start_nothing()
    {
        using var temp = new TemporaryHome();
        var interjection = new Interjection();
        await using IDocumentStore store = await OpenAsync(temp, interjection);
        var parcels = new ParcelService(store, TimeProvider.System);
        var flowRuns = new FlowRunService(store, TimeProvider.System);
        (Guid parcel, long entry) = await EnteredBuildAsync(store, parcels);
        DefinitionService definitions = Definitions(store);
        Definition draft = await definitions.DraftParcelTypeAsync(Owner, DefinitionScope.Project, Project, LaterTask, null, None);
        await definitions.PublishAsync(Owner, Project, draft.Id, None);

        interjection.Arm(1, async _ => Assert.True((await parcels.MigrateAsync(Owner, Project, parcel, None)).Recorded));
        FlowRun? started = await flowRuns.StartForEntryAsync(Owner, Project, parcel, "build", entry, None);

        Assert.Equal(1, interjection.Fired);
        Assert.Null(started);
        Assert.Empty(await FlowRunsOfAsync(store, parcel));
        // the landed migration is the last thing the parcel's stream holds
        Assert.IsType<ParcelMigrated>((await EventsOfAsync(store, parcel))[^1].Data);
        Assert.Equal(LaterTask.Hash, (await parcels.ShowAsync(Owner, Project, parcel, None))?.TypeHash);
    }

    [Fact]
    public async Task Another_start_landing_inside_an_entrys_start_refuses_it_with_the_one_live_flow_run_rule()
    {
        using var temp = new TemporaryHome();
        var interjection = new Interjection();
        await using IDocumentStore store = await OpenAsync(temp, interjection);
        var parcels = new ParcelService(store, TimeProvider.System);
        var flowRuns = new FlowRunService(store, TimeProvider.System);
        (Guid parcel, long entry) = await EnteredBuildAsync(store, parcels);
        FlowRun? landed = null;

        interjection.Arm(1, async _ => landed = await flowRuns.StartAsync(Owner, Project, parcel, "build", None));
        DomainException refused = await Assert.ThrowsAsync<DomainException>(
            () => flowRuns.StartForEntryAsync(Owner, Project, parcel, "build", entry, None));

        Assert.Equal(1, interjection.Fired);
        Assert.NotNull(landed);
        Assert.StartsWith($"A parcel has at most one live flow run; parcel {Ids.Short(parcel)}", refused.Message);
        Assert.Contains($"already has flow run {Ids.Short(landed.Id)}", refused.Message);
        Assert.Equal(landed.Id, (await parcels.ShowAsync(Owner, Project, parcel, None))?.LiveFlowRunId);
        Assert.Equal([landed.Id], await FlowRunsOfAsync(store, parcel));
    }

    [Fact]
    public async Task An_entrys_start_that_a_field_set_overtakes_at_every_save_tries_five_times_and_is_refused()
    {
        using var temp = new TemporaryHome();
        var interjection = new Interjection();
        await using IDocumentStore store = await OpenAsync(temp, interjection);
        var parcels = new ParcelService(store, TimeProvider.System);
        var flowRuns = new FlowRunService(store, TimeProvider.System);
        (Guid parcel, long entry) = await EnteredBuildAsync(store, parcels);

        // armed for more than the bound, so the count of landings is the count of the start's saves
        interjection.Arm(10, landed => parcels.SetFieldAsync(Owner, Project, parcel, TaskFields.Objective, FieldValue.OfText($"Landing {landed}."), None));
        DomainException refused = await Assert.ThrowsAsync<DomainException>(
            () => flowRuns.StartForEntryAsync(Owner, Project, parcel, "build", entry, None));

        Assert.Equal(5, interjection.Fired);
        Assert.Equal(ParcelChanged(parcel), refused.Message);
        Assert.Empty(await FlowRunsOfAsync(store, parcel));
        Assert.Null((await parcels.ShowAsync(Owner, Project, parcel, None))?.LiveFlowRunId);
    }

    [Fact]
    public async Task A_start_for_no_entry_that_a_field_set_overtakes_is_refused_as_before()
    {
        using var temp = new TemporaryHome();
        var interjection = new Interjection();
        await using IDocumentStore store = await OpenAsync(temp, interjection);
        var parcels = new ParcelService(store, TimeProvider.System);
        var flowRuns = new FlowRunService(store, TimeProvider.System);
        (Guid parcel, _) = await EnteredBuildAsync(store, parcels);

        interjection.Arm(10, landed => parcels.SetFieldAsync(Owner, Project, parcel, TaskFields.Objective, FieldValue.OfText($"Landing {landed}."), None));
        DomainException refused = await Assert.ThrowsAsync<DomainException>(
            () => flowRuns.StartAsync(Owner, Project, parcel, "build", None));

        Assert.Equal(1, interjection.Fired);
        Assert.Equal(ParcelChanged(parcel), refused.Message);
        Assert.Empty(await FlowRunsOfAsync(store, parcel));
    }

    private static string ParcelChanged(Guid parcel) =>
        $"A parcel has at most one live flow run; parcel {Ids.Short(parcel)} or its flow run changed while this was being recorded, so nothing was. Read them again and retry.";

    private static DefinitionService Definitions(IDocumentStore store) => new(store, TimeProvider.System, systemSteps: ShippedSystemSteps.Names);

    /// <summary>Opens a seeded store whose every save runs <paramref name="interjection"/> first.</summary>
    private static async Task<IDocumentStore> OpenAsync(TemporaryHome temp, Interjection interjection)
    {
        IDocumentStore store = DocumentStore.For(options =>
        {
            StoreConfiguration.Configure(options, temp.Home.DatabasePath);
            options.Listeners.Add(interjection);
        });
        await Definitions(store).ImportAsync(SoftwareDefinitions.Artifact(SoftwareDefinitions.All), None);
        await RegisteredProjects.AddAsync(store, Project, None);
        return store;
    }

    /// <summary>A briefed task moved into build, and the version of its stream that entry recorded.</summary>
    private static async Task<(Guid Parcel, long Entry)> EnteredBuildAsync(IDocumentStore store, ParcelService parcels)
    {
        Parcel parcel = await parcels.AddAsync(Owner, Project, "task", "Raced at its entry", null, None);
        await parcels.BriefAsync(Owner, Project, parcel.Id, pullRequest: false, cancellationToken: None);
        await parcels.MoveAsync(Owner, Project, parcel.Id, "build", None);
        return (parcel.Id, (await EventsOfAsync(store, parcel.Id))[^1].Version);
    }

    private static async Task<IReadOnlyList<IEvent>> EventsOfAsync(IDocumentStore store, Guid stream)
    {
        await using IQuerySession session = store.QuerySession(Project);
        return await session.Events.FetchStreamAsync(stream, token: None);
    }

    private static async Task<IReadOnlyList<Guid>> FlowRunsOfAsync(IDocumentStore store, Guid parcel)
    {
        IReadOnlyList<FlowRun> flowRuns = await new FlowRunService(store, TimeProvider.System).ListAsync(Owner, Project, parcel, null, null, None);
        return [.. flowRuns.Select(f => f.Id)];
    }

    /// <summary>
    /// Makes an armed write from inside each of the next saves, up to the count it is armed for, before anything that save
    /// holds is written, so the write lands between that operation's read and its version check. The write's own saves,
    /// made inside it, run it no further time.
    /// </summary>
    private sealed class Interjection : IDocumentSessionListener
    {
        private readonly AsyncLocal<bool> writing = new();
        private Func<int, Task>? armed;
        private int remaining;
        private int fired;

        public int Fired => Volatile.Read(ref fired);

        public void Arm(int times, Func<int, Task> write)
        {
            Volatile.Write(ref armed, write);
            Volatile.Write(ref remaining, times);
        }

        public async Task BeforeSaveChangesAsync(IDocumentSession session, CancellationToken token)
        {
            if (writing.Value || Volatile.Read(ref armed) is not { } write || Interlocked.Decrement(ref remaining) < 0)
            {
                return;
            }

            writing.Value = true;
            try
            {
                await write(Interlocked.Increment(ref fired));
            }
            finally
            {
                writing.Value = false;
            }
        }

        public Task AfterCommitAsync(IDocumentSession session, IChangeSet commit, CancellationToken token) => Task.CompletedTask;
    }
}
