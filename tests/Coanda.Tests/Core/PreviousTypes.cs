using Coanda.Core.Types;

namespace Coanda.Tests.Core;

/// <summary>Shipped parcel types as an earlier build carried them, for tests of what a store seeded by that build holds.</summary>
public static class PreviousTypes
{
    /// <summary>The idea type as main shipped it before it declared the task type as the one type it may derive: today's, with no derive list.</summary>
    public static ParcelType IdeaBeforeDerive => SoftwareTypes.Idea with { Derives = [] };

    /// <summary>The task type as main shipped it before it listed completed as the one resolution that releases its dependents: today's, with no releasing list.</summary>
    public static ParcelType TaskBeforeRelease => SoftwareTypes.Task with { ReleasingResolutions = [] };

    /// <summary>The task type before its releasing list, without the fields the software module owns, as main stored it before the repos field.</summary>
    public static ParcelType UnownedTaskBeforeRelease => SoftwareTypes.UnownedTask with { ReleasingResolutions = [] };
}
