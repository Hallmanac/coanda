using System.Text.Json.Serialization;
using Coanda.Daemon.Attention;
using Coanda.Daemon.Triggers;

namespace Coanda.Daemon.Api.Endpoints;

/// <summary>
/// A paused flow run this node started, as the loopback API's attention answer carries it: its project, its id, the
/// parcel it runs on and that parcel's title, its flow's name, the step it paused on, the pause's reason and lever, and
/// the time its latest pause was recorded. Every other kind of entry is answered apart, under <c>GET /attention/held</c>
/// (<see cref="HeldView"/>).
/// </summary>
public sealed record AttentionView(
    string Project,
    Guid FlowRunId,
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
/// and absent on an entry of any other. A <see cref="ParcelKind"/> entry is a parcel held because a blocker closed
/// without releasing it, whose members are in <see cref="Parcel"/>; a <see cref="FollowKind"/> entry is a follow held
/// in its parcel's follow queue after a failed start, whose members are in <see cref="Follow"/>. The held parcels come
/// first, oldest hold first, then the held follows, oldest failure first.
/// </summary>
public sealed record HeldView(
    string Kind,
    string Project,
    Guid ParcelId,
    string ParcelTitle,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] HeldFollowView? Follow,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] HeldParcelView? Parcel = null)
{
    /// <summary>The kind of a follow held after a failed start.</summary>
    public const string FollowKind = "follow";

    /// <summary>The kind of a parcel held because a parcel blocking it closed without releasing it.</summary>
    public const string ParcelKind = "parcel";

    public static HeldView From(HeldFollow held) => new(
        FollowKind, held.Project, held.ParcelId, held.ParcelTitle,
        new HeldFollowView(held.Flow, held.FollowedFlowRunId, held.Failure, held.FailedAt, held.Retry));

    public static HeldView From(HeldParcelEntry held) => new(
        ParcelKind, held.Project, held.ParcelId, held.ParcelTitle, null,
        new HeldParcelView(
            held.Stage,
            held.Flow,
            [.. held.Refusing.Select(HeldBlockerView.From)],
            [.. held.StillOpen],
            held.Reason,
            held.Lever,
            held.HeldAt));
}

/// <summary>
/// A parcel held at its entry into a stage: the stage it entered, the flow that stage binds, which did not start, each
/// blocker the trigger loop judged will not release it, the ids of the entry's other blockers this node's record does
/// not hold as closed when the query is answered, why it is held, what a person acts on to release it (start the
/// bound flow by hand, or close the parcel), and when the hold was recorded.
/// </summary>
public sealed record HeldParcelView(
    string Stage,
    string Flow,
    IReadOnlyList<HeldBlockerView> NotReleasing,
    IReadOnlyList<Guid> StillOpen,
    string Reason,
    string Lever,
    DateTimeOffset HeldAt);

/// <summary>
/// A blocker that will not release the parcel it blocks: its id, the resolution it closed with, the hash of the type
/// version its record names, whether this node holds that version, and a sentence saying why it does not release.
/// </summary>
public sealed record HeldBlockerView(
    Guid ParcelId,
    string Resolution,
    string TypeHash,
    bool TypeVersionHeld,
    string Why)
{
    public static HeldBlockerView From(RefusingBlocker blocker) => new(
        blocker.Id, blocker.Resolution, blocker.TypeHash, blocker.TypeName is not null, blocker.Why);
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
