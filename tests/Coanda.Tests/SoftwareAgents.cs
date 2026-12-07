using Coanda.Core.Agents;

namespace Coanda.Tests;

/// <summary>
/// The software module's eight agents, read from its definitions folder: the seven a flow's agent steps run,
/// build, reviewer-adversarial, reviewer-conformance, fix, discovery, refine, and reviewer-assigned, and the window, the recipe
/// <c>coa window launch</c> starts a project's window from, which no agent step runs.
/// </summary>
public static class SoftwareAgents
{
    public static readonly AgentDefinition Build = AgentDefinition.FromJson(SoftwareDefinitions.Read("agents", "build"));

    public static readonly AgentDefinition ReviewerAdversarial = AgentDefinition.FromJson(SoftwareDefinitions.Read("agents", "reviewer-adversarial"));

    public static readonly AgentDefinition ReviewerConformance = AgentDefinition.FromJson(SoftwareDefinitions.Read("agents", "reviewer-conformance"));

    public static readonly AgentDefinition Fix = AgentDefinition.FromJson(SoftwareDefinitions.Read("agents", "fix"));

    public static readonly AgentDefinition Discovery = AgentDefinition.FromJson(SoftwareDefinitions.Read("agents", "discovery"));

    public static readonly AgentDefinition Refine = AgentDefinition.FromJson(SoftwareDefinitions.Read("agents", "refine"));

    /// <summary>The confined reviewer the review-on-assignment flow runs on a pull request it did not build.</summary>
    public static readonly AgentDefinition ReviewerAssigned = AgentDefinition.FromJson(SoftwareDefinitions.Read("agents", "reviewer-assigned"));

    public static readonly AgentDefinition Window = AgentDefinition.FromJson(SoftwareDefinitions.Read("agents", "window"));

    /// <summary>The seven agents a flow's agent steps run, each answering with one JSON document its answer schema reads.</summary>
    public static readonly IReadOnlyList<AgentDefinition> Steps = [Build, ReviewerAdversarial, ReviewerConformance, Fix, Discovery, Refine, ReviewerAssigned];

    /// <summary>Every agent the module ships: <see cref="Steps"/>, then <see cref="Window"/>.</summary>
    public static readonly IReadOnlyList<AgentDefinition> All = [.. Steps, Window];

    /// <summary>The vendor the build agent's model names.</summary>
    public static string Vendor => Build.Model.Vendor;

    /// <summary>The sentence the build agent's rules open with, which sends the agent to the repository's AGENTS.md and CLAUDE.md.</summary>
    public static string ProjectGuidance => Build.Persona.Rules[..(Build.Persona.Rules.IndexOf(". ", StringComparison.Ordinal) + 1)];

    /// <summary>
    /// The sentences the build agent's rules close with, which say where the project's decisions and lessons are in
    /// its context, that only one at stage recorded binds, and what a source line saying the type is not present means.
    /// The discovery, fix, and conformance reviewer agents close their rules with the same sentences.
    /// </summary>
    public static string ProjectRecord => Build.Persona.Rules[Build.Persona.Rules.IndexOf(ProjectRecordOpening, StringComparison.Ordinal)..];

    /// <summary>The words <see cref="ProjectRecord"/> opens with.</summary>
    public const string ProjectRecordOpening = "Your context lists the project's decisions and lessons";
}
