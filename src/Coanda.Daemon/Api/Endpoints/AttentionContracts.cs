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

/// <summary>
/// An entry the attention query holds apart from the paused flow runs, as <c>GET /attention/held</c> carries it:
/// its kind, the project and the parcel it is held on, and the members of its kind, in a member named for that kind
/// and absent on an entry of any other. The one kind today is <see cref="FollowKind"/>, a follow held in its parcel's
/// follow queue after a failed start, whose members are in <see cref="Follow"/>. A kind added later answers beside it
/// under this route, in a member of its own, so a follow's members never change for it.
/// </summary>
public sealed record HeldView(
    string Kind,
    string Project,
    Guid ParcelId,
    string ParcelTitle,
    HeldFollowView? Follow)
{
    /// <summary>The kind of a follow held after a failed start.</summary>
    public const string FollowKind = "follow";

    public static HeldView From(HeldFollow held) => new(
        FollowKind, held.Project, held.ParcelId, held.ParcelTitle,
        new HeldFollowView(held.Flow, held.FollowedFlowRunId, held.Failure, held.FailedAt, held.Retry));
}

/// <summary>
/// A follow held in its parcel's follow queue after a failed start: the flow that follows, the id of the flow run whose
/// end it follows, the message of its latest failed start and the time of that failure, and a sentence saying what
/// tries it again.
/// </summary>
public sealed record HeldFollowView(
    string Flow,
    Guid FollowedFlowRunId,
    string Failure,
    DateTimeOffset FailedAt,
    string Retry);
