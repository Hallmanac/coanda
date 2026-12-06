using Coanda.Core.Parcels;
using Coanda.Core.Registry;
using Coanda.Daemon.Parcels;
using Coanda.Sdk.Client;
using Coanda.Tests.Daemon.Modules;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Sdk.Client;

/// <summary>
/// The SDK's client lists a project's parcels through the core's <c>parcel.list</c> route, closed ones
/// included, each with its fields, its resolution, which is null while the parcel is open, its relations,
/// and its origin, which is null when a person's add created it.
/// </summary>
public sealed class CoreParcelListTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task A_module_lists_an_open_parcel_and_a_closed_one_with_their_fields_and_resolutions()
    {
        await using ModuleNode node = await ModuleNode.StartAsync();
        ParcelService parcels = node.Services.GetRequiredService<ParcelService>();
        Parcel open = await node.ParcelAsync(ModuleNode.On, "Still open");
        await parcels.SetFieldAsync(Principal.LocalOwner, ModuleNode.On, open.Id, "pull-request", FieldValue.OfReference("17", "https://github.com/example/repo/pull/17"), null, None);
        Parcel blocker = await parcels.AddAsync(Principal.LocalOwner, ModuleNode.On, "task", "Made elsewhere", null, "trigger:project/made:1", None);
        await parcels.RelateAsync(Principal.LocalOwner, ModuleNode.On, open.Id, RelationKinds.BlockedBy, blocker.Id, null, None);
        Parcel closed = await node.ParcelAsync(ModuleNode.On, "Done with");
        await parcels.CloseAsync(Principal.LocalOwner, ModuleNode.On, closed.Id, "abandoned", "not wanted", None);
        using var http = new HttpClient();
        var client = new CoreApiClient(http, new CoreApiOptions(new Uri(node.Daemon.Info.BaseAddress), await node.TokenAsync(ModuleNode.Module)));

        IReadOnlyList<CoreParcel> listed = await client.ParcelsAsync(ModuleNode.On, None);

        CoreParcel shownOpen = Assert.Single(listed, p => p.Id == open.Id);
        Assert.Equal((ModuleNode.On, "task", "Still open", null), (shownOpen.Project, shownOpen.Type, shownOpen.Title, shownOpen.Resolution));
        Assert.False(shownOpen.IsClosed);
        Assert.Equal(new CoreFieldReference("17", "https://github.com/example/repo/pull/17"), shownOpen.ValueOf("pull-request")?.Reference);
        Assert.Contains(shownOpen.Fields, f => f.Name == "repos" && f.Kind == "text-list");
        Assert.Equal([new CoreParcelRelation("blocked-by", blocker.Id, null)], shownOpen.Relations);
        Assert.Null(shownOpen.Origin);
        CoreParcel shownBlocker = Assert.Single(listed, p => p.Id == blocker.Id);
        Assert.Equal("trigger:project/made:1", shownBlocker.Origin);
        Assert.Empty(shownBlocker.Relations);
        CoreParcel shownClosed = Assert.Single(listed, p => p.Id == closed.Id);
        Assert.Equal(("Done with", "abandoned"), (shownClosed.Title, shownClosed.Resolution));
        Assert.True(shownClosed.IsClosed);
        Assert.Null(shownClosed.ValueOf("pull-request"));
        Assert.Equal(3, listed.Count);
    }
}
