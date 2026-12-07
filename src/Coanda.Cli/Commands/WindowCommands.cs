using Coanda.Core;
using Coanda.Core.Agents;
using Coanda.Daemon;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Executors;
using Coanda.Daemon.Executors.ClaudeCode;
using Coanda.Daemon.Windows;
using Spectre.Console.Cli;

namespace Coanda.Cli.Commands;

/// <summary>
/// <c>coa window attach</c>: makes the live session the command runs inside the window of the project, by
/// asking the Claude Code adapter for the inbox the session exports to its commands and handing it to the
/// daemon. The inbox's address and token go only into the request and are never printed.
/// </summary>
public sealed class WindowAttachCommand : AsyncCommand<ProjectSettings>
{
    protected override async Task<int> ExecuteAsync(CommandContext context, ProjectSettings settings, CancellationToken cancellationToken)
    {
        SessionInbox inbox = ClaudeInbox.OfSession(ClaudeCodeExecutor.CurrentEnvironment())
            ?? throw new DomainException(WindowRendering.NotInsideAWindow);
        string project = settings.ResolveProject();

        using var client = new DaemonClient(NodeHome.Resolve());
        WindowAttachedView attached = await client.PostAsync<WindowAttachedView>(
            WindowEndpoints.AttachPath, new WindowAttachRequest(project, inbox.Address, inbox.Token), cancellationToken);
        foreach (string line in WindowRendering.Attached(attached))
        {
            Console.WriteLine(line);
        }

        return 0;
    }
}

/// <summary><c>coa window show</c>: whether the project has a window attached, since when, and how its latest deliveries went.</summary>
public sealed class WindowShowCommand : AsyncCommand<ProjectSettings>
{
    protected override async Task<int> ExecuteAsync(CommandContext context, ProjectSettings settings, CancellationToken cancellationToken)
    {
        using var client = new DaemonClient(NodeHome.Resolve());
        WindowView window = await client.GetAsync<WindowView>(WindowEndpoints.ShowPathOf(settings.ResolveProject()), cancellationToken);
        foreach (string line in WindowRendering.Shown(window))
        {
            Console.WriteLine(line);
        }

        return 0;
    }
}

/// <summary>
/// <c>coa window launch</c>: prints the one shell line that starts the project's window from its stored recipe,
/// the published agent named <see cref="WindowLaunch.AgentName"/> the project resolves, after writing the recipe's
/// persona to the project's window persona file. The line is the only thing on standard output, so
/// <c>line=$(coa window launch) &amp;&amp; eval "$line"</c> runs it, and whose recipe it carries, any skills the window is
/// not given, and every refusal go to standard error. A refusal prints no line, writes no file, and exits non-zero.
/// </summary>
public sealed class WindowLaunchCommand : AsyncCommand<ProjectSettings>
{
    protected override async Task<int> ExecuteAsync(CommandContext context, ProjectSettings settings, CancellationToken cancellationToken)
    {
        NodeHome home = NodeHome.Resolve();
        WindowRecipeView recipe;
        AgentDefinition agent;
        string persona;
        try
        {
            using var client = new DaemonClient(home);
            recipe = await client.GetAsync<WindowRecipeView>(WindowEndpoints.RecipePathOf(settings.ResolveProject()), cancellationToken);
            agent = AgentDefinition.FromJson(recipe.Content);
            WindowLaunch.Require(agent, recipe.Version);
            persona = WritePersona(home, recipe.Project, agent);
        }
        catch (DomainException refused)
        {
            await Console.Error.WriteLineAsync(Printable.Text(refused.Message));
            return 2;
        }

        await Console.Error.WriteLineAsync(Printable.Text(
            WindowLaunch.Provenance(recipe.Project, recipe.Version, recipe.Hash, recipe.Scope, recipe.Module)));
        if (agent.Skills.Count > 0)
        {
            await Console.Error.WriteLineAsync(Printable.Text(WindowLaunch.SkillsNotGiven(agent.Skills)));
        }

        Console.WriteLine(WindowLaunch.Line(recipe.ClaudeExecutable, agent, persona, home.Path, recipe.Project));
        return 0;
    }

    /// <summary>Writes the recipe's persona file, refusing with a sentence when the file cannot be written.</summary>
    private static string WritePersona(NodeHome home, string project, AgentDefinition agent)
    {
        try
        {
            return WindowLaunch.WritePersona(home, project, agent);
        }
        catch (Exception unwritten) when (unwritten is IOException or UnauthorizedAccessException)
        {
            throw new DomainException($"The window's persona file could not be written, so no launch line was printed: {unwritten.Message}");
        }
    }
}
