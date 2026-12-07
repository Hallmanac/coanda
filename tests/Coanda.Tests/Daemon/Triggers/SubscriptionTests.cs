using Coanda.Cli;
using Coanda.Core;
using Coanda.Core.Registry;
using Coanda.Core.Triggers;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Executors;
using Coanda.Daemon.Store;
using Coanda.Daemon.Transport;
using Coanda.Daemon.Triggers;
using Coanda.Tests.Daemon.FlowRuns;
using Fisher;
using JasperFx.Events;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Daemon.Triggers;

public sealed class SubscriptionTests
{
    private const string Project = "alpha";
    private const string Other = "beta";
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly Principal Teammate = new("teammate", Role.Member);

    private static ScriptedExecutor CleanReview() => new(new Dictionary<string, IReadOnlyList<ScriptEntry>>
    {
        ["reviewer-adversarial"] = [Scripts.Answer("clean", 1)],
    });

    private static Task RecordAsync(RunningDaemon daemon, string project, string assignee, string title) =>
        daemon.Services.GetRequiredService<TriggerService>().RecordEventAsync(
            Principal.LocalOwner, project, "pr-assigned", $"{project}/{title}", null, new Dictionary<string, string> { ["assignee"] = assignee, ["title"] = title }, None);

    private static async Task<List<ParcelView>> ParcelsAsync(DaemonClient client, string project) =>
        CourierParcels.Without(await client.GetAsync<List<ParcelView>>($"/parcels?project={project}", None));

    private static async Task<ParcelView> ParcelTitledAsync(DaemonClient client, string title)
    {
        ParcelView? found = null;
        await FlowRunDriver.UntilAsync(
            async () =>
            {
                found = (await ParcelsAsync(client, Project)).FirstOrDefault(p => p.Title == title);
                return found is not null;
            },
            $"a parcel titled '{title}' exists");
        return found ?? throw new InvalidOperationException("Unreachable: the wait returned without a parcel.");
    }

