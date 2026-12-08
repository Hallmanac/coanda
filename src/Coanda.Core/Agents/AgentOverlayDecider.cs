using Coanda.Core.Agents.Events;
using Coanda.Core.Definitions;
using Coanda.Core.Projects;

namespace Coanda.Core.Agents;

/// <summary>
/// The rules for setting and clearing the overlay that runs one named agent of a project on another model and effort
/// on this node, as pure decisions: the event that records it, or a <see cref="DomainException"/> quoting the rule.
/// The caller has already checked the project's name the way every project command does, and hands in what it read:
/// the project's record, the overlay held now, and the model spec of the published agent resolution returns.
/// </summary>
public static class AgentOverlayDecider
{
    /// <summary>
    /// Sets the overlay of <paramref name="agent"/>, refusing a project with no record, a blank agent name, the
    /// window agent <paramref name="windowAgent"/> named in any case, an agent resolution does not return as published
    /// (<paramref name="published"/> null), and a model or an effort that is empty, holds white space, begins with
    /// a hyphen, or is refused by <paramref name="vendorRefusal"/>, the rule of the executor for the published
    /// agent's vendor, which returns why a value is refused or null when it accepts it. The overlay records the
    /// published agent's vendor and keeps it, and records the agent by the name the caller hands in, which is the
    /// published agent's own name when resolution returns one.
    /// </summary>
    public static AgentOverlaySet Set(
        string project,
        Project? registered,
        AgentOverlay? existing,
        string agent,
        string windowAgent,
        ModelSpec? published,
        string model,
        string effort,
        Func<string, string?> vendorRefusal,
        string setBy,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(vendorRefusal);
        if (registered is null)
        {
            throw new DomainException(ProjectDecider.Unregistered(project));
        }

        string name = RequireAgent(project, agent);
        if (DefinitionResolution.SameName(name, windowAgent))
        {
            throw new DomainException(
                $"Agent '{name}' of project '{project}' is the window agent, which no overlay covers; it runs with its published model spec.");
        }

        if (published is null)
        {
            throw new DomainException(
                $"Resolution does not return '{name}' as a published agent of project '{project}', so no overlay of it was set.");
        }

        RequireValue(name, project, "model", model, vendorRefusal);
        RequireValue(name, project, "effort", effort, vendorRefusal);
        return new AgentOverlaySet(existing?.Id ?? Ids.New(), project, name, published.Vendor, model, effort, setBy, now);
    }

    /// <summary>
    /// Clears the overlay of <paramref name="agent"/>, whether or not resolution still returns the agent; refused only
    /// when the node holds no overlay of it that is set.
    /// </summary>
    public static AgentOverlayCleared Clear(string project, AgentOverlay? existing, string agent, string clearedBy, DateTimeOffset now)
    {
        string name = RequireAgent(project, agent);
        return existing is { Cleared: false }
            ? new AgentOverlayCleared(existing.Id, project, existing.Agent, clearedBy, now)
            : throw new DomainException($"This node holds no overlay of agent '{name}' in project '{project}', so there is none to clear.");
    }

    /// <summary>The agent name a command names, trimmed, or a refusal when it names none.</summary>
    public static string RequireAgent(string project, string agent) =>
        string.IsNullOrWhiteSpace(agent)
            ? throw new DomainException($"An overlay in project '{project}' needs the name of an agent; none was given.")
            : agent.Trim();

    /// <summary>Why <paramref name="value"/> may not be an overlay's model or effort before any vendor's rule is read, or null when it may.</summary>
    public static string? RefusalOf(string value) => value switch
    {
        null or "" => "is empty",
        _ when value.Any(char.IsWhiteSpace) => "holds white space",
        _ when value.StartsWith('-') => "begins with a hyphen, so it could be read as another argument",
        _ => null,
    };

    private static void RequireValue(string agent, string project, string part, string value, Func<string, string?> vendorRefusal)
    {
        if ((RefusalOf(value) ?? vendorRefusal(value)) is { } refused)
        {
            throw new DomainException($"The overlay of agent '{agent}' in project '{project}' was not set: its {part} '{value}' {refused}.");
        }
    }
}
