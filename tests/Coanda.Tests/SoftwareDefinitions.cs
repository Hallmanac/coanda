using System.Text.Json;
using Coanda.Core.Definitions;
using Coanda.Core.Triggers;
using Coanda.Daemon.Modules;
using Coanda.Sdk.Contract;
using Coanda.Tests.Sdk;

namespace Coanda.Tests;

/// <summary>
/// The software module's manifest and definitions, read from the JSON files in its project, the
/// files the daemon imports at start: <see cref="SoftwareTypes"/>, <see cref="SoftwareFlows"/>, and
/// <see cref="SoftwareAgents"/> hold the definitions those files describe, and <see cref="Triggers"/> its triggers.
/// The lists are read each time, since those types read their files through this one.
/// </summary>
public static class SoftwareDefinitions
{
    /// <summary>The software module's project, which holds its <c>module.json</c> and definitions folder.</summary>
    public static string ProjectPath { get; } = RepositoryFiles.PathOf("src/Coanda.Modules.Software");

    public static ModuleManifest Manifest { get; } =
        JsonSerializer.Deserialize<ModuleManifest>(File.ReadAllText(Path.Combine(ProjectPath, ModuleArtifact.ManifestFile)), ModuleJson.Options)
        ?? throw new InvalidOperationException("The software module's manifest is empty.");

    /// <summary>The module's parcel types, as module definitions.</summary>
    public static IReadOnlyList<ModuleDefinition> ParcelTypes => [.. SoftwareTypes.All.Select(ModuleDefinition.FromParcelType)];

    /// <summary>The module's flows, as module definitions.</summary>
    public static IReadOnlyList<ModuleDefinition> Flows => [.. SoftwareFlows.All.Select(ModuleDefinition.FromFlow)];

    /// <summary>The module's agents, as module definitions.</summary>
    public static IReadOnlyList<ModuleDefinition> Agents => [.. SoftwareAgents.All.Select(ModuleDefinition.FromAgent)];

    /// <summary>
    /// The module's triggers, as module definitions: one starts the rebase flow on the parcel a moved base names,
    /// the courier creates a window delivery and starts the courier flow on it for each pause, and one creates a
    /// review parcel and starts review-on-assignment on it for each admitted review request.
    /// </summary>
    public static IReadOnlyList<ModuleDefinition> Triggers =>
        [ModuleDefinition.FromTrigger(CourierOnAttention), ModuleDefinition.FromTrigger(RebaseOnBaseMoved), ModuleDefinition.FromTrigger(ReviewOnReviewRequested)];

    /// <summary>The module's trigger on <c>software/base-moved</c>, read from its triggers folder.</summary>
    public static TriggerDefinition RebaseOnBaseMoved => TriggerDefinition.FromJson(Read("triggers", "rebase-on-base-moved"));

    /// <summary>The module's trigger on <c>software/review-requested</c>, read from its triggers folder.</summary>
    public static TriggerDefinition ReviewOnReviewRequested => TriggerDefinition.FromJson(Read("triggers", "review-on-review-requested"));

    /// <summary>The module's trigger on <c>attention</c>, the courier, read from its triggers folder.</summary>
    public static TriggerDefinition CourierOnAttention => TriggerDefinition.FromJson(Read("triggers", "courier-on-attention"));

    /// <summary>Every definition the module brings, in the order the daemon imports them.</summary>
    public static IReadOnlyList<ModuleDefinition> All => [.. ParcelTypes, .. Flows, .. Agents, .. Triggers];

    /// <summary><paramref name="definitions"/> as the software module brings them, at the version its manifest names.</summary>
    public static ModuleArtifact Artifact(IEnumerable<ModuleDefinition> definitions) =>
        ModuleArtifact.Of(Manifest.Name, Manifest.Version, definitions);

    /// <summary>The text of the definition file <paramref name="name"/> in the kind folder <paramref name="folder"/>.</summary>
    public static string Read(string folder, string name) =>
        File.ReadAllText(Path.Combine(ProjectPath, ModuleArtifact.DefinitionsFolder, folder, $"{name}.json"));
}
