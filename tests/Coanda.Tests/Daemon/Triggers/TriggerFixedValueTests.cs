using Coanda.Cli;
using Coanda.Core.Definitions;
using Coanda.Core.Flows;
using Coanda.Core.Parcels;
using Coanda.Core.Parcels.Events;
using Coanda.Core.Registry;
using Coanda.Core.Triggers;
using Coanda.Core.Types;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Definitions;
using Coanda.Daemon.Parcels;
using Coanda.Daemon.Store;
using Coanda.Tests.Daemon.FlowRuns;
using Fisher;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static Coanda.Tests.Daemon.Triggers.TriggerFiring;

namespace Coanda.Tests.Daemon.Triggers;

/// <summary>
/// A trigger whose create-parcel target gives fields of the parcel it creates fixed values written in its definition: the
/// parcel holds them from its creation, beside the values it fills from the event, on every event a create-parcel trigger
/// fires on, and a fixed value the parcel's type would refuse creates nothing and counts toward no cap. The task type
/// declares the text field <c>objective</c>, the text-list field <c>criteria</c>, the reference field
/// <c>pull-request</c>, and the software module's <c>repos</c>.
/// </summary>
public sealed class TriggerFixedValueTests
{
    /// <summary>A type declaring two text fields, one a trigger on a flow run's end fills from the event and one it gives a fixed value.</summary>
    private static readonly ParcelType Evaluation = SoftwareTypes.UnownedTask with
    {
        Name = "evaluation",
        FlowBindings = [],
        Fields =
        [
            new FieldDeclaration { Name = TriggerEvent.FlowRunField, Kind = FieldKinds.Text },
            new FieldDeclaration { Name = "step", Kind = FieldKinds.Text },
        ],
    };

    /// <summary>A flow on an evaluation that pauses for a person at once.</summary>
    private static readonly Flow Judge = Waiting("judge", "approved") with { Accepts = [Evaluation.Name] };

    /// <summary>
    /// <paramref name="trigger"/> with its create-parcel target filling <paramref name="fields"/> from the event, each a
    /// parcel field and the event field filling it, and giving <paramref name="fixedValues"/>, each a parcel field and its value.
    /// </summary>
    private static TriggerDefinition Fixing(
        TriggerDefinition trigger, (string Field, string EventField)[] fields, params (string Field, string Value)[] fixedValues) => trigger with
        {
            Target = new TriggerTarget
            {
                CreateParcel = (trigger.Target.CreateParcel ?? throw new InvalidOperationException("The trigger creates no parcel.")) with
                {
                    Fields = fields.ToDictionary(f => f.Field, f => f.EventField, StringComparer.Ordinal),
                    FixedValues = fixedValues.ToDictionary(f => f.Field, f => f.Value, StringComparer.Ordinal),
                },
            },
        };

    private static async Task<Parcel> ShowAsync(RunningDaemon daemon, Guid parcelId) =>
        await daemon.Services.GetRequiredService<ParcelService>().ShowAsync(Principal.LocalOwner, Project, parcelId, None)
            ?? throw new InvalidOperationException("No parcel.");

    /// <summary>The events of the parcel's stream, in order.</summary>
    private static async Task<IReadOnlyList<object>> StreamAsync(IDocumentStore store, Guid parcelId)
    {
        await using IQuerySession session = store.QuerySession(Project);
        return [.. (await session.Events.FetchStreamAsync(parcelId, token: None)).Select(e => e.Data)];
    }

    [Fact]
    public async Task A_trigger_on_an_external_event_creates_its_parcel_holding_fixed_values_of_each_kind_beside_a_value_from_the_event()
    {
        using var temp = new TemporaryHome();
        await SeedAsync(temp, async seeded =>
        {
            await TriggerAsync(seeded.Store, Fixing(
                Creating("review", "opened", Fields()),
                [("objective", "summary")],
                ("criteria", "Reviewed by a person, one item"), ("pull-request", "42")));
            await seeded.RecordAsync("opened", Fields(("title", "Review 42"), ("summary", "Look at the parser.")));
            await MarkAsync(seeded.Store, "Marker");
        });

        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        using var client = new DaemonClient(temp.Home);
        await ParcelTitledAsync(client, "Marker");

        ParcelView view = Assert.Single(await CreatedAsync(client));
        Parcel parcel = await ShowAsync(daemon, view.Id);
        Assert.Equal("Review 42", parcel.Title);
        Assert.Equal(FieldValue.OfText("Look at the parser."), parcel.ValueOf("objective"));
        Assert.Equal(["Reviewed by a person, one item"], parcel.ValueOf("criteria")?.Items);
        Assert.Equal(new FieldReference("42", null), parcel.ValueOf("pull-request")?.Reference);
        Assert.Equal(3, parcel.Fields.Count);
        Assert.Single(await FlowRunDriver.OfParcelAsync(client, Project, view.Id));
        await daemon.StopAsync(None);

        // The fixed values and the event's value follow the creation directly on the parcel's stream, in the one creating save.
        await using IDocumentStore store = StoreConfiguration.Open(temp.Home.DatabasePath);
        IReadOnlyList<object> stream = await StreamAsync(store, view.Id);
        Assert.IsType<ParcelCreated>(stream[0]);
        Assert.Equal(
            ["criteria", "objective", "pull-request"],
            stream.Skip(1).Take(3).Select(e => Assert.IsType<ParcelFieldSet>(e).Field));
    }

