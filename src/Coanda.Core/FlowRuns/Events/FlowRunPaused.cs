namespace Coanda.Core.FlowRuns.Events;

/// <summary>
/// A flow run stopped to wait for a person; <paramref name="Lever"/> is what that person acts on to
/// resume it. An agent step that paused without an answer records the <paramref name="Usage"/> its
/// attempts reported, since what they cost counts against the budget as an answer's cost does. A
/// pause a system step answered is the outcome of its dispatch, which <paramref name="DispatchId"/>
/// names; any other pause, a person's among them, carries none and leaves a dispatch it finds held.
/// An agent step that paused because it gave no valid answer after its retry records the
/// <see cref="FileHash"/> of its session's prompt and transcript, as an answer does, in
/// <paramref name="PromptHash"/> and <paramref name="TranscriptHash"/>; every other pause, and one
/// recorded before they were carried, has neither.
/// <paramref name="Group"/> names the group step the flow run paused at, or is null, and then left out of the stored event, when it paused anywhere else; a build without groups refuses a pause at a group rather than fold it.
/// </summary>
public sealed record FlowRunPaused(
    Guid FlowRunId,
    string Reason,
    string Lever,
    string PausedBy,
    DateTimeOffset PausedAt,
    Measurement? Usage = null,
    Guid? DispatchId = null,
    string? PromptHash = null,
    string? TranscriptHash = null,
    string? Group = null);
