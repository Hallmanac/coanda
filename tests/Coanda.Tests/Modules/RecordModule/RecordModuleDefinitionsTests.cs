using Coanda.Cli;
using Coanda.Core.Definitions;
using Coanda.Core.Parcels;
using Coanda.Core.Types;
using Coanda.Daemon.Modules;
using Coanda.Sdk.Contract;
using Coanda.Tests.Sdk;
using Coanda.Tests.Sdk.Contract;
using NJsonSchema;

namespace Coanda.Tests.Modules.RecordModule;

/// <summary>
/// The record module is a <c>module.json</c> the contract's manifest schema accepts and a definitions folder
/// holding the <c>decision</c> and <c>lesson</c> parcel types and the distill definitions
/// (<see cref="DistillDefinitionsTests"/>), with no code of its own. A
/// decision or lesson in force sits in <c>recorded</c>, a live stage, so a type source reads it, and closing
/// it is what takes it out of every agent's context.
/// </summary>
public sealed class RecordModuleDefinitionsTests
{
    [Fact]
    public void The_manifest_validates_against_the_contracts_manifest_schema_and_mirrors_the_software_manifest()
    {
        JsonSchema schema = ModuleSchemas.Load("manifest.schema.json");

        string manifest = File.ReadAllText(Path.Combine(RecordDefinitions.ProjectPath, ModuleArtifact.ManifestFile));

        Assert.Empty(schema.Validate(manifest));
        ModuleManifest record = RecordDefinitions.Manifest;
        Assert.Equal((ModuleComposition.RecordModule, ModuleApi.Version), (record.Name, record.ModuleApiVersion));
        Assert.Equal(["Coanda.Modules.Record"], record.Start);
        Assert.Equal(
            (SoftwareDefinitions.Manifest.SourceUrl, SoftwareDefinitions.Manifest.SourceCommit),
            (record.SourceUrl, record.SourceCommit));
    }

    [Fact]
    public async Task The_definitions_folder_holds_the_record_and_distill_definitions_and_no_skill()
    {
        ModuleArtifact artifact = await ModuleArtifact.ReadAsync(RecordDefinitions.ProjectPath, CancellationToken.None);

        Assert.Equal((RecordDefinitions.Manifest.Name, RecordDefinitions.Manifest.Version), (artifact.Module, artifact.Version));
        Assert.Equal(
            [
                (DefinitionKind.ParcelType, "decision"),
                (DefinitionKind.ParcelType, "distillation"),
                (DefinitionKind.ParcelType, "lesson"),
                (DefinitionKind.Flow, "distill"),
                (DefinitionKind.Agent, "distill"),
                (DefinitionKind.Trigger, "distill-on-build-end"),
            ],
            artifact.Definitions.Select(d => (d.Definition.Kind, d.Definition.Name)));
        Assert.Equal(
            RecordDefinitions.All.Select(d => (d.Kind, d.Name, d.ContentHash)),
            artifact.Definitions.Select(d => (d.Definition.Kind, d.Definition.Name, d.Definition.ContentHash)));
        Assert.All(artifact.Definitions, d => Assert.Equal($"{d.Definition.Name}.json", Path.GetFileName(d.File)));
        Assert.Empty(artifact.Skills);
        Assert.Equal(
            ["agents", "flows", "triggers", "types"],
            Directory.EnumerateDirectories(Path.Combine(RecordDefinitions.ProjectPath, ModuleArtifact.DefinitionsFolder)).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task The_build_copies_the_manifest_and_definitions_beside_the_daemon_where_it_reads_them()
    {
        ModuleArtifact copied = await ModuleArtifact.ReadAsync(ModuleComposition.RecordModulePath, CancellationToken.None);
        ModuleArtifact source = await ModuleArtifact.ReadAsync(RecordDefinitions.ProjectPath, CancellationToken.None);

        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "modules", "record"), ModuleComposition.RecordModulePath);
        Assert.Equal((source.Module, source.Version), (copied.Module, copied.Version));
        Assert.Equal(source.Definitions.Select(d => d.Definition), copied.Definitions.Select(d => d.Definition));
    }

