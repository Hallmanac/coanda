using Coanda.Core.FlowRuns;
using Coanda.Core.Parcels;

namespace Coanda.Daemon.Executors;

/// <summary>
/// What a step's sources of the newer kinds read from this node's record, gathered in the step's
/// project before <see cref="ContextAssembler.Assemble"/> renders them, so the rendering stays a pure
/// function of what was read. Each member holds only what a source the step declares needs; a step
/// whose sources name only steps reads <see cref="None"/>. A derived source's list is not read here: it
/// comes from the derive-parcels results on the flow run's own visits, every parcel id they name, each
/// once, in derive order, of which the source lists the most recently derived up to its limit (the type
/// source's default of 50 when it declares none) after a line counting the earlier ones left out. Only
/// those listed parcels are read (<see cref="DerivedParcels"/>); a listed one the record does not hold
/// renders as one line saying so, and a flow run that derived nothing as one line saying that.
/// </summary>
/// <param name="FlowRuns">Every flow run on the step's parcel, the current one included, in the order <c>FlowRunService.ListAsync</c> returns them.</param>
/// <param name="Parcels">The project's parcels, read when a type source's type resolves.</param>
/// <param name="ResolvedTypes">The type names the step's type sources name that resolve for the project, compared without regard to case.</param>
/// <param name="OriginParcel">The parcel the step's parcel's derived-from relation names, or null when it is not in this node's record or not read.</param>
/// <param name="OriginFlowRun">The flow run that relation names, or null when it names none, it is not in this node's record, or it was not read.</param>
public sealed record SourceReads(
    IReadOnlyList<FlowRun> FlowRuns,
    IReadOnlyList<Parcel> Parcels,
    IReadOnlySet<string> ResolvedTypes,
    Parcel? OriginParcel,
    FlowRun? OriginFlowRun)
{
    /// <summary>
    /// What each session source the step declares read, keyed by the source's position among the
    /// step's sources counting from 1; empty when it declares none.
    /// </summary>
    public IReadOnlyDictionary<int, KeptSessionRead> Sessions { get; init; } = new Dictionary<int, KeptSessionRead>();

    /// <summary>
    /// The parcels a derived source lists (<see cref="ContextAssembler.DerivedListed"/>) that this node's
    /// record holds within the step's project, by id; a listed id it lacks renders as not in the record.
    /// Empty when the step declares no derived source.
    /// </summary>
    public IReadOnlyDictionary<Guid, Parcel> DerivedParcels { get; init; } = new Dictionary<Guid, Parcel>();

    /// <summary>
    /// The session folder the step's spawn writes its files into, where each session source's copies are given:
    /// <see cref="SessionFolder.Root"/> for an agent step that is no group's member, a folder of its own for a member.
    /// </summary>
    public SessionFolder Folder { get; init; } = SessionFolder.Root;

    /// <summary>Nothing read: what a step whose sources name only steps needs.</summary>
    public static SourceReads None { get; } = new([], [], new HashSet<string>(StringComparer.OrdinalIgnoreCase), null, null);
}
