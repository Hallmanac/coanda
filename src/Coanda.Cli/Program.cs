using Coanda.Cli;
using Coanda.Cli.Commands;
using Coanda.Daemon.Executors.ClaudeCode;
using Spectre.Console;
using Spectre.Console.Cli;

if (args is [ToolGuardRules.Command, ..])
{
    // The pre-tool-use hook of an agent step's session. It is answered before the command app is
    // built, so neither Spectre's parse errors nor its exception handler decide the exit code, and
    // it starts no daemon.
    return ToolGuardHost.Run(args);
}

if (args is [SettingsEvidence.Command, ..])
{
    // The session-start hook that shows a session's CLI applied its settings document. It prints
    // only on standard error, which the CLI quotes on its output stream and keeps out of the
    // session's context, and it is answered before the command app is built for the same reasons.
    return SettingsEvidence.Run(args, Console.Error);
}

var app = new CommandApp();
app.Configure(config =>
{
    config.SetApplicationName("coa");
    config.SetApplicationVersion(Coanda.Daemon.Api.DaemonHost.Version);
    config.SetExceptionHandler((exception, _) => Refusal.Write(Refusal.Console, exception));

    config.AddBranch("daemon", daemon =>
    {
        daemon.SetDescription("The daemon is the only writer to this node's record; every command goes through it.");
        daemon.AddCommand<DaemonRunCommand>("run").WithDescription("Run the daemon in the foreground.").WithExample("daemon", "run");
        daemon.AddCommand<DaemonStartCommand>("start").WithDescription("Start the daemon detached (also happens on demand).").WithExample("daemon", "start");
        daemon.AddCommand<DaemonStopCommand>("stop").WithDescription("Stop the daemon.").WithExample("daemon", "stop");
        daemon.AddCommand<DaemonStatusCommand>("status").WithDescription("Report the daemon's address, pid, and home.").WithExample("daemon", "status");
    });

    config.AddBranch("record", record =>
    {
        record.SetDescription("The node's record: export it in the shapes this version of coa writes, and rebuild it from such an export. Both refuse while a daemon runs on the home.");
        record.AddCommand<RecordExportCommand>("export").WithDescription("Write a full export of the record to an owner-only file under the node home.").WithExample("record", "export");
        record.AddCommand<RecordRebuildCommand>("rebuild").WithDescription("Rebuild the record from an export, moving the existing database aside.")
            .WithExample("record", "rebuild", "~/.coanda/exports/record-20261105T120000000Z.json");
    });

    config.AddBranch("node", node =>
    {
        node.SetDescription("This node: its id and key, and its vouches for the other nodes of a project.");
        node.AddCommand<NodeShowCommand>("show").WithDescription("Show this node's id, its public key, and the key's fingerprint.").WithExample("node", "show");
        node.AddCommand<NodeVouchCommand>("vouch").WithDescription("Vouch in a project for a node id and its exact key, then publish the project.")
            .WithExample("node", "vouch", "0192a3b4-0000-7000-8000-000000000000", "<public-key>", "--project", "coanda");
    });

    config.AddCommand<JoinCommand>("join").WithDescription("Join a project from its remote and the fingerprint of its owner's root key, and import it.")
        .WithExample("join", "git@example.com:you/coanda.git", "--root", "sha256:<64 hex digits>");

    config.AddBranch("project", project =>
    {
        project.SetDescription("A project is a name and the repos its work acts on, each a git remote; its modules are switched on and off, and their settings set, with coa project module.");
        project.AddCommand<ProjectAddCommand>("add").WithDescription("Register a project, with its repo's remote when --repo names one and with no repos otherwise, switching on the node's default modules, and any of their settings given with --setting.")
            .WithExample("project", "add", "coanda", "--repo", "git@example.com:you/coanda.git");
        project.AddCommand<ProjectSetProfileCommand>("set-profile").WithDescription("Name the credential profile this node spawns the project's agent steps with.")
            .WithExample("project", "set-profile", "coanda", "work");
        project.AddCommand<ProjectShowCommand>("show").WithDescription("Show one registered project.").WithExample("project", "show", "coanda");
        project.AddCommand<ProjectListCommand>("list").WithDescription("List the projects registered on this node.").WithExample("project", "list");
        project.AddBranch("module", module =>
        {
            module.SetDescription("A module in a project: whether it is switched on, the replicated settings the project agrees on, and the credential profile this node selects.");
            module.AddCommand<ProjectModuleOnCommand>("on").WithDescription("Switch one module this node hosts on for a project, leaving its other modules as they were.")
                .WithExample("project", "module", "on", "coanda", "<module>");
            module.AddCommand<ProjectModuleOffCommand>("off").WithDescription("Switch one module off for a project, leaving its other modules as they were.")
                .WithExample("project", "module", "off", "coanda", "<module>");
            module.AddCommand<ProjectModuleSetCommand>("set").WithDescription("Give one of a module's replicated settings in a project a value.")
                .WithExample("project", "module", "set", "coanda", "<module>", "<setting>", "<value>");
            module.AddCommand<ProjectModuleSelectProfileCommand>("select-profile").WithDescription("Select one of this node's credential profiles for a module in a project.")
                .WithExample("project", "module", "select-profile", "coanda", "<module>", "<profile>");
            module.AddCommand<ProjectModuleShowCommand>("show").WithDescription("Show a module's settings in a project and whether it is configured on this node.")
                .WithExample("project", "module", "show", "coanda", "<module>");
        });
    });

    config.AddBranch("parcel", parcel =>
    {
        parcel.SetDescription("A parcel is the unit of work: one type, one lifecycle stage, moved by flow runs.");
        parcel.AddCommand<ParcelAddCommand>("add").WithDescription("Create a parcel at an entry stage of its type.").WithExample("parcel", "add", "--type", "<type>", "--title", "\"Try Coanda\"");
        parcel.AddCommand<ParcelListCommand>("list").WithDescription("List the project's open parcels, or with --json write them as a JSON array.")
            .WithExample("parcel", "list").WithExample("parcel", "list", "--all", "--json");
        parcel.AddCommand<ParcelShowCommand>("show").WithDescription("Show one parcel.").WithExample("parcel", "show", "0192a3b4");
        parcel.AddCommand<ParcelMoveCommand>("move").WithDescription("Move a parcel to a stage its type allows.").WithExample("parcel", "move", "0192a3b4", "<stage>");
        parcel.AddCommand<ParcelMigrateCommand>("migrate").WithDescription("Move an open parcel onto the version of its type the project holds now.")
            .WithExample("parcel", "migrate", "0192a3b4");
        parcel.AddCommand<ParcelSetCommand>("set").WithDescription("Set one of a parcel's fields, replacing its value.")
            .WithExample("parcel", "set", "0192a3b4", "objective", "--text", "\"Teach the daemon fields\"")
            .WithExample("parcel", "set", "0192a3b4", "criteria", "--item", "\"It starts\"", "--item", "\"It answers\"")
            .WithExample("parcel", "set", "0192a3b4", "<field>", "--ref", "42", "--url", "https://example.com/items/42");
        parcel.AddCommand<ParcelRelateCommand>("relate").WithDescription("Record that another parcel of the project blocks a parcel.")
            .WithExample("parcel", "relate", "0192a3b4", "--blocked-by", "0192c5d6");
        parcel.AddCommand<ParcelClaimCommand>("claim").WithDescription("Claim a parcel for this node, publish its ledger, and fetch its peers'.").WithExample("parcel", "claim", "0192a3b4");
        parcel.AddCommand<ParcelCloseCommand>("close").WithDescription("Close a parcel with a resolution and a reason.").WithExample("parcel", "close", "0192a3b4", "-r", "completed", "--reason", "\"Merged\"");
    });

    config.AddBranch("agent", agent =>
    {
        agent.SetDescription("Agents are configured AI workers that the daemon spawns in an agent step; the modules a project switches on bring them.");
        agent.AddCommand<AgentListCommand>("list").WithDescription("List the agents that govern a project, with any model overlay this node holds for them.").WithExample("agent", "list");
        agent.AddBranch("overlay", overlay =>
        {
            overlay.SetDescription("A node-local overlay runs one published agent of a project on another model and effort of its vendor on this node alone; it changes no definition and no other node.");
            overlay.AddCommand<AgentOverlaySetCommand>("set").WithDescription("Run a published agent on another model and effort of its vendor on this node alone.")
                .WithExample("agent", "overlay", "set", "<agent>", "--model", "<model>", "--effort", "<effort>");
            overlay.AddCommand<AgentOverlayClearCommand>("clear").WithDescription("Clear this node's overlay of an agent, so its next launch here runs with its published model spec.")
                .WithExample("agent", "overlay", "clear", "<agent>");
        });
    });

    config.AddBranch("type", type =>
    {
        type.SetDescription("Parcel types define a lifecycle; the modules a project switches on bring them.");
        type.AddCommand<TypeListCommand>("list").WithDescription("List the installed parcel types.").WithExample("type", "list");
    });

    config.AddBranch("flow", flow =>
    {
        flow.SetDescription("Flows are the loops a flow run follows to move a parcel; the modules a project switches on bring them.");
        flow.AddCommand<FlowListCommand>("list").WithDescription("List the flows that govern the project.").WithExample("flow", "list");
        flow.AddCommand<FlowStartCommand>("start").WithDescription("Start a flow run of a flow on a parcel; the daemon advances it from there.").WithExample("flow", "start", "<flow>", "--parcel", "0192a3b4");
    });

    config.AddBranch("definition", definition =>
    {
        definition.SetDescription("A definition is a parcel type, flow, agent, or trigger in project, owner, or module scope; a draft governs nothing until it is published.");
        definition.AddCommand<DefinitionListCommand>("list").WithDescription("List every definition the project sees, drafts and retired versions included; a module-scope one of a module switched off for the project is listed but governs nothing there.").WithExample("definition", "list");
        definition.AddCommand<DefinitionShowCommand>("show").WithDescription("Show one definition and its content.").WithExample("definition", "show", "0192a3b4");
        definition.AddCommand<DefinitionDraftCommand>("draft").WithDescription("Draft a definition from a JSON file in the shape a module ships for its kind.")
            .WithExample("definition", "draft", "flow", "my-flow.json")
            .WithExample("definition", "draft", "parcel-type", "my-type.json", "--fork")
            .WithExample("definition", "draft", "agent", "my-agent.json", "--scope", "owner");
        definition.AddCommand<DefinitionPublishCommand>("publish").WithDescription("Publish a draft so that it governs work.").WithExample("definition", "publish", "0192a3b4");
        definition.AddCommand<DefinitionRetireCommand>("retire").WithDescription("Retire a published definition so that it no longer governs work.").WithExample("definition", "retire", "0192a3b4");
    });

    config.AddBranch("flow-run", flowRun =>
    {
        flowRun.SetDescription("A flow run is one execution of a flow on a parcel; a parcel has at most one live flow run.");
        flowRun.AddCommand<FlowRunListCommand>("list").WithDescription("List a parcel's flow runs, oldest first.").WithExample("flow-run", "list", "--parcel", "0192a3b4");
        flowRun.AddCommand<FlowRunShowCommand>("show").WithDescription("Show one flow run and the steps it entered.").WithExample("flow-run", "show", "0192a3b4");
        flowRun.AddCommand<FlowRunPauseCommand>("pause").WithDescription("Pause a running flow run; a resume performs its current step again, except at a group whose members have all answered and which has not joined, where it joins those answers and enters the group again only if the join refuses.").WithExample("flow-run", "pause", "0192a3b4", "--reason", "\"Waiting on the API owner\"");
        flowRun.AddCommand<FlowRunStopCommand>("stop").WithDescription("Stop a live flow run, releasing its parcel.").WithExample("flow-run", "stop", "0192a3b4", "--reason", "\"Taking this by hand\"");
        flowRun.AddCommand<FlowRunResumeCommand>("resume").WithDescription("Resume a paused flow run; the daemon advances it from there.").WithExample("flow-run", "resume", "0192a3b4");
    });

    config.AddBranch("attention", attention =>
    {
        attention.SetDescription("What needs a person on this node: the paused flow runs this node started, the parcels held because a parcel blocking them closed without releasing them, and the follows held in a parcel's follow queue after a failed start, each kind apart from the others.");
        attention.AddCommand<AttentionListCommand>("list").WithDescription("List the paused flow runs this node started, oldest pause first, then in a section of their own the parcels held because a parcel blocking them closed without releasing them, with the lever that releases each, then in another the follows held after a failed start, in every project the node holds or in the one --project names.")
            .WithExample("attention", "list")
            .WithExample("attention", "list", "--project", "coanda");
    });

    config.AddBranch("portal", portal =>
    {
        portal.SetDescription("The owner's browser view of this node, a page the daemon serves on the loopback under /portal/; a browser reaches it only through a short-lived session that coa portal open hands it.");
        portal.AddCommand<PortalOpenCommand>("open").WithDescription("Open the portal in the default browser with a one-time code that it exchanges, within a minute, for a portal session of the node's owner lasting at most twelve hours.")
            .WithExample("portal", "open");
        portal.AddCommand<PortalCloseCommand>("close").WithDescription("End every live portal session, so each is refused on its next call, and remove every portal code not yet presented, so none can still be exchanged.")
            .WithExample("portal", "close");
    });

    config.AddBranch("window", window =>
    {
        window.SetDescription("The live session a person keeps open for a project, into which the deliver-to-window step sends the project's paused flow runs; a held parcel and a follow held after a failed start are never sent.");
        window.AddCommand<WindowAttachCommand>("attach").WithDescription("Make the session this runs inside the window of the project, replacing any window attached before; run it from inside that session.")
            .WithExample("window", "attach")
            .WithExample("window", "attach", "--project", "coanda");
        window.AddCommand<WindowShowCommand>("show").WithDescription("Show whether the project has a window attached and since when, and its latest delivery and latest failed delivery.")
            .WithExample("window", "show", "--project", "coanda");
        window.AddCommand<WindowLaunchCommand>("launch").WithDescription("Print the one shell line that starts the project's window from the published agent named window; it is the only thing on standard output, so it can be captured and run.")
            .WithExample("window", "launch")
            .WithExample("window", "launch", "--project", "coanda");
    });
});

return await app.RunAsync(args);
