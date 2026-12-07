using Coanda.Core.Definitions;
using Coanda.Daemon.Windows;

namespace Coanda.Daemon.Api.Endpoints;

/// <summary>
/// Attach the live session whose inbox listens at <paramref name="Address"/> and authenticates senders with
/// <paramref name="Token"/> as the window of <paramref name="Project"/>. No answer carries either back.
/// </summary>
public sealed record WindowAttachRequest(string Project, string Address, string Token);

/// <summary>
/// A window just attached, as the loopback API answers it: the project, when it was attached, and when the
/// window it replaced was attached, or null when it replaced none.
/// </summary>
public sealed record WindowAttachedView(string Project, DateTimeOffset AttachedAt, DateTimeOffset? ReplacedAttachedAt)
{
    public static WindowAttachedView From(WindowAttachment attached) =>
        new(attached.Project, attached.AttachedAt, attached.ReplacedAttachedAt);
}

/// <summary>
/// A project's window, as the loopback API answers it: whether one is attached and since when, the latest
/// successful delivery, and the latest failed one with its reason, since it was attached. It carries neither
/// the inbox's address nor its token.
/// </summary>
public sealed record WindowView(
    string Project,
    bool Attached,
    DateTimeOffset? AttachedAt,
    DateTimeOffset? LastDeliveredAt,
    DateTimeOffset? LastFailedAt,
    string? LastFailure)
{
    public static WindowView From(WindowState state) =>
        new(state.Project, state.AttachedAt is not null, state.AttachedAt, state.LastDeliveredAt, state.LastFailedAt, state.LastFailure);
}

/// <summary>
/// The recipe a project's window is launched from, as the loopback API answers it: the published agent named
/// <see cref="WindowLaunch.AgentName"/> the project resolves, with its version, content hash, the scope it resolved
/// from and the module when that scope is a module's, its content, and the claude executable this node runs
/// (<see cref="WindowLaunch.ExecutableOf"/>).
/// </summary>
public sealed record WindowRecipeView(
    string Project,
    int Version,
    string Hash,
    DefinitionScope Scope,
    string? Module,
    string Content,
    string ClaudeExecutable)
{
    public static WindowRecipeView From(WindowRecipe recipe, string claudeExecutable) =>
        new(recipe.Project, recipe.Agent.VersionNumber, recipe.Agent.ContentHash, recipe.Agent.Scope, recipe.Agent.Module, recipe.Agent.Content, claudeExecutable);
}
