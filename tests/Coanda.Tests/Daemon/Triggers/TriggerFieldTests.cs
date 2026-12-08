using System.Text.Json;
using Coanda.Cli;
using Coanda.Core;
using Coanda.Core.Parcels;
using Coanda.Core.Parcels.Events;
using Coanda.Core.Registry;
using Coanda.Core.Triggers;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Parcels;
using Coanda.Daemon.Store;
using Coanda.Tests.Daemon.FlowRuns;
using Fisher;
using JasperFx.Events;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static Coanda.Tests.Daemon.Triggers.TriggerFiring;

namespace Coanda.Tests.Daemon.Triggers;

/// <summary>
/// A trigger whose create-parcel target fills fields of the parcel it creates from fields of the event: the parcel
/// holds them from its creation, on every event a create-parcel trigger fires on, and an event whose values the
/// parcel's type would refuse creates nothing and counts toward no cap. The task type declares the text field
/// <c>objective</c>, the text-list field <c>criteria</c>, the reference field <c>pull-request</c>, and the
/// software module's <c>repos</c>.
/// </summary>
public sealed class TriggerFieldTests
{
    /// <summary><paramref name="trigger"/> with its create-parcel target filling <paramref name="fields"/>, each a task field and the event field filling it.</summary>
    private static TriggerDefinition Filling(TriggerDefinition trigger, params (string Field, string EventField)[] fields) => trigger with
    {
        Target = new TriggerTarget
        {
            CreateParcel = (trigger.Target.CreateParcel ?? throw new InvalidOperationException("The trigger creates no parcel.")) with
            {
                Fields = fields.ToDictionary(f => f.Field, f => f.EventField, StringComparer.Ordinal),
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
    public async Task A_trigger_on_an_external_event_creates_its_parcel_holding_a_text_a_list_and_a_reference_from_the_event()
    {
        using var temp = new TemporaryHome();
        await SeedAsync(temp, async seeded =>
        {
            await TriggerAsync(seeded.Store, Filling(
                Creating("review", "opened", Fields()),
                ("objective", "summary"), ("criteria", "summary"), ("pull-request", "number")));
            await seeded.RecordAsync("opened", Fields(("title", "Review 42"), ("summary", "Look at the parser."), ("number", "42")));
            await MarkAsync(seeded.Store, "Marker");
        });

        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        using var client = new DaemonClient(temp.Home);
        await ParcelTitledAsync(client, "Marker");

        ParcelView view = Assert.Single(await CreatedAsync(client));
        Parcel parcel = await ShowAsync(daemon, view.Id);
        Assert.Equal("Review 42", parcel.Title);
        Assert.Equal(FieldValue.OfText("Look at the parser."), parcel.ValueOf("objective"));
        Assert.Equal(["Look at the parser."], parcel.ValueOf("criteria")?.Items);
        Assert.Equal(new FieldReference("42", null), parcel.ValueOf("pull-request")?.Reference);
        Assert.Equal(3, parcel.Fields.Count);
        Assert.Single(await FlowRunDriver.OfParcelAsync(client, Project, view.Id));
        await daemon.StopAsync(None);

        // The values follow the creation directly on the parcel's stream, as the one save that creates it appends them.
        await using IDocumentStore store = StoreConfiguration.Open(temp.Home.DatabasePath);
        IReadOnlyList<object> stream = await StreamAsync(store, view.Id);
        Assert.IsType<ParcelCreated>(stream[0]);
        Assert.Equal(
            ["criteria", "objective", "pull-request"],
            stream.Skip(1).Take(3).Select(e => Assert.IsType<ParcelFieldSet>(e).Field));
    }

    [Fact]
    public async Task A_trigger_on_a_flow_run_end_creates_its_derived_parcel_holding_a_value_from_the_end()
    {
        using var temp = new TemporaryHome();
        Guid parcelId = Guid.Empty;
        Guid ended = Guid.Empty;
        await SeedAsync(temp, async seeded =>
        {
            await TriggerAsync(seeded.Store, Filling(OnEnd("evaluate", "source"), ("objective", "outcome")));
            parcelId = await TaskAsync(seeded.Store, "Ended with an outcome");
            ended = await seeded.EndedAsync(parcelId, Source);
            await MarkAsync(seeded.Store, "Marker");
        });

        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        using var client = new DaemonClient(temp.Home);
        await ParcelTitledAsync(client, "Marker");

        ParcelView view = Assert.Single(await CreatedAsync(client, parcelId));
        Parcel created = await ShowAsync(daemon, view.Id);
        Assert.Equal("Ended with an outcome", created.Title);
        Assert.Equal([new ParcelRelation(RelationKinds.DerivedFrom, parcelId, ended)], created.Relations);
        Assert.Equal(FieldValue.OfText(Source.Outcome), created.ValueOf("objective"));
        await daemon.StopAsync(None);

        await using IDocumentStore store = StoreConfiguration.Open(temp.Home.DatabasePath);
        IReadOnlyList<object> stream = await StreamAsync(store, view.Id);
        Assert.IsType<ParcelCreated>(stream[0]);
        Assert.IsType<ParcelRelationRecorded>(stream[1]);
        Assert.Equal("objective", Assert.IsType<ParcelFieldSet>(stream[2]).Field);
    }

    [Fact]
    public async Task A_trigger_on_attention_creates_its_derived_parcel_holding_a_value_from_the_pause()
    {
        using var temp = new TemporaryHome();
        Guid parcelId = Guid.Empty;
        await SeedAsync(temp, async seeded =>
        {
            await TriggerAsync(seeded.Store, Filling(
                Creating("noticed", TriggerEvent.AttentionKind, Fields(("flow", "source"))),
                ("objective", "step")));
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
        Assert.Equal(FieldValue.OfText(Source.Steps[0].Name), created.ValueOf("objective"));
        Assert.Equal(parcelId, Assert.Single(created.Relations).RelatedParcelId);
        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task An_event_whose_values_the_type_refuses_creates_nothing_counts_toward_no_cap_and_the_refusal_names_the_trigger_the_field_and_why()
    {
        using var temp = new TemporaryHome();
        await SeedAsync(temp, async seeded =>
        {
            // One parcel an hour, so a refused event that counted would leave the last event over the cap.
            await TriggerAsync(seeded.Store, Filling(
                Creating("capped", "opened", Fields()) with { HourlyCap = 1 },
                ("objective", "summary"), ("criteria", "criterion"), ("pull-request", "number")));
            Dictionary<string, string> valueless = JsonSerializer.Deserialize<Dictionary<string, string>>("""{"summary":null}""")
                ?? throw new InvalidOperationException("No fields.");
            (string Summary, string Criterion, string Number)[] refused =
            [
                (" \t", "c", "1"),
                ("", "c", "1"),
                (new string('s', ParcelCaps.TextLength + 1), "c", "1"),
                ("s", new string('c', ParcelCaps.ItemLength + 1), "1"),
                ("s", "c", new string('9', ParcelCaps.ReferenceIdLength + 1)),
            ];
            await seeded.RecordAsync("opened", Fields(("title", "Missing its summary"), ("criterion", "c"), ("number", "1")));
            await seeded.RecordAsync("opened", new Dictionary<string, string>(valueless, StringComparer.Ordinal) { ["title"] = "Valueless", ["criterion"] = "c", ["number"] = "1" });
            foreach ((string summary, string criterion, string number) in refused)
            {
                await seeded.RecordAsync("opened", Fields(("title", "Refused"), ("summary", summary), ("criterion", criterion), ("number", number)));
            }

            await seeded.RecordAsync("opened", Fields(("title", "Accepted"), ("summary", "s"), ("criterion", "c"), ("number", "7")));
            await MarkAsync(seeded.Store, "Marker");
        });

        var logs = new RecordingLogger();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { LoggerProvider = logs }, None);
        using var client = new DaemonClient(temp.Home);
        await ParcelTitledAsync(client, "Marker");

        ParcelView accepted = Assert.Single(await CreatedAsync(client));
        Assert.Equal("Accepted", accepted.Title);
        Assert.Equal(new FieldReference("7", null), (await ShowAsync(daemon, accepted.Id)).ValueOf("pull-request")?.Reference);
        string[] reasons =
        [
            "It fills the field 'objective' of its parcel from the event field 'summary', which external event",
            "The value given for field 'objective' is empty",
            $"Field 'objective' takes a text value of at most {ParcelCaps.TextLength} characters",
            $"Field 'criteria' takes list items of at most {ParcelCaps.ItemLength} characters",
            $"Field 'pull-request' takes a reference id of at most {ParcelCaps.ReferenceIdLength} characters",
        ];
        foreach (string reason in reasons)
        {
            Assert.Contains(logs.Entries, entry => entry.Level == LogLevel.Warning
                && entry.Message.Contains("trigger:project:alpha/capped", StringComparison.Ordinal)
                && entry.Message.Contains(reason, StringComparison.Ordinal));
        }

        // Three events refused as empty: the blank, the empty, and the one with no value.
        Assert.Equal(3, logs.Entries.Count(entry => entry.Level == LogLevel.Warning
            && entry.Message.Contains("trigger:project:alpha/capped", StringComparison.Ordinal)
            && entry.Message.Contains("The value given for field 'objective' is empty", StringComparison.Ordinal)));
        Assert.DoesNotContain(logs.Entries, entry => entry.Message.Contains("hourly cap", StringComparison.Ordinal));
        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task An_event_carrying_its_title_field_with_no_value_is_refused_and_creates_nothing()
    {
        using var temp = new TemporaryHome();
        await SeedAsync(temp, async seeded =>
        {
            await TriggerAsync(seeded.Store, Creating("titled", "opened", Fields()));
            Dictionary<string, string> valueless = JsonSerializer.Deserialize<Dictionary<string, string>>("""{"title":null}""")
                ?? throw new InvalidOperationException("No fields.");
            await seeded.RecordAsync("opened", valueless);
            await seeded.RecordAsync("opened", Fields(("title", "Accepted")));
            await MarkAsync(seeded.Store, "Marker");
        });

        var logs = new RecordingLogger();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { LoggerProvider = logs }, None);
        using var client = new DaemonClient(temp.Home);
        await ParcelTitledAsync(client, "Marker");

        ParcelView accepted = Assert.Single(await CreatedAsync(client));
        Assert.Equal("Accepted", accepted.Title);
        Assert.Single(logs.Entries, entry => entry.Level == LogLevel.Warning
            && entry.Message.Contains("trigger:project:alpha/titled", StringComparison.Ordinal)
            && entry.Message.Contains("was refused", StringComparison.Ordinal)
            && entry.Message.Contains("It titles its parcel with the field 'title', which external event", StringComparison.Ordinal)
            && entry.Message.Contains("carries with no value, so no parcel was created.", StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Entries, entry => entry.Level >= LogLevel.Error
            && entry.Message.Contains("trigger:project:alpha/titled", StringComparison.Ordinal));
        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_field_the_type_does_not_declare_as_spelled_or_a_module_owns_creates_nothing_and_the_refusal_says_so()
    {
        using var temp = new TemporaryHome();
        await SeedAsync(temp, async seeded =>
        {
            await TriggerAsync(seeded.Store, Filling(Creating("undeclared", "undeclared", Fields()), ("severity", "summary")));
            await TriggerAsync(seeded.Store, Filling(Creating("cased", "cased", Fields()), ("Objective", "summary")));
            await TriggerAsync(seeded.Store, Filling(Creating("owned", "owned", Fields()), ("repos", "summary")));
            foreach (string kind in new[] { "undeclared", "cased", "owned" })
            {
                await seeded.RecordAsync(kind, Fields(("title", $"Refused by {kind}"), ("summary", "coanda")));
            }

            await MarkAsync(seeded.Store, "Marker");
        });

        var logs = new RecordingLogger();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { LoggerProvider = logs }, None);
        using var client = new DaemonClient(temp.Home);
        await ParcelTitledAsync(client, "Marker");

        Assert.Empty(await CreatedAsync(client));
        (string Trigger, string Reason)[] refusals =
        [
            ("trigger:project:alpha/undeclared", "It fills the field 'severity' of its parcel, which parcel type 'task' does not declare"),
            ("trigger:project:alpha/cased", "It fills the field 'Objective' of its parcel, which parcel type 'task' does not declare"),
            ("trigger:project:alpha/owned", "Field 'repos' of a 'task' is owned by module 'software'"),
        ];
        foreach ((string trigger, string reason) in refusals)
        {
            Assert.Contains(logs.Entries, entry => entry.Level == LogLevel.Warning
                && entry.Message.Contains(trigger, StringComparison.Ordinal)
                && entry.Message.Contains(reason, StringComparison.Ordinal));
        }

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task An_event_handled_again_after_its_parcel_was_created_records_no_value_on_the_parcel_it_finds()
    {
        using var temp = new TemporaryHome();
        Guid created = Guid.Empty;
        await SeedAsync(temp, async seeded =>
        {
            await TriggerAsync(seeded.Store, Filling(Creating("opened", "opened", Fields()), ("objective", "summary")));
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
