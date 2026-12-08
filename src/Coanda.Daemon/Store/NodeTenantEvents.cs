using Coanda.Core.Agents.Events;
using Coanda.Core.Modules.Events;
using Coanda.Core.Projects.Events;

namespace Coanda.Daemon.Store;

/// <summary>
/// The event types recorded only in the node's own tenant (<see cref="Tenants.Node"/>), never in a project's: each
/// says something about a project that holds on this node alone, such as the credential profile its agent steps
/// spawn with here. No export writes the node tenant, so no sound peer sends one, and the ledger import refuses a
/// line holding one rather than store it in a project's tenant. A later event type recorded only in the node
/// tenant is added here, and the import refuses it from then on.
/// </summary>
public static class NodeTenantEvents
{
    /// <summary>Every event type recorded only in the node's own tenant.</summary>
    public static readonly IReadOnlySet<Type> Types = new HashSet<Type>
    {
        typeof(ProjectProfileSet),
        typeof(ModuleProfileSelected),
        typeof(AgentOverlaySet),
        typeof(AgentOverlayCleared),
    };
}
