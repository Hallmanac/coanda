using Coanda.Core;
using Coanda.Core.Agents;
using Coanda.Core.Agents.Events;
using Coanda.Core.Definitions;
using Coanda.Core.Projects;
using Coanda.Core.Registry;
using Coanda.Daemon.Executors.ClaudeCode;
using Coanda.Daemon.FlowRuns;
using Coanda.Daemon.Modules;
using Coanda.Daemon.Projects;
using Coanda.Daemon.Store;
using Coanda.Daemon.Windows;
using Coanda.Sdk.Commands;
using Fisher;
using JasperFx.Events.Documents;

namespace Coanda.Daemon.Definitions;

/// <summary>
/// The daemon's side of the node-local overlay that runs one named agent of a project on another model and effort of
/// the same vendor on this node alone. Setting and clearing one are the owner's alone; reading them is open to every
/// role <c>agent.list</c> is open to, so the advancer's own principal reads the overlay it launches with. An overlay
/// lives in the node tenant, so nothing the project replicates or exports carries it, and it changes no definition.
/// Writes are serialized so that two sets of one agent's overlay cannot both start its stream.
/// </summary>
public sealed class AgentOverlayService(IDocumentStore store, TimeProvider clock, DefinitionService definitions)
{
    private readonly SemaphoreSlim writes = new(1, 1);

    /// <summary>
    /// The coa command that sets the overlay of <paramref name="agent"/> in <paramref name="project"/>, and the one
    /// that clears it, as a lever names them, or null when the agent or the project may not stand in a copied command
    /// (<see cref="CopiedCommand.MayCarry"/>).
    /// </summary>
    public static string? Commands(string project, string agent) =>
        CopiedCommand.MayCarryAll(agent, project)
            ? $"coa agent overlay set {agent} --model <model> --effort <effort> --project {project}, or coa agent overlay clear {agent} --project {project}"
            : null;

    /// <summary>
    /// Why <paramref name="value"/> may not be a model or an effort of an overlay of an agent of <paramref name="vendor"/>,
    /// or null when it may. Every vendor's model and effort are held to the plain token the executor for
    /// <see cref="ClaudeCodeInvocation.Vendor"/> requires at spawn, whether or not this daemon carries an executor for the
    /// vendor, since an overlay becomes a launch argument; the rule every value meets before this is
    /// <see cref="AgentOverlayDecider.RefusalOf"/>.
    /// </summary>
    public static string? VendorRefusal(string vendor, string value) =>
        ClaudeCodeInvocation.IsPlain(value)
            ? null
            : $"is not a plain token (letters, digits, dots, hyphens, underscores, and square brackets), which an overlay of an agent of vendor '{vendor}' must be";

    /// <summary>
    /// Sets the overlay of the agent named <paramref name="agent"/> in the project, replacing any it held, and returns it
    /// with the model spec of the published agent it was set against. Refused, leaving any overlay as it was, by the
    /// rules of <see cref="AgentOverlayDecider.Set"/>.
    /// </summary>
    public async Task<(AgentOverlay Overlay, ModelSpec Published)> SetAsync(
        Principal principal, string project, string agent, string model, string effort, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("agent.set-overlay", principal);
        string tenant = Tenants.RequireProject(project);
        string name = AgentOverlayDecider.RequireAgent(tenant, agent);

        await writes.WaitAsync(cancellationToken);
        try
        {
            Project? registered = await ProjectService.FindAsync(store, tenant, cancellationToken);
            Definition? resolved = registered is null
                ? null
                : await definitions.ResolveAgentAsync(principal, tenant, name, cancellationToken);
            ModelSpec? published = resolved is null ? null : AgentDefinition.FromJson(resolved.Content).Model;

            // Resolution matches a name in any case, so the overlay records the published agent's own name, and a set
            // typed in another case finds and replaces the overlay already held rather than starting a second stream.
            string recorded = resolved?.Name ?? name;
            AgentOverlay? existing = await FindAsync(store, tenant, recorded, cancellationToken);
            AgentOverlaySet set = AgentOverlayDecider.Set(
                tenant,
                registered,
                existing,
                recorded,
                WindowLaunch.AgentName,
                published,
                model,
                effort,
                value => VendorRefusal(published?.Vendor ?? string.Empty, value),
                principal.Id,
                clock.GetUtcNow());

            await using IDocumentSession session = store.LightweightSession(Tenants.Node);
            if (existing is null)
            {
                session.Events.StartStream<AgentOverlay>(set.OverlayId, set);
            }
            else
            {
                session.Events.Append(set.OverlayId, set);
            }

            await session.SaveChangesAsync(cancellationToken);
            return (AgentOverlay.Create(set), published ?? throw new InvalidOperationException("An overlay was set against no published agent."));
        }
        finally
        {
            writes.Release();
        }
    }

