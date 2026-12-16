namespace Coanda.Core.Registry;

public static class CommandRegistry
{
    private static readonly IReadOnlySet<Role> Everyone = new HashSet<Role> { Role.Owner, Role.Member, Role.Agent };
    private static readonly IReadOnlySet<Role> OwnerOnly = new HashSet<Role> { Role.Owner };
    private static readonly IReadOnlySet<Role> People = new HashSet<Role> { Role.Owner, Role.Member };
    private static readonly IReadOnlySet<Role> AgentOnly = new HashSet<Role> { Role.Agent };

    // The Module role is open only where an entry names it here; the services narrow it further, to the
    // projects its module is switched on for, to its own prefixed event kinds, to a dispatch it holds or a
    // field its module owns, and to its own module's settings.
    private static readonly IReadOnlySet<Role> EveryoneAndModules = new HashSet<Role> { Role.Owner, Role.Member, Role.Agent, Role.Module };
    private static readonly IReadOnlySet<Role> PeopleAndModules = new HashSet<Role> { Role.Owner, Role.Member, Role.Module };
    private static readonly IReadOnlySet<Role> OwnerAndModules = new HashSet<Role> { Role.Owner, Role.Module };

    public static readonly IReadOnlyList<RegistryEntry> Entries =
    [
        new("project.add", EntryKind.Command, "Register a project, with or without a first repo's remote, and with module settings its modules' settings schemas accept.", OwnerOnly),
        new("project.set-profile", EntryKind.Command, "Name the credential profile of this node that a project's agent steps spawn with.", OwnerOnly),
        new("project.set-modules", EntryKind.Command, "Replace the set of modules switched on for a project.", OwnerOnly),
        new("project-module.on", EntryKind.Command, "Switch one module this node hosts on for a project, leaving the project's other modules as they were.", OwnerOnly),
        new("project-module.off", EntryKind.Command, "Switch one module off for a project, leaving the project's other modules as they were.", OwnerOnly),
        new("project-module.set", EntryKind.Command, "Give one of a module's replicated settings in a project a value its settings schema accepts, replacing the value it held.", OwnerAndModules),
        new("project-module.select-profile", EntryKind.Command, "Select, for a module in a project, one of the credential profiles this node holds for the module.", OwnerOnly),
        new("project-module.show", EntryKind.Query, "Show a module's settings in a project and whether it is configured on this node.", EveryoneAndModules),
        new("project.show", EntryKind.Query, "Show one registered project.", EveryoneAndModules),
        new("project.list", EntryKind.Query, "List the projects registered on the node.", EveryoneAndModules),
        new("parcel.list", EntryKind.Query, "List the parcels of a project.", EveryoneAndModules),
        new("parcel.show", EntryKind.Query, "Show one parcel.", EveryoneAndModules),
        new("parcel.add", EntryKind.Command, "Create a parcel of a type at an entry stage.", People),
        new("parcel.move", EntryKind.Command, "Move a parcel to a stage its type allows.", Everyone),
        new("parcel.set-field", EntryKind.Command, "Record a value in one of a parcel's fields, replacing the value it held.", EveryoneAndModules),
        new("parcel.close", EntryKind.Command, "Close a parcel with a resolution and a reason.", People),
        new("parcel.relate", EntryKind.Command, "Record that another parcel of the project blocks a parcel.", People),
        new("parcel.migrate", EntryKind.Command, "Move an open parcel onto the version of its type the project holds now, when its current stage exists by name in that version.", People),
        new("parcel.claim", EntryKind.Command, "Claim a parcel for this node, so that only the node holding it starts flow runs on it.", People),
        new("type.list", EntryKind.Query, "List the installed parcel types.", EveryoneAndModules),
        new("flow.list", EntryKind.Query, "List the flows that govern a project.", EveryoneAndModules),
        new("agent.list", EntryKind.Query, "List the agents that resolution returns for a project.", EveryoneAndModules),
        new("agent.set-overlay", EntryKind.Command, "Run a published agent of a project on another model and effort of its vendor on this node alone, through a node-local overlay that changes no definition.", OwnerOnly),
        new("agent.clear-overlay", EntryKind.Command, "Clear the node-local overlay of a project's agent, so its next launch on this node runs with its published model spec.", OwnerOnly),
        new("flow-run.list", EntryKind.Query, "List the flow runs of a project or of one parcel.", EveryoneAndModules),
        new("flow-run.show", EntryKind.Query, "Show one flow run with its steps.", EveryoneAndModules),
        new("attention.list", EntryKind.Query, "List the paused flow runs this node started, and apart from them the parcels held because a parcel blocking them closed without releasing them and the follows held in a parcel's follow queue after a failed start, in every project the node holds or in one.", EveryoneAndModules),
        new("window.attach", EntryKind.Command, "Make a live session the window of a project, replacing any window attached before.", People),
        new("window.show", EntryKind.Query, "Show whether a project has a window attached, since when, and how its latest deliveries went.", People),
        new("window.launch", EntryKind.Query, "Show the published agent named window that a project resolves, the recipe its window is launched from, with the claude executable this node runs.", People),
        new("flow-run.start", EntryKind.Command, "Start a flow run of a flow on a parcel.", Everyone),
        new("flow-run.step", EntryKind.Command, "Record a flow run entering a step.", Everyone),
        new("flow-run.members", EntryKind.Command, "Record a group step's visit entering every one of its member agent steps at once; the daemon's own.", AgentOnly),
        new("flow-run.join", EntryKind.Command, "Record the joined result of a group step's members' answers; the daemon's own.", AgentOnly),
        new("flow-run.unanswered", EntryKind.Command, "Record a group member's agent step ending without an answer, with what it spent; the daemon's own.", AgentOnly),
        new("flow-run.respawn", EntryKind.Command, "Record a resumed agent step spawning its agent again on the same visit.", Everyone),
        new("flow-run.spawn", EntryKind.Command, "Record an agent step launching its agent on the spawn its visit counted.", Everyone),
        new("flow-run.session", EntryKind.Command, "Record the session an executor returned for an agent step's launch.", Everyone),
        new("flow-run.answer", EntryKind.Command, "Record an agent step's answer and its measurement.", Everyone),
        new("flow-run.usage", EntryKind.Command, "Record what an agent step spent when its answer or its pause was not recorded.", Everyone),
        new("flow-run.result", EntryKind.Command, "Record a system step's result.", Everyone),
        new("flow-run.dispatch", EntryKind.Command, "Record the id a system step is dispatched under, before the step is called.", Everyone),
        new("flow-run.outcome", EntryKind.Command, "Record the outcome of a system step's dispatch, a result or a pause, under its dispatch id.", EveryoneAndModules),
        new("flow-run.pause", EntryKind.Command, "Pause a flow run with a reason and a lever.", Everyone),
        new("flow-run.resume", EntryKind.Command, "Resume a paused flow run.", People),
        new("flow-run.resume-on-event", EntryKind.Command, "Resume a flow run its wait-for-external-event step paused, for the external event it waits for; the daemon's own.", AgentOnly),
        new("flow-run.resume-on-derived-parcels", EntryKind.Command, "Resume a flow run its wait-for-derived-parcels step paused, once every parcel it derived is closed; the daemon's own.", AgentOnly),
        new("flow-run.end", EntryKind.Command, "End a flow run with its flow's declared outcome or with an outcome that a transition to end names.", Everyone),
        new("flow-run.stop", EntryKind.Command, "Stop a live flow run before its end.", People),
        new("flow-run.yield", EntryKind.Command, "Stop a live flow run this node started on a parcel another node's claim wins; the daemon's own.", AgentOnly),
        new("event.record", EntryKind.Command, "Record an external event in a project: a kind, its required external id, an optional parcel id, and named string fields.", PeopleAndModules),
        new("subscription.list", EntryKind.Query, "List the subscriptions of a project.", EveryoneAndModules),
        new("definition.list", EntryKind.Query, "List every definition of every kind a project sees, drafts and retired versions included; a module-scope one of a module switched off for the project is listed but governs nothing there.", EveryoneAndModules),
        new("definition.show", EntryKind.Query, "Show one definition a project sees, with its content, except that a module reading a flow gets its row and no content.", EveryoneAndModules),
        new("definition.draft", EntryKind.Command, "Record a draft of a parcel type, flow, agent, or trigger; a draft governs nothing.", Everyone),
        new("definition.publish", EntryKind.Command, "Publish a draft so that it governs work.", OwnerOnly),
        new("definition.retire", EntryKind.Command, "Retire a published definition so that it no longer governs work.", OwnerOnly),
        new("node.show", EntryKind.Query, "Show this node's id, its public key, and the key's fingerprint.", Everyone),
        new("node.vouch", EntryKind.Command, "Vouch, in a project, for a node id and its exact key, recording the owner root first on the owner's node, then publish the project.", OwnerOnly),
        new("node.join", EntryKind.Command, "Join a project from its remote and the fingerprint of its owner's root key, and import it.", OwnerOnly),
        new("daemon.status", EntryKind.Query, "Report the daemon's state.", Everyone),
        new("daemon.stop", EntryKind.Command, "Stop the daemon.", People),
        new("portal.open", EntryKind.Command, "Mint a one-time code a browser exchanges for a portal session of the node's owner; only the daemon token itself is given one.", OwnerOnly),
        new("portal.close", EntryKind.Command, "End every live portal session and remove every portal code not yet presented, so none can still be exchanged; only the daemon token itself may.", OwnerOnly),
    ];

    public static RegistryEntry Require(string name, Principal principal)
    {
        RegistryEntry? entry = Entries.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.Ordinal));
        return entry switch
        {
            null => throw new DomainException($"'{name}' is not in the registry."),
            _ when !entry.Allows(principal) => throw new DomainException($"'{name}' is not open to the {principal.Role} role."),
            _ => entry,
        };
    }
}
