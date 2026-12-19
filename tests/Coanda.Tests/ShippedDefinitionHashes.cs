using Coanda.Core.Definitions;

namespace Coanda.Tests;

/// <summary>
/// The current content hash of every definition the software, record, and evals modules ship, one entry each,
/// naming the definition's kind, its name, and the module that ships it. This is the one place a test states a
/// shipped definition's current hash: a test that pins one reads it from here, and
/// <see cref="Core.ShippedDefinitionHashesTests"/> holds the table against the shipped definitions. A change to a
/// shipped definition edits its entry here; the hashes its earlier versions had stay pinned beside the tests of
/// those versions (<see cref="Core.PreviousFlows"/>, <see cref="Core.PreviousAgents"/>, <see cref="Core.PreviousTypes"/>).
/// </summary>
public static class ShippedDefinitionHashes
{
    private const string Software = "software";

    private const string Record = "record";

    private const string Evals = "evals";

    /// <summary>One shipped definition: its kind, its name, the module that ships it, and its current content hash.</summary>
    public sealed record Entry(DefinitionKind Kind, string Name, string Module, string Hash);

    /// <summary>Every shipped definition's entry, by module, then kind, as each module's definitions folder lists them.</summary>
    public static IReadOnlyList<Entry> All { get; } =
    [
        new(DefinitionKind.ParcelType, "idea", Software, "ba8ba31be0a921be"),
        new(DefinitionKind.ParcelType, "review", Software, "be27e48b6741c3c1"),
        new(DefinitionKind.ParcelType, "task", Software, "49dcf001fe68dc79"),
        new(DefinitionKind.ParcelType, "window-delivery", Software, "d12a452ded141b5b"),
        new(DefinitionKind.Flow, "build", Software, "c6dd9bb5e57de3cd"),
        new(DefinitionKind.Flow, "courier", Software, "f2c6797c8d7b1dcb"),
        new(DefinitionKind.Flow, "discovery", Software, "4be87533509f5488"),
        new(DefinitionKind.Flow, "merge", Software, "daf95e36659622d6"),
        new(DefinitionKind.Flow, "rebase", Software, "fcea4a4c035a0144"),
        new(DefinitionKind.Flow, "refine", Software, "dc2c3612e7123a61"),
        new(DefinitionKind.Flow, "review-on-assignment", Software, "632359b350bf4f4e"),
        new(DefinitionKind.Agent, "build", Software, "c90aa95f4f6553cc"),
        new(DefinitionKind.Agent, "challenger", Software, "553f3d84694d6a76"),
        new(DefinitionKind.Agent, "discovery", Software, "d49367b45706d281"),
        new(DefinitionKind.Agent, "fix", Software, "0baad9fa364f3d0a"),
        new(DefinitionKind.Agent, "refine", Software, "19cd15945ec16dfe"),
        new(DefinitionKind.Agent, "reviewer-adversarial", Software, "a5fbd8ce72c1234e"),
        new(DefinitionKind.Agent, "reviewer-assigned", Software, "fd3f81be2003cf3e"),
        new(DefinitionKind.Agent, "reviewer-conformance", Software, "374e1216c3d1c2dc"),
        new(DefinitionKind.Agent, "reviewer-security", Software, "1555220cd01a7921"),
        new(DefinitionKind.Agent, "window", Software, "d136541a3e7060c1"),
        new(DefinitionKind.Trigger, "courier-on-attention", Software, "68ccd14739654178"),
        new(DefinitionKind.Trigger, "rebase-on-base-moved", Software, "a206f63bacc89ce3"),
        new(DefinitionKind.Trigger, "review-on-review-requested", Software, "1a4b1b0e246b2858"),
        new(DefinitionKind.ParcelType, "decision", Record, "a39649b5102b7b29"),
        new(DefinitionKind.ParcelType, "distillation", Record, "05a1997cc1bc44d1"),
        new(DefinitionKind.ParcelType, "lesson", Record, "c61c50dacf582721"),
        new(DefinitionKind.Flow, "distill", Record, "95dbe3d50829251d"),
        new(DefinitionKind.Agent, "distill", Record, "11026ccf1be354b0"),
        new(DefinitionKind.Trigger, "distill-on-build-end", Record, "2da831d671071398"),
        new(DefinitionKind.ParcelType, "evaluation", Evals, "6c135858807159b8"),
        new(DefinitionKind.Flow, "judge", Evals, "c10bad5b8ed7ff96"),
        new(DefinitionKind.Agent, "judge", Evals, "79ea31495e252f86"),
        new(DefinitionKind.Trigger, "judge-on-end", Evals, "ccd804385279a3d1"),
    ];

    /// <summary>
    /// The current hash of the shipped definition of <paramref name="kind"/> named <paramref name="name"/>; no two
    /// modules may ship one kind and name, so the pair names one entry.
    /// </summary>
    public static string Of(DefinitionKind kind, string name) =>
        All.SingleOrDefault(e => e.Kind == kind && e.Name == name)?.Hash
        ?? throw new InvalidOperationException($"No shipped {kind} named '{name}' has an entry in the table of shipped definition hashes.");

    /// <summary>The entries of the definitions the module named <paramref name="module"/> ships.</summary>
    public static IReadOnlyList<Entry> OfModule(string module) => [.. All.Where(e => e.Module == module)];
}
