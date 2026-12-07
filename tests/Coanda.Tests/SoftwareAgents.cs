using Coanda.Core.Agents;

namespace Coanda.Tests;

/// <summary>
/// The software module's seven agents, read from its definitions folder: the six a flow's agent steps run,
/// build, reviewer-adversarial, reviewer-conformance, fix, discovery, and refine, and the window, the recipe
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

    public static readonly AgentDefinition Window = AgentDefinition.FromJson(SoftwareDefinitions.Read("agents", "window"));

    /// <summary>The six agents a flow's agent steps run, each answering with one JSON document its answer schema reads.</summary>
    public static readonly IReadOnlyList<AgentDefinition> Steps = [Build, ReviewerAdversarial, ReviewerConformance, Fix, Discovery, Refine];

    /// <summary>Every agent the module ships: <see cref="Steps"/>, then <see cref="Window"/>.</summary>
    public static readonly IReadOnlyList<AgentDefinition> All = [.. Steps, Window];

    /// <summary>The vendor the build agent's model names.</summary>
    public static string Vendor => Build.Model.Vendor;

    /// <summary>The sentence the build agent's rules open with, which sends the agent to the repository's AGENTS.md and CLAUDE.md.</summary>
    public static string ProjectGuidance => Build.Persona.Rules[..(Build.Persona.Rules.IndexOf(". ", StringComparison.Ordinal) + 1)];
}
