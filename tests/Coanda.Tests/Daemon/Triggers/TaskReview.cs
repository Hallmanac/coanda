using Coanda.Core.Flows;
using Coanda.Daemon.Api;
using Coanda.Tests.Core;
using Coanda.Tests.Daemon.FlowRuns;

namespace Coanda.Tests.Daemon.Triggers;

/// <summary>
/// A flow a test publishes for a subscription to start on the task parcel it creates, which carries a
/// title and no field, so a flow whose first step reads the parcel's pull request has none to read: the
/// review-on-assignment flow as it was before its pull request diff step, one step running the adversarial
/// reviewer on a task, under a name of its own.
/// </summary>
public static class TaskReview
{
    public static Flow Flow { get; } = PreviousFlows.ReviewOnAssignmentBeforeDiff with { Name = "task-review" };

    public static string Name => Flow.Name;

    /// <summary>Publishes <see cref="Flow"/> as a flow of <paramref name="project"/>.</summary>
    public static Task PublishAsync(RunningDaemon daemon, string project) => Publishing.FlowAsync(daemon, project, Flow);
}
