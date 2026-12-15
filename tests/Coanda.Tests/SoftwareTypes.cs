using Coanda.Core.Types;

namespace Coanda.Tests;

/// <summary>The software module's parcel types, idea, review, task, and window delivery, read from its definitions folder, in the order a type list names them.</summary>
public static class SoftwareTypes
{
    public static readonly ParcelType Idea = ParcelType.FromJson(SoftwareDefinitions.Read("types", "idea"));

    public static readonly ParcelType Task = ParcelType.FromJson(SoftwareDefinitions.Read("types", "task"));

    /// <summary>The type of the parcel the courier trigger creates for each delivery to a project's window.</summary>
    public static readonly ParcelType WindowDelivery = ParcelType.FromJson(SoftwareDefinitions.Read("types", "window-delivery"));

    /// <summary>The type of the parcel naming a pull request the review-on-assignment flow reviews.</summary>
    public static readonly ParcelType Review = ParcelType.FromJson(SoftwareDefinitions.Read("types", "review"));

    public static readonly IReadOnlyList<ParcelType> All = [Idea, Review, Task, WindowDelivery];

    /// <summary>
    /// The task type without the fields the software module owns, as a project or the owner writes a task
    /// type of its own with no fork base, which may name no field's owner. It keeps the shipped task type's flow bindings,
    /// the refine binding among them, so a test that publishes it as a type of its own also binds the refine flow at
    /// creation, whichever software module directory its daemon hosts.
    /// </summary>
    public static readonly ParcelType UnownedTask = Task with { Fields = [.. Task.Fields.Where(f => f.Owner is null)] };

    /// <summary>The review type without the field the software module owns, as a type drafted outside the module's own scope must be.</summary>
    public static readonly ParcelType UnownedReview = Review with { Fields = [.. Review.Fields.Where(f => f.Owner is null)] };

    /// <summary>The task type's terminal stage, the stage a closed parcel of either type is in.</summary>
    public static string Closed => Task.TerminalStage;

    /// <summary>The task type's paused stage.</summary>
    public static string Paused => Task.PausedStage;

    public static ParcelType? Find(string name) =>
        All.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
}
