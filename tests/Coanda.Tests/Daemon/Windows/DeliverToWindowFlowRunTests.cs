using System.Text.Json;
using Coanda.Cli;
using Coanda.Core;
using Coanda.Core.Flows;
using Coanda.Core.Registry;
using Coanda.Core.Triggers;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Executors;
using Coanda.Daemon.SystemSteps;
using Coanda.Modules.Software;
using Coanda.Tests.Daemon.FlowRuns;
using Coanda.Tests.Daemon.Triggers;

namespace Coanda.Tests.Daemon.Windows;

/// <summary>
/// The software module's courier, with the daemon on the test executor (<see cref="WindowExecutor"/>) and the window
/// attached and shown through the loopback API: a pause for a person creates a window delivery and starts the courier flow
/// on it with nobody running a command, the courier's deliver-to-window step sends the project's undelivered attention, and
/// each of its verdicts ends the flow run and closes the delivery with the verdict as its resolution. Attaching sends
/// nothing, a pause the trigger's hourly cap drops rides the next delivery, and the window survives a restart without
/// anything being sent twice.
/// </summary>
public sealed class DeliverToWindowFlowRunTests
{
    private const string Alpha = TriggerFiring.Project;
    private const string Beta = "beta";
    private static readonly string Address = Path.Combine(Path.GetTempPath(), "cc-socks", "courier-window.sock");
    private const string Token = "courier-token-71d0";
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>The software module with its shipped triggers, the courier among them, which the default a test daemon hosts leaves out.</summary>
    private static readonly SoftwareHosting Courier = new() { ModulePath = SoftwareModules.WithoutRefineBinding };

    /// <summary>A flow whose one step waits for a person, so each flow run of it pauses for a person at once.</summary>
    private static readonly Flow Asking = new()
    {
        Name = "ask",
        Accepts = ["task"],
        Outcome = "answered",
        Budget = 1m,
        SpawnCap = 1,
        Steps =
        [
            new FlowStep
            {
                Name = "ask",
                SystemStep = CoreSystemSteps.WaitForHuman,
                Arguments = new Dictionary<string, JsonElement> { ["lever"] = FlowValue.Of("Resume to go on.") },
                Transitions = [new FlowTransition { Field = "verdict", Value = FlowValue.Of("done"), VisitCap = 1, Target = Flow.End }],
            },
        ],
    };

    [Fact]
    public async Task A_pause_reaches_the_attached_window_with_no_command_each_verdict_ends_its_flow_run_and_closes_its_delivery_and_no_answer_carries_the_inbox()
    {
        using var temp = new TemporaryHome();
        var executor = new WindowExecutor();
        Guid beforeWindow;
        Guid firstAsked;
        await using (RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, Courier, None))
        {
            using var client = new DaemonClient(temp.Home);
            foreach (string project in new[] { Alpha, Beta })
            {
                await RegisteredProjects.AddAsync(daemon, project, None);
                await Publishing.FlowAsync(daemon, project, Asking);
            }

            // A pause with no window attached ends its courier flow run with no-window, and its entry stays undelivered.
            beforeWindow = await AskedAsync(client, Alpha, "Before the window");
            await DeliveredAsync(client, Alpha, "Before the window", DeliverToWindowSystemStep.NoWindowVerdict);
            JsonElement shown = await client.GetAsync<JsonElement>(WindowEndpoints.ShowPathOf(Alpha), None);
            Assert.False(shown.GetProperty("attached").GetBoolean());

            JsonElement attached = await client.PostAsync<JsonElement>(WindowEndpoints.AttachPath, new WindowAttachRequest(Alpha, Address, Token), None);
            AssertCarriesNoInbox(attached.GetRawText());
            Assert.Equal(Alpha, attached.GetProperty("project").GetString());
            Assert.Equal(JsonValueKind.Null, attached.GetProperty("replacedAttachedAt").ValueKind);
            Assert.Empty(executor.Sends);

            // Beta has no window, so its pause ends there with no-window and is never sent to alpha's window.
            Guid inBeta = await AskedAsync(client, Beta, "Asked in beta");
            await DeliveredAsync(client, Beta, "Asked in beta", DeliverToWindowSystemStep.NoWindowVerdict);

            // The next pause in alpha delivers its own entry and the one recorded before the window was attached, in one send.
            firstAsked = await AskedAsync(client, Alpha, "First asked");
            JsonElement delivered = await DeliveredAsync(client, Alpha, "First asked", DeliverToWindowSystemStep.DeliveredVerdict);
            Assert.Equal(2, delivered.GetProperty(DeliverToWindowSystemStep.EntriesMember).GetInt32());
            string message = Assert.Single(executor.Sends).Message;
            Assert.Contains(beforeWindow.ToString(), message, StringComparison.Ordinal);
            Assert.Contains(firstAsked.ToString(), message, StringComparison.Ordinal);
            Assert.DoesNotContain(inBeta.ToString(), message, StringComparison.Ordinal);
            shown = await client.GetAsync<JsonElement>(WindowEndpoints.ShowPathOf(Alpha), None);
            Assert.Equal(JsonValueKind.String, shown.GetProperty("lastDeliveredAt").ValueKind);

            Assert.Equal(DeliverToWindowSystemStep.NothingUndeliveredVerdict, Verdict(await CourierAsync(client)));

            executor.Failure = new InvalidOperationException($"Nothing listens at the inbox at {Address} ({Token}), so nothing was sent.");
            await AskedAsync(client, Alpha, "Second asked");
            JsonElement failed = await DeliveredAsync(client, Alpha, "Second asked", SystemStepAnswer.FailedVerdict);
            AssertCarriesNoInbox(failed.GetRawText());

            shown = await client.GetAsync<JsonElement>(WindowEndpoints.ShowPathOf(Alpha), None);
            AssertCarriesNoInbox(shown.GetRawText());
            Assert.True(shown.GetProperty("attached").GetBoolean());
            Assert.Contains("(the window's inbox)", shown.GetProperty("lastFailure").GetString(), StringComparison.Ordinal);

            await daemon.StopAsync(None);
        }