    [Fact]
    public async Task A_matching_external_event_creates_the_subscriptions_parcel_and_a_flow_run_of_its_flow_runs_once_per_event_across_a_restart()
    {
        using var temp = new TemporaryHome();
        ParcelView first;
        await using (RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = CleanReview() }, None))
        {
            await RegisteredProjects.AddAsync(daemon, Project, None);
            await RegisteredProjects.AddAsync(daemon, Other, None);
            await TaskReview.PublishAsync(daemon, Project);
            using var client = new DaemonClient(temp.Home);
            await StoredSubscriptions.RecordAsync(
                daemon.Services.GetRequiredService<IDocumentStore>(), Project, Teammate,
                new Trigger("pr-assigned", new Dictionary<string, string> { ["assignee"] = "brian" }), "task", "title", TaskReview.Name, None);

            // Recorded before the match, so the loop, which reads in order, has handled both by the time the match has its parcel.
            await RecordAsync(daemon, Project, "someone-else", "Not mine");
            await RecordAsync(daemon, Other, "brian", "In another project");
            await RecordAsync(daemon, Project, "brian", "Review my PR");

            first = await ParcelTitledAsync(client, "Review my PR");
            Assert.Equal("task", first.Type);
            Assert.Equal("refine", first.Stage);
            // the subscription acts as the principal that recorded it
            Assert.Equal(Teammate.Id, first.CreatedBy);

            FlowRunView bound = await FlowRunDriver.BoundAsync(client, Project, first.Id);
            Assert.Equal(TaskReview.Name, bound.FlowName);
            Assert.Equal(Teammate.Id, bound.StartedBy);
            Assert.Equal("report-produced", (await FlowRunDriver.UntilAsync(client, Project, bound.Id, "ended")).Outcome);

            // an event whose assignee differs creates nothing
            Assert.Single(await ParcelsAsync(client, Project));
            // a subscription sees its own project's events only
            Assert.Empty(await ParcelsAsync(client, Other));
            await daemon.StopAsync(None);
        }

        await using RunningDaemon restarted = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = CleanReview() }, None);
        using var again = new DaemonClient(temp.Home);
        await RecordAsync(restarted, Project, "brian", "Review another");
        ParcelView second = await ParcelTitledAsync(again, "Review another");
        FlowRunView secondFlowRun = await FlowRunDriver.BoundAsync(again, Project, second.Id);
        Assert.Equal("report-produced", (await FlowRunDriver.UntilAsync(again, Project, secondFlowRun.Id, "ended")).Outcome);

        Assert.Equivalent(new[] { "Review my PR", "Review another" }, (await ParcelsAsync(again, Project)).Select(p => p.Title), strict: true);
        Assert.Single(await FlowRunDriver.OfParcelAsync(again, Project, first.Id));

        await restarted.StopAsync(None);
    }

    [Fact]
    public async Task Recording_a_matching_event_twice_creates_one_parcel_and_starts_one_flow_run()
    {
        using var temp = new TemporaryHome();
        // Two parcels each start a review, and either may ask the reviewer first, so the script answers both.
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["reviewer-adversarial"] = [Scripts.Answer("clean", 1), Scripts.Answer("clean", 2)],
        });
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await TaskReview.PublishAsync(daemon, Project);
        using var client = new DaemonClient(temp.Home);
        TriggerService triggers = daemon.Services.GetRequiredService<TriggerService>();
        await StoredSubscriptions.RecordAsync(
            daemon.Services.GetRequiredService<IDocumentStore>(), Project, Teammate,
            new Trigger("pr-assigned", new Dictionary<string, string> { ["assignee"] = "brian" }), "task", "title", TaskReview.Name, None);

        ExternalEvent first = await triggers.RecordEventAsync(
            Principal.LocalOwner, Project, "pr-assigned", "delivery-1", null, new Dictionary<string, string> { ["assignee"] = "brian", ["title"] = "Review my PR" }, None);
        ExternalEvent again = await triggers.RecordEventAsync(
            Principal.LocalOwner, Project, "pr-assigned", "delivery-1", null, new Dictionary<string, string> { ["assignee"] = "brian", ["title"] = "Review my PR again" }, None);
        Assert.Equal(first.Id, again.Id);

        // The loop handles events in order, so once a later event has its parcel, anything the second recording appended was read.
        await RecordAsync(daemon, Project, "brian", "Recorded after");
        ParcelView parcel = await ParcelTitledAsync(client, "Review my PR");
        await ParcelTitledAsync(client, "Recorded after");

        Assert.Equivalent(new[] { "Review my PR", "Recorded after" }, (await ParcelsAsync(client, Project)).Select(p => p.Title), strict: true);
        FlowRunView bound = await FlowRunDriver.BoundAsync(client, Project, parcel.Id);
        Assert.Equal("report-produced", (await FlowRunDriver.UntilAsync(client, Project, bound.Id, "ended")).Outcome);
        Assert.Single(await FlowRunDriver.OfParcelAsync(client, Project, parcel.Id));
        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_matching_event_without_the_title_field_creates_nothing_and_the_loop_goes_on()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = CleanReview() }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await TaskReview.PublishAsync(daemon, Project);
        using var client = new DaemonClient(temp.Home);
        TriggerService triggers = daemon.Services.GetRequiredService<TriggerService>();
        await StoredSubscriptions.RecordAsync(
            daemon.Services.GetRequiredService<IDocumentStore>(), Project, Teammate,
            new Trigger("pr-assigned", new Dictionary<string, string> { ["assignee"] = "brian" }), "task", "title", TaskReview.Name, None);

        await triggers.RecordEventAsync(Principal.LocalOwner, Project, "pr-assigned", "untitled", null, new Dictionary<string, string> { ["assignee"] = "brian" }, None);
        await RecordAsync(daemon, Project, "brian", "Titled this time");

        await ParcelTitledAsync(client, "Titled this time");
        Assert.Single(await ParcelsAsync(client, Project));

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_subscription_another_node_recorded_is_listed_and_fires_on_an_event_this_node_recorded()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = CleanReview() }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await TaskReview.PublishAsync(daemon, Project);
        using var client = new DaemonClient(temp.Home);
        IDocumentStore store = daemon.Services.GetRequiredService<IDocumentStore>();

        // The subscription's record, imported from a peer's line, as the import keeps it beside the event.
        Subscription imported = await StoredSubscriptions.RecordAsync(
            store, Project, Teammate, new Trigger("pr-assigned", new Dictionary<string, string> { ["assignee"] = "brian" }), "task", "title", TaskReview.Name, None);
        await using (IDocumentSession session = store.LightweightSession(Project))
        {
            IEvent recorded = Assert.Single(await session.Events.FetchStreamAsync(imported.Id, token: None));
            session.Store(new LedgerLine { Id = recorded.Id, Origin = Ids.New(), Sequence = 1, Hash = $"sha256:{new string('a', 64)}" });
            await session.SaveChangesAsync(None);
        }

        TriggerService triggers = daemon.Services.GetRequiredService<TriggerService>();
        Assert.Equal(imported.Id, Assert.Single(await triggers.ListSubscriptionsAsync(Teammate, Project, None)).Id);

        await RecordAsync(daemon, Project, "brian", "Review the imported way");
        ParcelView parcel = await ParcelTitledAsync(client, "Review the imported way");
        Assert.Equal(Teammate.Id, parcel.CreatedBy);
        FlowRunView bound = await FlowRunDriver.BoundAsync(client, Project, parcel.Id);
        Assert.Equal(TaskReview.Name, bound.FlowName);
        Assert.Equal("report-produced", (await FlowRunDriver.UntilAsync(client, Project, bound.Id, "ended")).Outcome);
        await daemon.StopAsync(None);
    }

    [Fact]
    public void No_registry_entry_records_a_new_subscription_and_the_list_stays()
    {
        Assert.DoesNotContain(CommandRegistry.Entries, entry => entry.Name == "subscription.add");
        Assert.Contains(CommandRegistry.Entries, entry => entry.Name == "subscription.list");
        Assert.DoesNotContain(typeof(TriggerService).GetMethods(), method => method.ReturnType == typeof(Task<Subscription>));
    }

    [Fact]
    public async Task Recording_an_event_is_open_to_people_and_refused_to_an_agent_who_still_lists_the_subscriptions()
    {
        using var temp = new TemporaryHome();
        await using IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath);
        var triggers = new TriggerService(store, TimeProvider.System);
        var agent = new Principal("build-session", Role.Agent);
        var fields = new Dictionary<string, string> { ["assignee"] = "brian" };
        await RegisteredProjects.AddAsync(store, Project, None);

        DomainException exception = await Assert.ThrowsAsync<DomainException>(() => triggers.RecordEventAsync(agent, Project, "pr-assigned", "delivery-1", null, fields, None));
        Assert.Equal("'event.record' is not open to the Agent role.", exception.Message);

        ExternalEvent recorded = await triggers.RecordEventAsync(Teammate, Project, "pr-assigned", "delivery-1", null, fields, None);
        Assert.Equal(Teammate.Id, recorded.RecordedBy);
        Subscription subscription = await StoredSubscriptions.RecordAsync(
            store, Project, Principal.LocalOwner, new Trigger("pr-assigned", fields), "task", "title", TaskReview.Name, None);
        Assert.Single(await triggers.ListSubscriptionsAsync(agent, Project, None), s => s.Id == subscription.Id);
        Assert.Empty(await triggers.ListSubscriptionsAsync(agent, Other, None));

        DomainException exception3 = await Assert.ThrowsAsync<DomainException>(() => triggers.RecordEventAsync(Teammate, Tenants.Node, "pr-assigned", "delivery-1", null, fields, None));
        Assert.Contains("reserved for node-level records", exception3.Message, StringComparison.Ordinal);
    }
}
