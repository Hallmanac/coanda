using System.Text.Json.Nodes;
using Coanda.Core;
using Coanda.Core.Parcels;
using Coanda.Core.Types;

namespace Coanda.Tests.Core;

/// <summary>
/// A parcel type lists the resolutions that release the parcels a parcel of it blocks. A type that lists none
/// releases them on any resolution and hashes as it did before the list existed, a type that lists some hashes by
/// the list, and a list holding a null entry, an entry that is not one of the type's resolutions, or one entry
/// twice is refused naming the type and the entry.
/// </summary>
public sealed class ParcelTypeReleaseTests
{
    private static readonly IReadOnlySet<string> Gates = GateSet.Shipped.Names;

    [Fact]
    public void The_shipped_task_releases_only_on_completed_and_the_idea_lists_none()
    {
        Assert.Equal(["completed"], SoftwareTypes.Task.ReleasingResolutions);
        Assert.Empty(SoftwareTypes.Idea.ReleasingResolutions);
        Assert.True(SoftwareTypes.Task.Releases("completed"));
        Assert.All(SoftwareTypes.Task.Resolutions.Where(r => r != "completed"), r => Assert.False(SoftwareTypes.Task.Releases(r)));
        Assert.All(SoftwareTypes.Idea.Resolutions, r => Assert.True(SoftwareTypes.Idea.Releases(r)));
        SoftwareTypes.Task.Validate(Gates);
    }

    [Fact]
    public void A_type_that_lists_none_hashes_as_before_the_list_and_types_differing_only_in_the_list_hash_apart()
    {
        ParcelType none = PreviousTypes.TaskBeforeRelease;
        ParcelType completed = none with { ReleasingResolutions = ["completed"] };
        ParcelType two = none with { ReleasingResolutions = ["completed", "superseded"] };

        Assert.Equal("3e16509d2543dbb9", none.Hash);
        Assert.Equal(PreviousTypes.TaskBeforeRefineBinding.Hash, completed.Hash);
        Assert.Distinct((string[])[none.Hash, completed.Hash, two.Hash]);
        two.Validate(Gates);
    }

    [Fact]
    public void A_list_read_from_content_round_trips_and_content_without_one_reads_as_none()
    {
        ParcelType read = ParcelType.FromJson(ParcelType.CanonicalJson(SoftwareTypes.Task));
        Assert.Equal(["completed"], read.ReleasingResolutions);
        Assert.Equal(SoftwareTypes.Task.Hash, read.Hash);

        JsonNode node = JsonNode.Parse(ParcelType.CanonicalJson(PreviousTypes.TaskBeforeRefineBinding)) ?? throw new InvalidOperationException("No content.");
        Assert.True(node.AsObject().Remove("ReleasingResolutions"));
        ParcelType earlier = ParcelType.FromJson(node.ToJsonString());
        Assert.Empty(earlier.ReleasingResolutions);
        Assert.Equal(PreviousTypes.TaskBeforeRelease.Hash, earlier.Hash);
        Assert.True(earlier.Releases("abandoned"));
    }

    [Theory]
    [InlineData("""["completed", null]""", "Parcel type 'task' lists a releasing resolution that is null; each entry is one of the type's resolutions.")]
    [InlineData("""["shipped"]""", "Parcel type 'task' lists 'shipped' as a releasing resolution, which is not one of its resolutions; a releasing resolution is one of 'completed', 'abandoned', 'superseded', 'duplicate'.")]
    [InlineData("""["Completed"]""", "Parcel type 'task' lists 'Completed' as a releasing resolution, which is not one of its resolutions; a releasing resolution is one of 'completed', 'abandoned', 'superseded', 'duplicate'.")]
    [InlineData("""["completed", "superseded", "completed"]""", "Parcel type 'task' lists 'completed' twice as a releasing resolution; each releasing resolution is listed once.")]
    public void A_list_with_a_null_entry_one_not_among_the_resolutions_or_one_entry_twice_is_refused_naming_the_type_and_the_entry(string list, string refusal)
    {
        JsonNode node = JsonNode.Parse(ParcelType.CanonicalJson(SoftwareTypes.Task)) ?? throw new InvalidOperationException("No content.");
        node["ReleasingResolutions"] = JsonNode.Parse(list);
        ParcelType type = ParcelType.FromJson(node.ToJsonString());

        Assert.Equal(refusal, Assert.Throws<DomainException>(() => type.Validate(Gates)).Message);
    }
}
