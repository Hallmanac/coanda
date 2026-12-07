using System.Text.Json;

namespace Coanda.Core.FlowRuns.Events;

/// <summary>
/// Every member of the visit to the group step <paramref name="Step"/> answered, and the group recorded the
/// <paramref name="Result"/> the interpreter joined from their answers, which its transitions route on.
/// </summary>
public sealed record GroupJoined(
    Guid FlowRunId,
    string Step,
    JsonElement Result,
    DateTimeOffset JoinedAt);
