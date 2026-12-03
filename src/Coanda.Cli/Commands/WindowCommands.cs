using Coanda.Core;
using Coanda.Daemon;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Executors;
using Coanda.Daemon.Executors.ClaudeCode;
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
