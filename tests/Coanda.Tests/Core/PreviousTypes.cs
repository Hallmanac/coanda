using Coanda.Core.Types;

namespace Coanda.Tests.Core;

/// <summary>Shipped parcel types as an earlier build carried them, for tests of what a store seeded by that build holds.</summary>
public static class PreviousTypes
{
    /// <summary>The idea type as main shipped it before it declared the task type as the one type it may derive: today's, with no derive list.</summary>
    public static ParcelType IdeaBeforeDerive => SoftwareTypes.Idea with { Derives = [] };

    /// <summary>
    /// The task type as main shipped it before it bound the refine flow at <c>refine</c>: today's, binding only the build flow
    /// at <c>build</c>. A test daemon hosts it unless the test names the shipped module (<see cref="Coanda.Tests.Daemon.SoftwareModules"/>).
    /// </summary>
    public static ParcelType TaskBeforeRefineBinding => SoftwareTypes.Task with { FlowBindings = [.. SoftwareTypes.Task.FlowBindings.Where(b => b.Stage != "refine")] };

    /// <summary>
    /// <see cref="SoftwareTypes.UnownedTask"/> before the task type bound the refine flow at <c>refine</c>, for a test that
    /// publishes a task type of the project's own and creates a task under it without a refine flow run holding the task.
    /// </summary>
    public static ParcelType UnownedTaskBeforeRefineBinding => SoftwareTypes.UnownedTask with { FlowBindings = TaskBeforeRefineBinding.FlowBindings };

    /// <summary>The task type as main shipped it before it listed completed as the one resolution that releases its dependents: the type before its refine binding, with no releasing list.</summary>
    public static ParcelType TaskBeforeRelease => TaskBeforeRefineBinding with { ReleasingResolutions = [] };

    /// <summary>The task type before its releasing list, without the fields the software module owns, as main stored it before the repos field.</summary>
    public static ParcelType UnownedTaskBeforeRelease => TaskBeforeRelease with { Fields = [.. TaskBeforeRelease.Fields.Where(f => f.Owner is null)] };
}
