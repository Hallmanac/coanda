using System.Collections.Concurrent;
using System.Text.Json;
using Coanda.Core;
using Coanda.Core.Definitions;
using Coanda.Core.Registry;
using Coanda.Daemon.Definitions;
using Coanda.Daemon.Executors;
using Coanda.Daemon.Projects;
using Coanda.Daemon.Store;
using Fisher;

namespace Coanda.Daemon.Windows;

/// <summary>
/// A project's window: the live session a person attached as the place the project's attention is sent.
/// Attaching one and showing it are open to people only. Everything about a window, its inbox's address and
/// token among it, is held in the node tenant (<see cref="AttachedWindow"/>), which no ledger export reads,
/// and nothing this service answers carries the address or the token.
/// </summary>
/// <remarks>
/// An attach and a delivery to the same project take turns (<see cref="TakeTurnAsync"/>), so a delivery
/// never records what it sent against a window attached while it was sending, and two deliveries never
/// send the same entry.
/// </remarks>
public sealed class WindowService(IDocumentStore store, TimeProvider clock)
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> turns = new(StringComparer.Ordinal);

    public TimeProvider Clock => clock;

    /// <summary>
    /// Makes the session whose inbox listens at <paramref name="address"/> and authenticates senders with
    /// <paramref name="token"/> the window of <paramref name="project"/>, which must be registered on the node,
    /// replacing any window attached before and starting with no entry delivered.
    /// </summary>
    public async Task<WindowAttachment> AttachAsync(Principal principal, string project, string address, string token, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("window.attach", principal);
        string name = await RequireRegisteredAsync(project, cancellationToken);
        SessionInbox inbox = InboxOf(address, token);

        using Turn turn = await TakeTurnAsync(name, cancellationToken);
        await using IDocumentSession session = store.LightweightSession(Tenants.Node);
        AttachedWindow? replaced = await session.LoadAsync<AttachedWindow>(name, cancellationToken);
        DateTimeOffset now = clock.GetUtcNow();
        session.Store(new AttachedWindow
        {
            Id = name,
            Address = inbox.Address,
            Token = inbox.Token,
            AttachedAt = now,
        });
        await session.SaveChangesAsync(cancellationToken);
        return new WindowAttachment(name, now, replaced?.AttachedAt);
    }

    /// <summary>Whether <paramref name="project"/>, which must be registered on the node, has a window attached, and how its deliveries went.</summary>
    public async Task<WindowState> ShowAsync(Principal principal, string project, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("window.show", principal);
        string name = await RequireRegisteredAsync(project, cancellationToken);
        AttachedWindow? window = await FindAsync(name, cancellationToken);
        return window is null
            ? new WindowState(name, null, null, null, null)
            : new WindowState(name, window.AttachedAt, window.LastDeliveredAt, window.LastFailedAt, window.LastFailure);
    }

    /// <summary>
    /// The published agent named <see cref="WindowLaunch.AgentName"/> that <paramref name="project"/>, which must
    /// be registered on the node, resolves, as a flow's agent step resolves its agent: the recipe the project's
    /// window is launched from. Refused with a sentence saying how one comes to govern the project when it
    /// resolves none, whether none exists, only a draft does, or the published one was retired.
    /// </summary>
    public async Task<WindowRecipe> RecipeAsync(Principal principal, string project, DefinitionService definitions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        CommandRegistry.Require("window.launch", principal);
        string name = await RequireRegisteredAsync(project, cancellationToken);
        Definition agent = await definitions.ResolveAgentAsync(principal, name, WindowLaunch.AgentName, cancellationToken)
            ?? throw new DomainException(WindowLaunch.NoRecipe(name));
        return new WindowRecipe(name, agent);
    }

    /// <summary>The window attached to <paramref name="project"/>, or null when none is.</summary>
    internal async Task<AttachedWindow?> FindAsync(string project, CancellationToken cancellationToken)
    {
        await using IQuerySession session = store.QuerySession(Tenants.Node);
        return await session.LoadAsync<AttachedWindow>(project, cancellationToken);
    }

    /// <summary>The result kept for the dispatch <paramref name="dispatchId"/>, or null when none was kept.</summary>
    internal async Task<JsonElement?> AnswerOfAsync(Guid dispatchId, CancellationToken cancellationToken)
    {
        await using IQuerySession session = store.QuerySession(Tenants.Node);
        WindowDeliveryAnswer? kept = await session.LoadAsync<WindowDeliveryAnswer>(dispatchId, cancellationToken);
        if (kept is null)
        {
            return null;
        }

        using JsonDocument document = JsonDocument.Parse(kept.Result);
        return document.RootElement.Clone();
    }

    /// <summary>Keeps <paramref name="result"/> as the answer to the dispatch <paramref name="dispatchId"/>, and saves <paramref name="window"/> with it when one is given.</summary>
    internal async Task KeepAsync(string project, Guid dispatchId, JsonElement result, AttachedWindow? window, CancellationToken cancellationToken)
    {
        await using IDocumentSession session = store.LightweightSession(Tenants.Node);
        session.Store(new WindowDeliveryAnswer { Id = dispatchId, Project = project, Result = result.GetRawText() });
        if (window is not null)
        {
            session.Store(window);
        }

        await session.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Waits for <paramref name="project"/>'s turn: an attach and every delivery to the project hold it while
    /// they read and write its window, and release it when the returned turn is disposed.
    /// </summary>
    internal async Task<Turn> TakeTurnAsync(string project, CancellationToken cancellationToken)
    {
        SemaphoreSlim gate = turns.GetOrAdd(project, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        return new Turn(gate);
    }

    /// <summary>The inbox named, refused without naming the address or the token when it is not one a send can address.</summary>
    private static SessionInbox InboxOf(string address, string token)
    {
        try
        {
            return new SessionInbox(address ?? string.Empty, token ?? string.Empty);
        }
        catch (ArgumentException)
        {
            throw new DomainException(
                "The inbox named for the window is not one a send can address: it needs an absolute path and a token, so nothing was attached.");
        }
    }

    private async Task<string> RequireRegisteredAsync(string project, CancellationToken cancellationToken)
    {
        string tenant = Tenants.RequireProject(project ?? string.Empty);
        return await ProjectService.FindAsync(store, tenant, cancellationToken) is null
            ? throw new DomainException(ProjectService.Unregistered(tenant))
            : tenant;
    }

    /// <summary>One project's turn, released when disposed.</summary>
    internal sealed class Turn(SemaphoreSlim gate) : IDisposable
    {
        private int released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) == 0)
            {
                gate.Release();
            }
        }
    }
}

/// <summary>A window just attached to <paramref name="Project"/>, and when the window it replaced was attached, if it replaced one.</summary>
public sealed record WindowAttachment(string Project, DateTimeOffset AttachedAt, DateTimeOffset? ReplacedAttachedAt);

/// <summary>The recipe <paramref name="Project"/>'s window is launched from: the published agent named <see cref="WindowLaunch.AgentName"/> it resolves.</summary>
public sealed record WindowRecipe(string Project, Definition Agent);

/// <summary>
/// A project's window as a person sees it: when it was attached, or null when none is, the latest successful
/// delivery, and the latest failed one with its reason, since it was attached.
/// </summary>
public sealed record WindowState(
    string Project,
    DateTimeOffset? AttachedAt,
    DateTimeOffset? LastDeliveredAt,
    DateTimeOffset? LastFailedAt,
    string? LastFailure);
