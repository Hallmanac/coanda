using System.Text.Json;
using Coanda.Cli;
using Coanda.Core.Flows;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Executors;
using Coanda.Daemon.SystemSteps;
using Coanda.Tests.Daemon.FlowRuns;
using Coanda.Tests.Daemon.Triggers;

namespace Coanda.Tests.Daemon.Windows;

/// <summary>
/// The deliver-to-window step named, with no arguments, by a flow of a project the daemon runs on the test
/// executor (<see cref="WindowExecutor"/>), with the window attached and shown through the loopback API. Each
/// verdict ends the flow run, and the window survives a restart without anything being sent twice.
/// </summary>
public sealed class DeliverToWindowFlowRunTests
{
    private const string Alpha = "alpha";
    private const string Beta = "beta";
    private static readonly string Address = Path.Combine(Path.GetTempPath(), "cc-socks", "courier-window.sock");
    private const string Token = "courier-token-71d0";
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>A flow that delivers to the window and ends on whatever the step answers.</summary>
    private static readonly Flow Courier = new()
    {
        Name = "courier",
        Accepts = ["task"],
        Outcome = "delivered",
        Budget = 1m,
        SpawnCap = 1,
        Steps =
        [
            new FlowStep
            {
                Name = "deliver",
                SystemStep = CoreSystemSteps.DeliverToWindow,
                Transitions =
                [
                    .. new[]
                    {
                        DeliverToWindowSystemStep.DeliveredVerdict,
                        DeliverToWindowSystemStep.NoWindowVerdict,
                        DeliverToWindowSystemStep.NothingUndeliveredVerdict,
                        SystemStepAnswer.FailedVerdict,
                    }.Select(verdict => new FlowTransition { Field = "verdict", Value = FlowValue.Of(verdict), VisitCap = 1, Target = Flow.End }),
                ],
            },
        ],
    };

    [Fact]
    public async Task A_flow_routes_on_each_verdict_and_nothing_outside_the_node_tenant_or_any_answer_carries_the_inbox()
    {
        using var temp = new TemporaryHome();
        var executor = new WindowExecutor();
        Guid betaHold;
        Guid alphaFirst;
        await using (RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, None))
        {
            using var client = new DaemonClient(temp.Home);
            foreach (string project in new[] { Alpha, Beta })
            {
                await RegisteredProjects.AddAsync(daemon, project, None);
                await Publishing.FlowAsync(daemon, project, TriggerFiring.Hold);
            }

            await Publishing.FlowAsync(daemon, Alpha, Courier);

            Assert.Equal(DeliverToWindowSystemStep.NoWindowVerdict, Verdict(await CourierAsync(client)));
            JsonElement shown = await client.GetAsync<JsonElement>(WindowEndpoints.ShowPathOf(Alpha), None);
            Assert.False(shown.GetProperty("attached").GetBoolean());

            JsonElement attached = await client.PostAsync<JsonElement>(WindowEndpoints.AttachPath, new WindowAttachRequest(Alpha, Address, Token), None);
            AssertCarriesNoInbox(attached.GetRawText());
            Assert.Equal(Alpha, attached.GetProperty("project").GetString());
            Assert.Equal(JsonValueKind.Null, attached.GetProperty("replacedAttachedAt").ValueKind);

            alphaFirst = await HeldAsync(client, Alpha, "First held");
            betaHold = await HeldAsync(client, Beta, "Held in beta");

            JsonElement delivered = await CourierAsync(client);
            Assert.Equal(DeliverToWindowSystemStep.DeliveredVerdict, Verdict(delivered));
            Assert.Equal(1, delivered.GetProperty(DeliverToWindowSystemStep.EntriesMember).GetInt32());
            string message = Assert.Single(executor.Sends).Message;
            Assert.Contains(alphaFirst.ToString(), message, StringComparison.Ordinal);
            Assert.DoesNotContain(betaHold.ToString(), message, StringComparison.Ordinal);

            Assert.Equal(DeliverToWindowSystemStep.NothingUndeliveredVerdict, Verdict(await CourierAsync(client)));

            executor.Failure = new InvalidOperationException($"Nothing listens at the inbox at {Address} ({Token}), so nothing was sent.");
            await HeldAsync(client, Alpha, "Second held");
            JsonElement failed = await CourierAsync(client);
            Assert.Equal(SystemStepAnswer.FailedVerdict, Verdict(failed));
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
        await using (RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = restarted }, None))
        {
            using var client = new DaemonClient(temp.Home);
            JsonElement shown = await client.GetAsync<JsonElement>(WindowEndpoints.ShowPathOf(Alpha), None);
            Assert.True(shown.GetProperty("attached").GetBoolean());

            JsonElement delivered = await CourierAsync(client);
            Assert.Equal(1, delivered.GetProperty(DeliverToWindowSystemStep.EntriesMember).GetInt32());
            string message = Assert.Single(restarted.Sends).Message;
            Assert.Contains(Fences.Inline("Second held"), message, StringComparison.Ordinal);
            Assert.DoesNotContain(alphaFirst.ToString(), message, StringComparison.Ordinal);
            await daemon.StopAsync(None);
        }
    }

    /// <summary>Starts a courier flow run on a parcel of its own and answers the result its step recorded once it ended.</summary>
    private static async Task<JsonElement> CourierAsync(DaemonClient client)
    {
        ParcelView parcel = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Alpha, "task", "Courier", null), None);
        FlowRunView started = await FlowRunDriver.StartAsync(client, Alpha, parcel.Id, Courier.Name);
        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Alpha, started.Id, "ended");
        return ended.Steps[^1].Result ?? throw new InvalidOperationException("The deliver step recorded no result.");
    }

    /// <summary>Starts a flow run that pauses for a person at once on a parcel titled <paramref name="title"/>, and waits for its pause.</summary>
    private static async Task<Guid> HeldAsync(DaemonClient client, string project, string title)
    {
        ParcelView parcel = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(project, "task", title, null), None);
        FlowRunView started = await FlowRunDriver.StartAsync(client, project, parcel.Id, TriggerFiring.Hold.Name);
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