    [Fact]
    public async Task A_trigger_on_a_flow_run_end_creates_its_derived_parcel_holding_the_ended_flow_run_and_a_fixed_step()
    {
        using var temp = new TemporaryHome();
        Guid parcelId = Guid.Empty;
        Guid ended = Guid.Empty;
        await SeedAsync(temp, async seeded =>
        {
            DefinitionService definitions = DefinitionsOf(seeded.Store);
            Definition draft = await definitions.DraftAsync(
                Principal.LocalOwner, DefinitionKind.ParcelType, DefinitionScope.Project, Project, Evaluation.Name,
                ParcelType.CanonicalJson(Evaluation), Evaluation.Hash, null, None);
            await definitions.PublishAsync(Principal.LocalOwner, Project, draft.Id, None);
            await FlowAsync(seeded.Store, Judge);
            await TriggerAsync(seeded.Store, Fixing(
                OnEnd("evaluate", Source.Name, flow: Judge.Name, type: Evaluation.Name),
                [(TriggerEvent.FlowRunField, TriggerEvent.FlowRunField)],
                ("step", "approve")));
            parcelId = await TaskAsync(seeded.Store, "Ended for an evaluation");
            ended = await seeded.EndedAsync(parcelId, Source);
            await MarkAsync(seeded.Store, "Marker");
        });

        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        using var client = new DaemonClient(temp.Home);
        await ParcelTitledAsync(client, "Marker");

        ParcelView view = Assert.Single(await CreatedAsync(client, parcelId));
        Parcel created = await ShowAsync(daemon, view.Id);
        Assert.Equal(Evaluation.Name, created.TypeName);
        Assert.Equal("Ended for an evaluation", created.Title);
        Assert.Equal(FieldValue.OfText(TriggerEvent.FlowRunId(ended)), created.ValueOf(TriggerEvent.FlowRunField));
        Assert.Equal(FieldValue.OfText("approve"), created.ValueOf("step"));
        Assert.Equal([new ParcelRelation(RelationKinds.DerivedFrom, parcelId, ended)], created.Relations);
        Assert.Single(await FlowRunDriver.OfParcelAsync(client, Project, view.Id));
        await daemon.StopAsync(None);

        await using IDocumentStore store = StoreConfiguration.Open(temp.Home.DatabasePath);
        IReadOnlyList<object> stream = await StreamAsync(store, view.Id);
        Assert.IsType<ParcelCreated>(stream[0]);
        Assert.IsType<ParcelRelationRecorded>(stream[1]);
        Assert.Equal(
            [TriggerEvent.FlowRunField, "step"],
            stream.Skip(2).Take(2).Select(e => Assert.IsType<ParcelFieldSet>(e).Field));
    }

