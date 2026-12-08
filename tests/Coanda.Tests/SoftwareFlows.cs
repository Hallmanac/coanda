using Coanda.Core.Flows;

namespace Coanda.Tests;

/// <summary>
/// The software module's flows, build, merge, rebase, discovery, review on assignment, refine, and courier, read from its
/// definitions folder, with the merge flow's caps as that flow's transitions declare them.
/// </summary>
public static class SoftwareFlows
{
    public static readonly Flow Build = Flow.FromJson(SoftwareDefinitions.Read("flows", "build"));

    public static readonly Flow Merge = Flow.FromJson(SoftwareDefinitions.Read("flows", "merge"));

    public static readonly Flow Rebase = Flow.FromJson(SoftwareDefinitions.Read("flows", "rebase"));

    public static readonly Flow Discovery = Flow.FromJson(SoftwareDefinitions.Read("flows", "discovery"));

    public static readonly Flow ReviewOnAssignment = Flow.FromJson(SoftwareDefinitions.Read("flows", "review-on-assignment"));

    public static readonly Flow Refine = Flow.FromJson(SoftwareDefinitions.Read("flows", "refine"));

    public static readonly Flow Courier = Flow.FromJson(SoftwareDefinitions.Read("flows", "courier"));

    public static readonly IReadOnlyList<Flow> All = [Build, Merge, Rebase, Discovery, ReviewOnAssignment, Refine, Courier];

    /// <summary>The lever the discovery flow's gate pauses with, written out here so a test holds the file to this exact text.</summary>
    public const string DiscoveryGateLever =
        "Read the discovery step's answer with coa flow-run show first. Then run coa flow-run resume with --answer pursue to derive the tasks that answer lists, which closes the idea as split once they are derived and starts one refine flow run per derived task at once, or with --answer stop to end the flow run with nothing derived, which closes the idea as concluded. A closed idea cannot be reopened.";

    /// <summary>The visit cap on the gated merge's pending lap: how many visits to it can answer pending or behind and go round again.</summary>
    public static int MergePendingCap => MergeCap("pending");

    /// <summary>How many visits beyond the pending cap the gated merge's merged transition allows, so a resume can still end the flow run with a merge.</summary>
    public static int MergeResumes => MergeCap("merged") - MergePendingCap;

    public static Flow? Find(string name) =>
        All.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));

    private static int MergeCap(string verdict) =>
        (Merge.Step("gated-merge") ?? throw new InvalidOperationException("The merge flow has no gated-merge step."))
            .Transitions.Single(t => t.Value.GetString() == verdict).VisitCap;
}