        Assert.All(StoredText.OutsideNodeTenant(temp.Home.DatabasePath), AssertCarriesNoInbox);

        // After a restart the window is still attached, and only the entry never delivered is sent.
        var restarted = new WindowExecutor();
        await using (RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = restarted }, Courier, None))
        {
            using var client = new DaemonClient(temp.Home);
            JsonElement shown = await client.GetAsync<JsonElement>(WindowEndpoints.ShowPathOf(Alpha), None);
            Assert.True(shown.GetProperty("attached").GetBoolean());

            JsonElement delivered = await CourierAsync(client);
            Assert.Equal(1, delivered.GetProperty(DeliverToWindowSystemStep.EntriesMember).GetInt32());
            string message = Assert.Single(restarted.Sends).Message;
            Assert.Contains(Fences.Inline("Second asked"), message, StringComparison.Ordinal);
            Assert.DoesNotContain(beforeWindow.ToString(), message, StringComparison.Ordinal);
            Assert.DoesNotContain(firstAsked.ToString(), message, StringComparison.Ordinal);
            await daemon.StopAsync(None);
        }
    }

    [Fact]
    public async Task A_pause_past_the_couriers_hourly_cap_creates_no_delivery_and_its_entry_rides_the_next_delivery()
    {
        using var temp = new TemporaryHome();
        TriggerDefinition courier = SoftwareDefinitions.CourierOnAttention;
        int cap = courier.HourlyCap ?? throw new InvalidOperationException("The courier carries no hourly cap.");
        Guid overCap = Guid.Empty;
        await TriggerFiring.SeedAsync(temp, async seeded =>
        {
            // The deliveries the courier created in the hour before the pause, as the cap counts them.
            for (int counted = 0; counted < cap; counted++)
            {
                string origin = TriggerKey.ForPause($"trigger:module:{SoftwareSteps.Module}/{courier.Name}", Ids.New());
                await seeded.Parcels.AddAsync(new Principal(origin, Role.Member), Alpha, SoftwareTypes.WindowDelivery.Name, "Counted", null, origin, None);
            }

            await TriggerFiring.FlowAsync(seeded.Store, Asking);
            Guid parcelId = await TriggerFiring.TaskAsync(seeded.Store, "Over the cap");
            overCap = (await seeded.FlowRuns.StartAsync(Principal.LocalOwner, Alpha, parcelId, Asking.Name, None)).Id;
            await seeded.FlowRuns.PauseAsync(Principal.LocalOwner, Alpha, overCap, "Needs a look.", "Resume it once looked at.", None);
            await TriggerFiring.MarkAsync(seeded.Store, "Marker");
        });

        var executor = new WindowExecutor();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, Courier, None);
        using var client = new DaemonClient(temp.Home);
        await TriggerFiring.ParcelTitledAsync(client, "Marker");

        List<ParcelView> deliveries = [.. (await client.GetAsync<List<ParcelView>>($"/parcels?project={Alpha}", None)).Where(p => p.Type == SoftwareTypes.WindowDelivery.Name)];
        Assert.Equal(cap, deliveries.Count);
        Assert.All(deliveries, d => Assert.Equal("Counted", d.Title));
        foreach (ParcelView delivery in deliveries)
        {
            Assert.Empty(await FlowRunDriver.OfParcelAsync(client, Alpha, delivery.Id));
        }

        await client.PostAsync<JsonElement>(WindowEndpoints.AttachPath, new WindowAttachRequest(Alpha, Address, Token), None);
        JsonElement delivered = await CourierAsync(client);
        Assert.Equal(DeliverToWindowSystemStep.DeliveredVerdict, Verdict(delivered));
        Assert.Contains(overCap.ToString(), Assert.Single(executor.Sends).Message, StringComparison.Ordinal);
        await daemon.StopAsync(None);
    }

    /// <summary>
    /// Waits for the window delivery the courier created for the pause of the parcel titled <paramref name="title"/> to
    /// close with <paramref name="verdict"/> as its resolution, asserts that its one flow run, the courier's, ended with the
    /// verdict as its outcome, and answers the result its step recorded.
    /// </summary>
    private static async Task<JsonElement> DeliveredAsync(DaemonClient client, string project, string title, string verdict)
    {
        ParcelView? closed = null;
        await FlowRunDriver.UntilAsync(
            async () =>
            {
                closed = (await client.GetAsync<List<ParcelView>>($"/parcels?project={project}", None))
                    .SingleOrDefault(p => p.Type == SoftwareTypes.WindowDelivery.Name && p.Title == title && p.Resolution is not null);
                return closed is not null;
            },
            $"the window delivery for '{title}' closes");
        ParcelView delivery = closed ?? throw new InvalidOperationException("Unreachable: the wait returned without a delivery.");
        Assert.Equal(verdict, delivery.Resolution);
        FlowRunView ran = Assert.Single(await FlowRunDriver.OfParcelAsync(client, project, delivery.Id));
        Assert.Equal((SoftwareFlows.Courier.Name, "ended", verdict), (ran.FlowName, ran.Status, ran.Outcome));
        JsonElement result = ran.Steps[^1].Result ?? throw new InvalidOperationException("The deliver step recorded no result.");
        Assert.Equal(verdict, Verdict(result));
        return result;
    }

    /// <summary>Starts the courier flow by hand on a window delivery of its own in alpha and answers the result its step recorded once it ended.</summary>
    private static async Task<JsonElement> CourierAsync(DaemonClient client)
    {
        ParcelView parcel = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Alpha, SoftwareTypes.WindowDelivery.Name, "Courier", null), None);
        FlowRunView started = await FlowRunDriver.StartAsync(client, Alpha, parcel.Id, SoftwareFlows.Courier.Name);
        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Alpha, started.Id, "ended");
        JsonElement result = ended.Steps[^1].Result ?? throw new InvalidOperationException("The deliver step recorded no result.");
        ParcelView closed = await client.GetAsync<ParcelView>($"/parcels/{parcel.Id}?project={Alpha}", None);
        Assert.Equal(Verdict(result), closed.Resolution);
        return result;
    }

    /// <summary>Starts a flow run that pauses for a person at once on a task titled <paramref name="title"/>, and waits for its pause.</summary>
    private static async Task<Guid> AskedAsync(DaemonClient client, string project, string title)
    {
        ParcelView parcel = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(project, "task", title, null), None);
        FlowRunView started = await FlowRunDriver.StartAsync(client, project, parcel.Id, Asking.Name);
        await FlowRunDriver.UntilAsync(client, project, started.Id, "paused");
        return started.Id;
    }

    private static void AssertCarriesNoInbox(string text)
    {
        Assert.DoesNotContain(Address, text, StringComparison.Ordinal);
        Assert.DoesNotContain(Token, text, StringComparison.Ordinal);
    }

    private static string Verdict(JsonElement result) => result.GetProperty(SystemStepAnswer.Verdict).GetString() ?? string.Empty;
}
