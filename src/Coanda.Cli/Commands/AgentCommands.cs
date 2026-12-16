using System.ComponentModel;
using System.Globalization;
using Coanda.Core;
using Coanda.Core.Definitions;
using Coanda.Daemon;
using Coanda.Daemon.Api.Endpoints;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Coanda.Cli.Commands;

public sealed class AgentListCommand : AsyncCommand<ProjectSettings>
{
    protected override async Task<int> ExecuteAsync(CommandContext context, ProjectSettings settings, CancellationToken cancellationToken)
    {
        using var client = new DaemonClient(NodeHome.Resolve());
        string project = settings.ResolveProject();
        string query = $"?project={Uri.EscapeDataString(project)}";
        List<AgentView> agents = await client.GetAsync<List<AgentView>>($"/agents{query}", cancellationToken);
        List<AgentOverlayView> overlays = await client.GetAsync<List<AgentOverlayView>>($"/agents/overlays{query}", cancellationToken);
        var table = new Table().AddColumn("Agent").AddColumn("Version").AddColumn(new TableColumn("Model") { NoWrap = true }).AddColumn("Hash");
        foreach (AgentView agent in agents)
        {
            table.AddRow(
                Printable.Markup(agent.Name),
                agent.Version.ToString(CultureInfo.InvariantCulture),
                Printable.Markup(agent.Model.ToString()),
                Printable.Markup(agent.Hash));
        }

        AnsiConsole.Write(table);
        foreach (string line in AgentRendering.Overlays(project, agents, overlays))
        {
            AnsiConsole.WriteLine(Printable.Text(line));
        }

        return 0;
    }
}

public class AgentNameSettings : ProjectSettings
{
    [CommandArgument(0, "<AGENT>")]
    [Description("The name of the agent, as coa agent list shows it.")]
    public required string Agent { get; init; }
}

public sealed class AgentOverlaySetSettings : AgentNameSettings
{
    [CommandOption("--model <MODEL>")]
    [Description("The model the agent runs with on this node, one its published vendor's executor accepts.")]
    public string? Model { get; init; }

    [CommandOption("--effort <EFFORT>")]
    [Description("The effort the agent runs with on this node, one its published vendor's executor accepts.")]
    public string? Effort { get; init; }
}

public sealed class AgentOverlaySetCommand : AsyncCommand<AgentOverlaySetSettings>
{
    protected override async Task<int> ExecuteAsync(CommandContext context, AgentOverlaySetSettings settings, CancellationToken cancellationToken)
    {
        // Checked before any daemon is contacted, so a missing or blank value never starts one.
        if (string.IsNullOrWhiteSpace(settings.Model))
        {
            throw new DomainException("Give --model the model the agent runs with on this node.");
        }

        if (string.IsNullOrWhiteSpace(settings.Effort))
        {
            throw new DomainException("Give --effort the effort the agent runs with on this node.");
        }

        using var client = new DaemonClient(NodeHome.Resolve());
        AgentOverlayChangeView set = await client.PostAsync<AgentOverlayChangeView>(
            "/agents/overlay", new AgentOverlaySetRequest(settings.ResolveProject(), settings.Agent, settings.Model, settings.Effort), cancellationToken);
        foreach (string line in AgentRendering.Set(set))
        {
            AnsiConsole.WriteLine(Printable.Text(line));
        }

        return 0;
    }
}

public sealed class AgentOverlayClearCommand : AsyncCommand<AgentNameSettings>
{
    protected override async Task<int> ExecuteAsync(CommandContext context, AgentNameSettings settings, CancellationToken cancellationToken)
    {
        using var client = new DaemonClient(NodeHome.Resolve());
        AgentOverlayChangeView cleared = await client.PostAsync<AgentOverlayChangeView>(
            "/agents/overlay/clear", new AgentOverlayClearRequest(settings.ResolveProject(), settings.Agent), cancellationToken);
        AnsiConsole.WriteLine(Printable.Text(AgentRendering.Cleared(cleared)));
        return 0;
    }
}

/// <summary>
/// What <c>coa agent list</c> and the overlay commands print, as plain text built from the daemon's views alone, so a
/// test over the endpoints reads exactly what a person would. Each string is escaped where it is printed.
/// </summary>
internal static class AgentRendering
{
    /// <summary>
    /// The lines printed after the agent table: one for each listed agent this node holds an overlay of, with the
    /// overlay's model spec beside the published one and marked when it was set against another vendor, since a launch
    /// then pauses rather than run with it; then one for each overlay whose agent resolution no longer returns, marked as
    /// not applied.
    /// </summary>
    public static IReadOnlyList<string> Overlays(string project, IReadOnlyList<AgentView> agents, IReadOnlyList<AgentOverlayView> overlays) =>
    [
        .. agents.Where(a => a.Overlay is not null).Select(Overlay),
        .. overlays
            .Where(o => !agents.Any(a => DefinitionResolution.SameName(a.Name, o.Agent)))
            .Select(o => $"Overlay of agent {o.Agent} on this node, {o.Model}: not applied, since resolution returns no published agent {o.Agent} for project {project.Trim()}."),
    ];

    private static string Overlay(AgentView agent) => agent.Overlay switch
    {
        { } overlay when overlay.Vendor != agent.Model.Vendor =>
            $"Overlay of agent {agent.Name} on this node, {overlay}: set against the vendor {overlay.Vendor}, but its published model spec is {agent.Model}, so a launch of it pauses until the overlay is set again or cleared.",
        { } overlay => $"Overlay of agent {agent.Name} on this node: {overlay} in place of its published {agent.Model}.",
        null => string.Empty,
    };

    /// <summary>What a set prints: the agent, its published model spec, the overlay's, and that the overlay applies to this node only.</summary>
    public static IReadOnlyList<string> Set(AgentOverlayChangeView set) =>
    [
        $"Agent      {set.Agent}",
        $"Published  {set.Published?.ToString() ?? "none"}",
        $"Overlay    {set.Overlay}",
        $"The overlay applies to this node only: the next launch of agent {set.Agent} in project {set.Project} here runs with it, and every other node launches the agent with its published model spec.",
    ];

    /// <summary>What a clear prints: the overlay cleared, and the published model spec the agent's next launch runs with, when resolution returns one.</summary>
    public static string Cleared(AgentOverlayChangeView cleared) => cleared.Published is { } published
        ? $"Cleared this node's overlay of agent {cleared.Agent} in project {cleared.Project}, {cleared.Overlay}; its next launch here runs with its published model spec, {published}."
        : $"Cleared this node's overlay of agent {cleared.Agent} in project {cleared.Project}, {cleared.Overlay}; resolution returns no published agent {cleared.Agent} for the project now.";
}