    /// <summary>
    /// The one C# file in the module's folder is the import script, a file-based app a person runs, which the
    /// project file removes from its compilation and its output, so the module compiles no code and the build
    /// copies no script beside <c>coa</c>.
    /// </summary>
    [Fact]
    public void The_module_has_no_code_of_its_own()
    {
        string project = RecordDefinitions.ProjectPath;
        string projectFile = File.ReadAllText(Path.Combine(project, "Coanda.Modules.Record.csproj"));

        Assert.Equal(
            [Path.Combine("scripts", "import-hall9k.cs")],
            Directory.EnumerateFiles(project, "*.cs", SearchOption.AllDirectories)
                .Select(file => Path.GetRelativePath(project, file))
                .Where(file => !file.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part is "bin" or "obj")));
        Assert.Contains("<Compile Remove=\"scripts/**\" />", projectFile, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFiles(AppContext.BaseDirectory, "import-hall9k.cs", SearchOption.AllDirectories));
    }

    [Fact]
    public void A_new_project_is_not_switched_on_for_the_record_module_unless_the_node_configuration_names_it()
    {
        Assert.DoesNotContain(ModuleComposition.RecordModule, ModuleComposition.DefaultModules);
    }

    [Fact]
    public void A_decision_is_proposed_or_recorded_moves_from_proposed_to_recorded_and_closes_superseded_or_withdrawn()
    {
        ParcelType decision = RecordDefinitions.Decision;

        decision.Validate(GateSet.Shipped.Names);
        Assert.Equal("decision", decision.Name);
        Assert.Equal(["proposed", "recorded", "paused", "closed"], decision.Stages);
        Assert.Equal(["proposed", "recorded"], decision.EntryStages);
        Assert.Equal("paused", decision.PausedStage);
        Assert.Equal("closed", decision.TerminalStage);
        Assert.Equal(["superseded", "withdrawn"], decision.Resolutions);
        Assert.Equal(["proposed"], decision.Moves.Keys);
        Assert.Equal(["recorded"], decision.Moves["proposed"]);
        Assert.Equal(
            [("claim", FieldKinds.Text), ("origin-incident", FieldKinds.Text), ("provenance", FieldKinds.Text), ("original-id", FieldKinds.Text), ("original-date", FieldKinds.Text)],
            decision.Fields.Select(f => (f.Name, f.Kind)));
        AssertBindsNothingAndRequiresNothing(decision);
    }

    [Fact]
    public void A_lesson_is_recorded_and_closes_superseded_or_retired()
    {
        ParcelType lesson = RecordDefinitions.Lesson;

        lesson.Validate(GateSet.Shipped.Names);
        Assert.Equal("lesson", lesson.Name);
        Assert.Equal(["recorded", "paused", "closed"], lesson.Stages);
        Assert.Equal(["recorded"], lesson.EntryStages);
        Assert.Equal("paused", lesson.PausedStage);
        Assert.Equal("closed", lesson.TerminalStage);
        Assert.Equal(["superseded", "retired"], lesson.Resolutions);
        Assert.Empty(lesson.Moves);
        Assert.Equal(
            [("lesson", FieldKinds.Text), ("provenance", FieldKinds.Text), ("original-id", FieldKinds.Text), ("original-date", FieldKinds.Text)],
            lesson.Fields.Select(f => (f.Name, f.Kind)));
        AssertBindsNothingAndRequiresNothing(lesson);
    }

    /// <summary>
    /// The type binds no flow and no gate, derives nothing, releases nothing, and every field is optional and
    /// unowned, so a parcel of it reaches any stage with no flow and no field set.
    /// </summary>
    private static void AssertBindsNothingAndRequiresNothing(ParcelType type)
    {
        Assert.Empty(type.FlowBindings);
        Assert.Empty(type.GateBindings);
        Assert.Empty(type.Derives);
        Assert.Empty(type.ReleasingResolutions);
        Assert.All(type.Fields, f => Assert.Equal(((string?)null, false, 0), (f.Owner, f.Tag, f.RequiredToLeave.Count)));
        Assert.False(type.IsTerminal("recorded"));
    }
}
