using Coanda.Core;
using Coanda.Daemon.Definitions;
using Coanda.Sdk.Commands;

namespace Coanda.Daemon.FlowRuns;

/// <summary>The lever a pause carries when nothing more specific names what a person acts on.</summary>
public static class FlowRunLevers
{
    /// <summary>Names the step a resume performs again.</summary>
    public static string PerformAgain(string step) => $"Resume the flow run to perform step '{step}' again.";

    /// <summary>
    /// Names the way out of a flow run whose step <paramref name="step"/> names an agent that module <paramref name="module"/>
    /// ships, while that module is switched off for <paramref name="project"/>: switching it on, then a resume that
    /// performs the step again.
    /// </summary>
    public static string ModuleSwitchedOff(string project, string module, string step) =>
        CopiedCommand.MayCarryAll(project, module)
            ? $"Switch module '{module}' on for the project (coa project module on {project} {module}), then resume the flow run to perform step '{step}' again."
            : $"Switch module '{module}' on for the project, then resume the flow run to perform step '{step}' again. {CopiedCommand.Withheld("coa project module on")}";

    /// <summary>Names the members of group step <paramref name="group"/> a resume performs again, on the same visit: those with no answer.</summary>
    public static string MembersAgain(string group, IEnumerable<string> members) =>
        $"Resume the flow run to perform again the members of group step '{group}' with no answer ({string.Join(", ", members.Select(m => $"'{m}'"))}); the answers already recorded stand.";

    /// <summary>Names the way out of a flow run at a group step that breaks a rule of a group: a resume pauses it again.</summary>
    public static string GroupBroken(string group) =>
        $"Stop the flow run; group step '{group}' breaks a rule of a group in the flow version the flow run keeps, so a resume pauses it again.";

    /// <summary>Names what a person acts on when a group member's agent holds the edit tool: the agent as published, which a resume launches.</summary>
    public static string EditToolHeld(string member, string agent) =>
        $"Publish a version of agent '{agent}' without the edit tool and resume the flow run to perform member '{member}' again, or stop the flow run.";

    /// <summary>
    /// Names what a person acts on when this node's overlay of a step's agent was set against another vendor than the
    /// published agent's: the overlay, set again against the published agent or cleared by <paramref name="commands"/>,
    /// before a resume performs the step again. With no commands, since a name they would carry may not stand in a
    /// copied command (<see cref="AgentOverlayService.Commands"/>), the lever says why none is given.
    /// </summary>
    public static string OverlayVendorChanged(string step, string? commands) =>
        commands is null
            ? $"Set this node's overlay of the agent again or clear it, then resume the flow run to perform step '{step}' again. {CopiedCommand.Withheld("coa agent overlay set or coa agent overlay clear")}"
            : $"Set this node's overlay of the agent again or clear it ({commands}), then resume the flow run to perform step '{step}' again.";

    /// <summary>Names the way out of a flow run that has spawned as many agents as its flow allows: a resume cannot spawn another.</summary>
    public static string SpawnCapReached(string flow) =>
        $"Stop the flow run; flow '{flow}' allows no more spawns, so a resume cannot perform another agent step.";

    /// <summary>Names the way out of a flow run whose current step no transition's visit cap allows another visit to: a resume pauses it again.</summary>
    public static string VisitCapsSpent(string step) =>
        $"Stop the flow run; every transition out of step '{step}' has spent its visit cap, so a resume pauses it again.";

    /// <summary>Names the way out of a flow run deeper in its chain than its flow's follow allows: a resume pauses it again.</summary>
    public static string DepthCapReached(string flow) =>
        $"Stop the flow run; it is past the depth cap of flow '{flow}''s follow, so a resume pauses it again.";

    /// <summary>Names the way out of a flow run whose budget, or its chain's, is spent: a resume pauses it again.</summary>
    public static string BudgetReached() =>
        "Stop the flow run; its budget is spent, so a resume pauses it again before any agent step.";

    /// <summary>
    /// Names the way out of a flow run whose step <paramref name="step"/> refused the answer step <paramref name="from"/>
    /// recorded: a resume performs the step again on that same answer, so it pauses again while what refused it stands.
    /// </summary>
    public static string AnswerReadAgain(string step, string from) =>
        $"Stop the flow run, or change what refused the answer; a resume performs step '{step}' again on the same answer of step '{from}', so it pauses again while that refuses it.";

    /// <summary>
    /// Names the way out of a flow run whose parcel <paramref name="parcelId"/> keeps a version of its type
    /// <paramref name="type"/> that may not derive what the answer lists, while the version the project holds now may:
    /// no resume derives from the parcel while it keeps that version, so the way forward is to stop the flow run,
    /// migrate the parcel onto the version held now, and enter the stage again.
    /// </summary>
    public static string TypeVersionKept(string type, Guid parcelId) =>
        $"Stop the flow run, migrate parcel {Ids.Short(parcelId)} onto the version of type '{type}' the project holds now (coa parcel migrate {Ids.Short(parcelId)}), and move it to its type's paused stage and back to enter the stage again; the parcel keeps an earlier version of type '{type}', so a resume pauses again.";

    /// <summary>
    /// Names the way out of a flow run whose step <paramref name="step"/> may not write the field <paramref name="field"/>
    /// of its parcel at all: the parcel's type version declares no such field, a module owns it, or the parcel is
    /// closed. No answer and no change a resume makes lets the step write it, so a resume pauses again.
    /// </summary>
    public static string FieldUnwritable(string step, string field) =>
        $"Stop the flow run; step '{step}' may not write field '{field}' of the flow run's parcel, and no answer changes that, so a resume pauses again.";
}
