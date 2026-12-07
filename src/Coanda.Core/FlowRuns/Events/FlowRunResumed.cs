namespace Coanda.Core.FlowRuns.Events;

/// <summary>
/// A person resumed a paused flow run. <see cref="Answer"/> is the trimmed answer the person gave for
/// the step the resume landed on, or null when the resume gave none; a resumed event recorded before
/// resumes carried answers reads with none.
/// <paramref name="Group"/> names the group step the flow run was resumed at, or is null, and then left out of the stored event, when it was resumed anywhere else; a build without groups refuses a resume at a group rather than fold it.
/// </summary>
public sealed record FlowRunResumed(
    Guid FlowRunId,
    string ResumedBy,
    string Note,
    DateTimeOffset ResumedAt,
    string? Answer = null,
    string? Group = null);
