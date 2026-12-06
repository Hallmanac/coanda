namespace Coanda.Daemon.Attention;

/// <summary>
/// One thing on this node that needs a person, as the attention query gives it. Most are paused flow runs this
/// node started: where each is, what it runs on, the step it paused on, why it paused, what a person acts on to
/// resume it, and when its latest pause was recorded. The rest are held parcels
/// (<see cref="Triggers.HeldParcel"/>), which have no flow run, so <see cref="FlowRunId"/> is null and
/// <see cref="Step"/> is empty: <see cref="FlowName"/> is the flow their stage binds, the reason names the
/// blocker that will not release them, the lever says how a person releases them, and <see cref="PausedAt"/>
/// is when the hold was recorded.
/// </summary>
public sealed record AttentionEntry(
    string Project,
    Guid? FlowRunId,
    Guid ParcelId,
    string ParcelTitle,
    string FlowName,
    string Step,
    string Reason,
    string Lever,
    DateTimeOffset PausedAt);