    /// <summary>
    /// Clears the overlay of the agent named <paramref name="agent"/> in the project, whether or not resolution still
    /// returns the agent, and returns the overlay as it was before the clear. Refused when no overlay of it is set.
    /// </summary>
    public async Task<AgentOverlay> ClearAsync(Principal principal, string project, string agent, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("agent.clear-overlay", principal);
        string tenant = Tenants.RequireProject(project);
        string name = AgentOverlayDecider.RequireAgent(tenant, agent);

        await writes.WaitAsync(cancellationToken);
        try
        {
            AgentOverlay? existing = await FindAsync(store, tenant, name, cancellationToken);
            AgentOverlayCleared cleared = AgentOverlayDecider.Clear(tenant, existing, name, principal.Id, clock.GetUtcNow());

            await using IDocumentSession session = store.LightweightSession(Tenants.Node);
            session.Events.Append(cleared.OverlayId, cleared);
            await session.SaveChangesAsync(cancellationToken);
            return existing ?? throw new InvalidOperationException("An overlay was cleared that the node did not hold.");
        }
        finally
        {
            writes.Release();
        }
    }

    /// <summary>Every overlay this node holds set for the project, ordered by agent name, whether or not resolution returns its agent.</summary>
    public async Task<IReadOnlyList<AgentOverlay>> OverlaysAsync(Principal principal, string project, CancellationToken cancellationToken)
    {
        string tenant = await RequireReadAsync(principal, project, cancellationToken);
        await using IQuerySession session = store.QuerySession(Tenants.Node);
        IReadOnlyList<AgentOverlay> found = await session.Query<AgentOverlay>().Where(o => o.Project == tenant).ToListAsync(cancellationToken);
        return [.. found.Where(o => !o.Cleared).OrderBy(o => o.Agent, StringComparer.Ordinal)];
    }

    /// <summary>The overlay this node holds set for the project's agent named <paramref name="agent"/> in any case, or null when it holds none.</summary>
    public async Task<AgentOverlay?> OverlayOfAsync(Principal principal, string project, string agent, CancellationToken cancellationToken)
    {
        string tenant = await RequireReadAsync(principal, project, cancellationToken);
        AgentOverlay? found = await FindAsync(store, tenant, agent.Trim(), cancellationToken);
        return found is { Cleared: false }
            ? found
            : null;
    }

    private async Task<string> RequireReadAsync(Principal principal, string project, CancellationToken cancellationToken)
    {
        CommandRegistry.Require("agent.list", principal);
        string tenant = Tenants.RequireProject(project);
        SessionScope.RequireBoundProject(principal, tenant);
        await ModuleScope.RequireSwitchedOnAsync(store, principal, tenant, cancellationToken);
        return tenant;
    }

    /// <summary>
    /// The overlay document of the agent in the project <paramref name="tenant"/> names, matched by name in any case as
    /// definition resolution matches it, read from the node tenant, cleared
    /// or not, or null when the node has never held one. Read without a registry check, for a caller that has passed its own.
    /// </summary>
    private static async Task<AgentOverlay?> FindAsync(IDocumentStore store, string tenant, string agent, CancellationToken cancellationToken)
    {
        await using IQuerySession session = store.QuerySession(Tenants.Node);
        IReadOnlyList<AgentOverlay> found = await session.Query<AgentOverlay>().Where(o => o.Project == tenant).ToListAsync(cancellationToken);
        return found.FirstOrDefault(o => DefinitionResolution.SameName(o.Agent, agent));
    }
}
