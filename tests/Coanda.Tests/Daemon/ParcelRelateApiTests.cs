using Coanda.Cli;
using Coanda.Core;
using Coanda.Core.Parcels;
using Coanda.Core.Registry;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Parcels;
using Fisher;
using JasperFx.Events;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Daemon;

/// <summary>
/// The parcel.relate command through the daemon's relate route: a person records a blocked-by, the parcel the
/// route returns lists it, and every refusal is the decider's own message with nothing recorded. Every parcel
/// view the API returns carries the parcel's relations and its origin.
/// </summary>
public sealed class ParcelRelateApiTests
{
    private const string Project = "alpha";
    private const string Other = "beta";
    private static readonly CancellationToken None = CancellationToken.None;

    private static Task<ParcelView> AddAsync(DaemonClient client, string project, string title) =>
        client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(project, "task", title, null), None);

    private static Task<ParcelView> RelateAsync(DaemonClient client, Guid parcelId, Guid blockerId) =>
        client.PostAsync<ParcelView>("/parcels/relate", new ParcelRelateRequest(Project, parcelId, RelationKinds.BlockedBy, blockerId), None);

    [Fact]
    public async Task A_blocked_by_is_recorded_through_the_route_and_every_parcel_view_carries_it()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        using var client = new DaemonClient(temp.Home);
        ParcelView blocked = await AddAsync(client, Project, "Blocked");
        ParcelView blocker = await AddAsync(client, Project, "Blocker");
        Assert.Empty(blocked.Relations);

        ParcelView related = await RelateAsync(client, blocked.Id, blocker.Id);

        ParcelRelation[] expected = [new ParcelRelation(RelationKinds.BlockedBy, blocker.Id, null)];
        Assert.Equal(expected, related.Relations);
        Assert.Equal(expected, (await client.GetAsync<ParcelView>($"/parcels/{blocked.Id}?project={Project}", None)).Relations);
        List<ParcelView> listed = await client.GetAsync<List<ParcelView>>($"/parcels?project={Project}", None);
        Assert.Equal(expected, Assert.Single(listed, p => p.Id == blocked.Id).Relations);
        Assert.Empty(Assert.Single(listed, p => p.Id == blocker.Id).Relations);

        // The move, set-field, and close routes return the parcel with the relation it records.
        Assert.Equal(expected, (await client.PostAsync<ParcelView>("/parcels/move", new ParcelMoveRequest(Project, blocked.Id, "paused"), None)).Relations);
        Assert.Equal(
            expected,
            (await client.PostAsync<ParcelView>("/parcels/set-field", new ParcelSetFieldRequest(Project, blocked.Id, "objective", FieldValue.OfText("Wait.")), None)).Relations);
        Assert.Equal(expected, (await client.PostAsync<ParcelView>("/parcels/close", new ParcelCloseRequest(Project, blocked.Id, "abandoned", "Not wanted."), None)).Relations);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task The_route_refuses_with_the_deciders_own_message_and_records_nothing()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await RegisteredProjects.AddAsync(daemon, Other, None);
        using var client = new DaemonClient(temp.Home);
        ParcelView parcel = await AddAsync(client, Project, "Blocked");
        ParcelView blocker = await AddAsync(client, Project, "Blocker");
        ParcelView elsewhere = await AddAsync(client, Other, "Elsewhere");
        ParcelView closed = await AddAsync(client, Project, "Closed");
        await client.PostAsync<ParcelView>("/parcels/close", new ParcelCloseRequest(Project, closed.Id, "abandoned", "Not wanted."), None);
        await RelateAsync(client, parcel.Id, blocker.Id);
        Guid unheld = Ids.New();

        (Func<Task> Call, Guid Recording, string Message)[] refusals =
        [
            (() => RelateAsync(client, parcel.Id, parcel.Id), parcel.Id,
                $"Parcel {Ids.Short(parcel.Id)} cannot record a blocked-by relation to itself; a relation names another parcel."),
            (() => RelateAsync(client, closed.Id, blocker.Id), closed.Id,
                $"Parcel {Ids.Short(closed.Id)} is closed (abandoned); a closed parcel records no relation."),
            (() => RelateAsync(client, parcel.Id, unheld), parcel.Id,
                $"No parcel {Ids.Short(unheld)} in project '{Project}' on this node; a relation names a parcel of the same project that this node holds."),
            (() => RelateAsync(client, parcel.Id, elsewhere.Id), parcel.Id,
                $"No parcel {Ids.Short(elsewhere.Id)} in project '{Project}' on this node; a relation names a parcel of the same project that this node holds."),
            (() => RelateAsync(client, parcel.Id, blocker.Id), parcel.Id,
                $"Parcel {Ids.Short(parcel.Id)} already records a blocked-by relation to parcel {Ids.Short(blocker.Id)}."),

            // The request names its kind, but only a blocked-by can be recorded on a parcel that already exists.
            (() => client.PostAsync<ParcelView>("/parcels/relate", new ParcelRelateRequest(Project, parcel.Id, RelationKinds.DerivedFrom, blocker.Id), None), parcel.Id,
                $"Parcel {Ids.Short(parcel.Id)} already exists, and a derived-from relation is recorded only in the save that creates its parcel."),
            (() => client.PostAsync<ParcelView>("/parcels/relate", new ParcelRelateRequest(Project, parcel.Id, "stacked-on", blocker.Id), None), parcel.Id,
                $"A relation's kind is one of {string.Join(", ", RelationKinds.All)}, not 'stacked-on'."),
        ];

        foreach ((Func<Task> call, Guid recording, string message) in refusals)
        {
            int before = (await EventsAsync(daemon, recording)).Count;
            DomainException refused = await Assert.ThrowsAsync<DomainException>(call);
            Assert.Equal(message, refused.Message);
            Assert.Equal(before, (await EventsAsync(daemon, recording)).Count);
        }

        Assert.Equal([new ParcelRelation(RelationKinds.BlockedBy, blocker.Id, null)], (await client.GetAsync<ParcelView>($"/parcels/{parcel.Id}?project={Project}", None)).Relations);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_view_carries_the_recorded_origin_and_null_for_a_parcel_a_person_added()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        using var client = new DaemonClient(temp.Home);
        ParcelView added = await AddAsync(client, Project, "By hand");
        Parcel made = await daemon.Services.GetRequiredService<ParcelService>()
            .AddAsync(Principal.LocalOwner, Project, "task", "By a trigger", null, "trigger:project/docked:0192", None);

        Assert.Null(added.Origin);
        Assert.Null((await client.GetAsync<ParcelView>($"/parcels/{added.Id}?project={Project}", None)).Origin);
        Assert.Equal("trigger:project/docked:0192", (await client.GetAsync<ParcelView>($"/parcels/{made.Id}?project={Project}", None)).Origin);
        List<ParcelView> listed = await client.GetAsync<List<ParcelView>>($"/parcels?project={Project}", None);
        Assert.Equal(["trigger:project/docked:0192", null], listed.OrderByDescending(p => p.Origin is not null).Select(p => p.Origin));

        await daemon.StopAsync(None);
    }

    private static async Task<IReadOnlyList<IEvent>> EventsAsync(RunningDaemon daemon, Guid parcelId)
    {
        await using IQuerySession session = daemon.Services.GetRequiredService<IDocumentStore>().QuerySession(Project);
        return await session.Events.FetchStreamAsync(parcelId, token: None);
    }
}
