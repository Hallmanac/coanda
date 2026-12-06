using System.Text.Json.Nodes;
using Coanda.Core;
using Coanda.Core.FlowRuns;
using Coanda.Core.Flows;
using Coanda.Core.Parcels;
using Coanda.Daemon.FlowRuns;
using Coanda.Daemon.Parcels;

namespace Coanda.Daemon.SystemSteps;

/// <summary>
/// Waits until every parcel the flow run's own derive-parcels steps created is closed (<see cref="DerivedParcelsWait"/>),
/// and takes no arguments. When every one is closed in this node's record, or the flow run derived none, it answers done
/// at once; otherwise it pauses with how many are still open, and once the flow run is resumed on this visit it answers
/// done whatever the children's state. The trigger loop resumes it when it reads the close of the last open child
/// (<see cref="Triggers.TriggerLoop"/>), and a person's resume ends the wait early.
/// <para>
/// Its done result holds <c>settled</c>: <c>alike</c> when every child closed with the same resolution, which
/// <c>resolution</c> then holds; <c>mixed</c> when every child closed, not all alike; <c>open</c> when it was resumed
/// while a child was still open; and <c>none</c> when the flow run derived nothing. <c>resolution</c> is left out unless
/// <c>settled</c> is <c>alike</c>. <c>children</c> lists each child's <c>id</c>, <c>type</c>, <c>title</c>, and
/// <c>resolution</c>, the resolution null for one still open, and all three null for one this node's record does not
/// hold, which counts as open.
/// </para>
/// </summary>
public sealed class WaitForDerivedParcelsSystemStep(ParcelService parcels, FlowRunService flowRuns) : IFlowSystemStep
{
    /// <summary>The result's member that says how the children settled.</summary>
    public const string SettledMember = "settled";

    /// <summary>The result's member holding the resolution every child closed with, present only when they closed alike.</summary>
    public const string ResolutionMember = "resolution";

    /// <summary>The result's member listing the children.</summary>
    public const string ChildrenMember = "children";

    /// <summary>Every child closed with the same resolution.</summary>
    public const string Alike = "alike";

    /// <summary>Every child closed, not all with the same resolution.</summary>
    public const string Mixed = "mixed";

    /// <summary>The step was resumed while a child was still open.</summary>
    public const string Open = "open";

    /// <summary>The flow run derived no parcel.</summary>
    public const string NoChildren = "none";

    public string Name => CoreSystemSteps.WaitForDerivedParcels;

    /// <summary>The lever of the step's wait pause, which says what a person's resume does.</summary>
    public static string Lever(string step) =>
        $"Resume the flow run to end the wait at step '{step}' with the derived parcels as they stand; it resumes on its own once the last of them closes.";

    public async ValueTask<SystemStepAnswer> DispatchAsync(SystemStepDispatch request, CancellationToken cancellationToken)
    {
        FlowRun flowRun = await flowRuns.ShowAsync(request.Principal, request.Project, request.FlowRunId, cancellationToken)
            ?? throw new DomainException($"No flow run {Ids.Short(request.FlowRunId)} in project '{request.Project}'.");
        IReadOnlyList<Guid> ids = DerivedParcelsWait.Children(flowRun);
        List<(Guid Id, Parcel? Parcel)> children = [];
        foreach (Guid id in ids)
        {
            children.Add((id, await parcels.ShowAsync(request.Principal, request.Project, id, cancellationToken)));
        }

        int open = children.Count(c => c.Parcel is not { IsClosed: true });
        if (open > 0 && !request.Resumed)
        {
            string parcelsOpen = open == 1 ? "1 is" : $"{open} are";
            return new SystemStepAnswer.Paused(
                $"Step '{request.Step.Name}' waits for the {children.Count} parcel(s) this flow run derived to close, and {parcelsOpen} still open.",
                Lever(request.Step.Name));
        }

        string[] resolutions = [.. children.Select(c => c.Parcel?.Resolution ?? string.Empty).Distinct(StringComparer.Ordinal)];
        string settled = (children.Count, open, resolutions.Length) switch
        {
            (0, _, _) => NoChildren,
            (_, > 0, _) => Open,
            (_, _, 1) => Alike,
            _ => Mixed,
        };

        JsonArray listed = [.. children.Select(c => (JsonNode?)new JsonObject
        {
            ["id"] = c.Id.ToString(),
            ["type"] = c.Parcel?.TypeName,
            ["title"] = c.Parcel?.Title,
            ["resolution"] = c.Parcel?.Resolution,
        })];
        return settled == Alike
            ? SystemStepAnswer.DoneWith(Name, (SettledMember, settled), (ResolutionMember, resolutions[0]), (ChildrenMember, listed))
            : SystemStepAnswer.DoneWith(Name, (SettledMember, settled), (ChildrenMember, listed));
    }
}
