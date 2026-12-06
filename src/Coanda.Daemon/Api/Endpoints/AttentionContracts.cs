using Coanda.Daemon.Attention;

namespace Coanda.Daemon.Api.Endpoints;

/// <summary>
/// An entry of the attention query as the loopback API carries it. For a paused flow run this node started: its
/// project, its id, the parcel it runs on and that parcel's title, its flow's name, the step it paused on, the
/// pause's reason and lever, and the time its latest pause was recorded. For a held parcel, whose blocker closed
/// in a way that never releases it: no flow run id and no step, the flow its stage binds, why it is held, how a
/// person releases it, and the time the hold was recorded.
/// </summary>
public sealed record AttentionView(
    string Project,
    Guid? FlowRunId,
    Guid ParcelId,
    string ParcelTitle,
    string FlowName,
    string Step,
    string Reason,
    string Lever,
    DateTimeOffset PausedAt)
{
    public static AttentionView From(AttentionEntry paused) => new(
        paused.Project, paused.FlowRunId, paused.ParcelId, paused.ParcelTitle, paused.FlowName,
        paused.Step, paused.Reason, paused.Lever, paused.PausedAt);
}
