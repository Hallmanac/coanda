using System.Text.Json;
using Coanda.Core.Definitions;
using Coanda.Core.Types;
using Coanda.Daemon.Modules;
using Coanda.Sdk.Contract;
using Coanda.Tests.Sdk;

namespace Coanda.Tests;

/// <summary>
/// The record module's manifest and its two parcel types, read from the JSON files in its project, the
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

    /// <summary>Every definition the module brings: its two parcel types.</summary>
    public static IReadOnlyList<ModuleDefinition> All => [ModuleDefinition.FromParcelType(Decision), ModuleDefinition.FromParcelType(Lesson)];

    /// <summary>The text of the definition file <paramref name="name"/> in the kind folder <paramref name="folder"/>.</summary>
    public static string Read(string folder, string name) =>
        File.ReadAllText(Path.Combine(ProjectPath, ModuleArtifact.DefinitionsFolder, folder, $"{name}.json"));
}
