using System.Text.Json;
using Coanda.Sdk.Client;

namespace Coanda.Modules.Software.Steps;

/// <summary>
/// Reads the head the review-diff step recorded as the head of its diff in one flow run: the <c>head</c>
/// field of the latest recorded result of a visit to a step whose system step is
/// <see cref="SoftwareSteps.ReviewDiff"/>. The step is matched by the system step it names, never by its
/// step name, because a project's own flows may name it differently. No other flow run is read, since a
/// diff another flow run's reviewers read says nothing about this one's branch.
/// </summary>
public static class ReviewedHead
{
    /// <summary>
    /// The head the latest recorded review-diff result of <paramref name="flowRun"/> carries, or null when
    /// the flow run recorded no review-diff result or the latest carries no head, as the done answer with
    /// only a <c>reason</c> that the step gives when it writes no diff does not. Visits are read in the
    /// order the flow run entered them, so a later visit's result counts over an earlier one's.
    /// </summary>
    public static string? Of(CoreFlowRun flowRun) =>
        flowRun.Steps.LastOrDefault(entry => entry is { Kind: "system-step", Performer: SoftwareSteps.ReviewDiff, Result: not null })?.Result is { ValueKind: JsonValueKind.Object } result
            && result.TryGetProperty("head", out JsonElement head)
            && head.ValueKind == JsonValueKind.String
            && head.GetString() is { Length: > 0 } sha
                ? sha
                : null;
}