    [Fact]
    public async Task A_trigger_on_attention_creates_its_derived_parcel_holding_a_fixed_value()
    {
        using var temp = new TemporaryHome();
        Guid parcelId = Guid.Empty;
        await SeedAsync(temp, async seeded =>
        {
            await TriggerAsync(seeded.Store, Fixing(
                Creating("noticed", TriggerEvent.AttentionKind, Fields(("flow", "source"))),
                [],
                ("objective", "Look at why it paused.")));
            parcelId = await TaskAsync(seeded.Store, "Paused for a look");
            Guid flowRunId = (await seeded.FlowRuns.StartAsync(Principal.LocalOwner, Project, parcelId, Source.Name, None)).Id;
            await seeded.FlowRuns.PauseAsync(Principal.LocalOwner, Project, flowRunId, "Needs a look.", "Resume it once looked at.", None);
            await MarkAsync(seeded.Store, "Marker");
        });

        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        using var client = new DaemonClient(temp.Home);
        await ParcelTitledAsync(client, "Marker");

        ParcelView view = Assert.Single(await CreatedAsync(client, parcelId));
        Parcel created = await ShowAsync(daemon, view.Id);
        Assert.Equal(FieldValue.OfText("Look at why it paused."), created.ValueOf("objective"));
        Assert.Equal(parcelId, Assert.Single(created.Relations).RelatedParcelId);
        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_fixed_value_the_type_refuses_creates_nothing_counts_toward_no_cap_and_the_refusal_names_the_trigger_the_field_and_why()
    {
        (string Trigger, (string Field, string Value) Fixed, string Reason)[] refusals =
        [
            ("undeclared", ("severity", "high"), "It gives the field 'severity' of its parcel a fixed value, and parcel type 'task' does not declare that field"),
            ("cased", ("Objective", "o"), "It gives the field 'Objective' of its parcel a fixed value, and parcel type 'task' does not declare that field"),
            ("owned", ("repos", "coanda"), "Field 'repos' of a 'task' is owned by module 'software'"),
            ("long-text", ("objective", new string('o', ParcelCaps.TextLength + 1)), $"Field 'objective' takes a text value of at most {ParcelCaps.TextLength} characters"),
            ("long-item", ("criteria", new string('c', ParcelCaps.ItemLength + 1)), $"Field 'criteria' takes list items of at most {ParcelCaps.ItemLength} characters"),
            ("long-reference", ("pull-request", new string('9', ParcelCaps.ReferenceIdLength + 1)), $"Field 'pull-request' takes a reference id of at most {ParcelCaps.ReferenceIdLength} characters"),
        ];
        using var temp = new TemporaryHome();
        await SeedAsync(temp, async seeded =>
        {
            foreach ((string trigger, (string field, string value), _) in refusals)
            {
                // One parcel an hour, so a refused event that counted would leave the second event over the cap.
                await TriggerAsync(seeded.Store, Fixing(Creating(trigger, trigger, Fields()) with { HourlyCap = 1 }, [], (field, value)));
                await seeded.RecordAsync(trigger, Fields(("title", $"First refused by {trigger}")));
                await seeded.RecordAsync(trigger, Fields(("title", $"Second refused by {trigger}")));
            }

            await MarkAsync(seeded.Store, "Marker");
        });

        var logs = new RecordingLogger();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { LoggerProvider = logs }, None);
        using var client = new DaemonClient(temp.Home);
        await ParcelTitledAsync(client, "Marker");

        Assert.Empty(await CreatedAsync(client));
        foreach ((string trigger, _, string reason) in refusals)
        {
            Assert.Equal(2, logs.Entries.Count(entry => entry.Level == LogLevel.Warning
                && entry.Message.Contains($"trigger:project:alpha/{trigger} ", StringComparison.Ordinal)
                && entry.Message.Contains(reason, StringComparison.Ordinal)));
        }

        Assert.DoesNotContain(logs.Entries, entry => entry.Message.Contains("hourly cap", StringComparison.Ordinal));
        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task An_event_handled_again_after_its_parcel_was_created_records_no_fixed_value_on_the_parcel_it_finds()
    {
        using var temp = new TemporaryHome();
        Guid created = Guid.Empty;
        await SeedAsync(temp, async seeded =>
        {
            await TriggerAsync(seeded.Store, Fixing(Creating("opened", "opened", Fields()), [("criteria", "summary")], ("objective", "Fixed late")));
            Guid eventId = (await seeded.RecordAsync("opened", Fields(("title", "Stopped before its start"), ("summary", "Filled late")))).Id;

            // What a stop between the creation and the start leaves: this node's parcel for the event, with no flow run.
            string origin = $"trigger:project:alpha/opened:event:{eventId}";
            created = (await seeded.Parcels.AddAsync(new Principal(origin, Role.Member), Project, "task", "Stopped before its start", null, origin, None)).Id;
            await MarkAsync(seeded.Store, "Marker");
        });

        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        using var client = new DaemonClient(temp.Home);
        await ParcelTitledAsync(client, "Marker");

        Assert.Equal([created], (await CreatedAsync(client)).Select(p => p.Id));
        Assert.Single(await FlowRunDriver.OfParcelAsync(client, Project, created));
        Assert.Empty((await ShowAsync(daemon, created)).Fields);
        await daemon.StopAsync(None);
    }
}
