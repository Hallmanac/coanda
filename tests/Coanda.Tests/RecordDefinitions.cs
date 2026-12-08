using System.Text.Json;
using Coanda.Core.Agents;
using Coanda.Core.Definitions;
using Coanda.Core.Flows;
using Coanda.Core.Triggers;
using Coanda.Core.Types;
using Coanda.Daemon.Modules;
using Coanda.Sdk.Contract;
using Coanda.Tests.Sdk;

namespace Coanda.Tests;

/// <summary>
/// The record module's manifest and its definitions, read from the JSON files in its project, the
/// files the daemon imports at start. The module has no code, so these files are all it is.
/// </summary>
public static class RecordDefinitions
{
    /// <summary>The record module's project, which holds its <c>module.json</c> and definitions folder.</summary>
    public static string ProjectPath { get; } = RepositoryFiles.PathOf("src/Coanda.Modules.Record");

    public static ModuleManifest Manifest { get; } =
        JsonSerializer.Deserialize<ModuleManifest>(File.ReadAllText(Path.Combine(ProjectPath, ModuleArtifact.ManifestFile)), ModuleJson.Options)
        ?? throw new InvalidOperationException("The record module's manifest is empty.");

    /// <summary>The <c>decision</c> type, read from its file.</summary>
    public static ParcelType Decision => ParcelType.FromJson(Read("types", "decision"));

    /// <summary>The <c>lesson</c> type, read from its file.</summary>
    public static ParcelType Lesson => ParcelType.FromJson(Read("types", "lesson"));

    /// <summary>The <c>distillation</c> type, read from its file.</summary>
    public static ParcelType Distillation => ParcelType.FromJson(Read("types", "distillation"));

    /// <summary>The <c>distill</c> flow, read from its file.</summary>
    public static Flow Distill => Flow.FromJson(Read("flows", "distill"));

    /// <summary>The <c>distill</c> agent, read from its file.</summary>
    public static AgentDefinition DistillAgent => AgentDefinition.FromJson(Read("agents", "distill"));

    /// <summary>The trigger that starts the <c>distill</c> flow at the end of a task's build flow run, read from its file.</summary>
    public static TriggerDefinition DistillOnBuildEnd => TriggerDefinition.FromJson(Read("triggers", "distill-on-build-end"));

    /// <summary>The distill step's gate's lever, as the shipped flow holds it.</summary>
    public static string DistillGateLever =>
        Distill.Step("gate")?.Arguments["lever"].GetString() ?? throw new InvalidOperationException("The distill flow has no gate lever.");

    /// <summary>Every definition the module brings: its three parcel types, the distill flow, its agent, and its trigger.</summary>
    public static IReadOnlyList<ModuleDefinition> All =>
    [
        ModuleDefinition.FromParcelType(Decision),
        ModuleDefinition.FromParcelType(Distillation),
        ModuleDefinition.FromParcelType(Lesson),
        ModuleDefinition.FromFlow(Distill),
        ModuleDefinition.FromAgent(DistillAgent),
        ModuleDefinition.FromTrigger(DistillOnBuildEnd),
    ];

    /// <summary>The text of the definition file <paramref name="name"/> in the kind folder <paramref name="folder"/>.</summary>
    public static string Read(string folder, string name) =>
        File.ReadAllText(Path.Combine(ProjectPath, ModuleArtifact.DefinitionsFolder, folder, $"{name}.json"));
}
