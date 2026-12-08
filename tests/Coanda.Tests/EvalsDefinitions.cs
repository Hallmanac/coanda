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
/// The evals module's manifest and its four definitions, read from the JSON files in its project, the files
/// the daemon imports at start. The module has no code, so these files are all it is.
/// </summary>
public static class EvalsDefinitions
{
    /// <summary>The evals module's project, which holds its <c>module.json</c> and definitions folder.</summary>
    public static string ProjectPath { get; } = RepositoryFiles.PathOf("src/Coanda.Modules.Evals");

    public static ModuleManifest Manifest { get; } =
        JsonSerializer.Deserialize<ModuleManifest>(File.ReadAllText(Path.Combine(ProjectPath, ModuleArtifact.ManifestFile)), ModuleJson.Options)
        ?? throw new InvalidOperationException("The evals module's manifest is empty.");

    /// <summary>The <c>evaluation</c> type, read from its file.</summary>
    public static ParcelType Evaluation => ParcelType.FromJson(Read("types", "evaluation"));

    /// <summary>The <c>judge</c> agent, read from its file.</summary>
    public static AgentDefinition JudgeAgent => AgentDefinition.FromJson(Read("agents", "judge"));

    /// <summary>The <c>judge</c> flow, read from its file.</summary>
    public static Flow JudgeFlow => Flow.FromJson(Read("flows", "judge"));

    /// <summary>The trigger that starts the <c>judge</c> flow at the end of a <c>build</c> flow run, read from its file.</summary>
    public static TriggerDefinition JudgeOnEnd => TriggerDefinition.FromJson(Read("triggers", "judge-on-end"));

    /// <summary>Every definition the module brings, in the order its artifact reads them: types, flows, agents, then triggers.</summary>
    public static IReadOnlyList<ModuleDefinition> All =>
    [
        ModuleDefinition.FromParcelType(Evaluation),
        ModuleDefinition.FromFlow(JudgeFlow),
        ModuleDefinition.FromAgent(JudgeAgent),
        ModuleDefinition.FromTrigger(JudgeOnEnd),
    ];

    /// <summary>The text of the definition file <paramref name="name"/> in the kind folder <paramref name="folder"/>.</summary>
    public static string Read(string folder, string name) =>
        File.ReadAllText(Path.Combine(ProjectPath, ModuleArtifact.DefinitionsFolder, folder, $"{name}.json"));
}
