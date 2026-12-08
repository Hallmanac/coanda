using Coanda.Core;
using Coanda.Core.Parcels;
using Coanda.Core.Parcels.Events;
using Coanda.Core.Registry;
using Coanda.Daemon.Parcels;
using Fisher;
using JasperFx.Events;

namespace Coanda.Tests.Daemon;

/// <summary>
/// The parcel service creates a parcel naming repositories of its project in its type's tag field, set by the creating
/// principal in the save that creates it, after every other value, even where that principal may not set the field the
/// tag is, a field a module owns, through its other values. It sets only names that are each exactly one of the
/// project's repository names, none twice, on a type that marks a tag field, and a name refused creates no parcel.
/// </summary>
public sealed class ParcelTagServiceTests : IAsyncLifetime
{
    private const string Project = "alpha";
    private static readonly Principal Member = new("derive-parcels:member", Role.Member);
    private static readonly CancellationToken None = CancellationToken.None;

    private readonly TemporaryHome temp = new();
    private IDocumentStore store = null!;
    private ParcelService parcels = null!;

    public async Task InitializeAsync()
    {
        store = await SeededStore.OpenAsync(temp.Home.DatabasePath, SoftwareDefinitions.All);
        await RegisteredProjects.AddAsync(store, Project, None);
        parcels = new ParcelService(store, TimeProvider.System);
    }

    public async Task DisposeAsync()
    {
        await store.DisposeAsync();
        temp.Dispose();
    }

    [Fact]
    public async Task A_parcel_created_naming_a_repository_holds_it_in_its_tag_field_set_by_its_creator_after_its_other_values()
    {
        Parcel parcel = await parcels.AddAsync(
            Member, Project, "task", "Tagged", null, origin: null, derivedFrom: null,
            [("objective", FieldValue.OfText("Do it."))], blockedBy: [], repos: [RegisteredProjects.Repo], None);

        Assert.Equal([RegisteredProjects.Repo], parcel.Fields["repos"].Items);
        await using IQuerySession session = store.QuerySession(Project);
        IReadOnlyList<IEvent> events = await session.Events.FetchStreamAsync(parcel.Id, token: None);
        Assert.Equal([typeof(ParcelCreated), typeof(ParcelFieldSet), typeof(ParcelFieldSet)], events.Select(e => e.EventType));
        var tagged = (ParcelFieldSet)events[2].Data;
        Assert.Equal("repos", tagged.Field);
        Assert.Equal(Member.Id, tagged.SetBy);
    }

    [Theory]
    [InlineData("Repo")]
    [InlineData(" repo")]
    [InlineData("")]
    [InlineData("other")]
    public async Task A_name_that_is_not_exactly_one_of_the_projects_repositories_creates_no_parcel(string name)
    {
        DomainException refused = await Assert.ThrowsAsync<DomainException>(() => AddTaggedAsync([name]));

        Assert.Equal(
            $"The name '{name}' is not exactly the name of one of the project's repositories; project 'alpha' holds the repositories 'repo'.",
            refused.Message);
        Assert.Empty(await parcels.ListAsync(Principal.LocalOwner, Project, None));
    }

    [Fact]
    public async Task A_repository_named_twice_creates_no_parcel()
    {
        DomainException refused = await Assert.ThrowsAsync<DomainException>(() => AddTaggedAsync([RegisteredProjects.Repo, RegisteredProjects.Repo]));

        Assert.Equal("The repository 'repo' is named more than once for one parcel.", refused.Message);
        Assert.Empty(await parcels.ListAsync(Principal.LocalOwner, Project, None));
    }

    [Fact]
    public async Task A_repository_named_for_a_type_that_marks_no_tag_field_creates_no_parcel()
    {
        DomainException refused = await Assert.ThrowsAsync<DomainException>(() => AddTaggedAsync([RegisteredProjects.Repo], "idea"));

        Assert.Equal("Parcel type 'idea' marks no tag field, so a parcel of it is created naming no repository.", refused.Message);
        Assert.Empty(await parcels.ListAsync(Principal.LocalOwner, Project, None));
    }

    [Fact]
    public async Task The_tag_given_as_one_of_the_other_values_is_still_refused_a_principal_that_may_not_set_it()
    {
        DomainException refused = await Assert.ThrowsAsync<DomainException>(() => parcels.AddAsync(
            Member, Project, "task", "Owned", null, origin: null, derivedFrom: null,
            [("repos", FieldValue.OfItems([RegisteredProjects.Repo]))], blockedBy: [], repos: [RegisteredProjects.Repo], None));

        Assert.Contains("is owned by module 'software'", refused.Message, StringComparison.Ordinal);
        Assert.Empty(await parcels.ListAsync(Principal.LocalOwner, Project, None));
    }

    private Task<Parcel> AddTaggedAsync(IReadOnlyList<string> repos, string type = "task") =>
        parcels.AddAsync(Member, Project, type, "Tagged", null, origin: null, derivedFrom: null, fields: [], blockedBy: [], repos, None);
}
