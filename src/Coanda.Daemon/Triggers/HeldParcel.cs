using Coanda.Core;
using Coanda.Sdk.Commands;

namespace Coanda.Daemon.Triggers;

/// <summary>
/// A parcel whose entry into a bound stage no longer waits, since a parcel blocking it at the entry closed in a way
/// that never releases it: with a resolution its type does not list as releasing, or under a type version this node
/// does not hold. No relation is ever removed and a closed parcel never closes again, so nothing would end such a
/// wait; the trigger loop takes the entry out of <see cref="WaitingEntries"/> instead and records it here, and the
/// attention query lists it as held. A person releases it by starting its stage's flow by hand or by closing it.
/// The loop deletes the document when the parcel closes, moves, or releases a flow run, and the attention query
/// lists it only while the parcel is open, has not moved since the entry, and has had no flow run attached since,
/// so a hold a person has already acted on is never shown. One document per parcel in the parcel's project, named
/// by the entry's version in the parcel's stream; like a wait, it is a judgement from this node's view and is
/// never written to the ledger.
/// </summary>
public sealed class HeldParcel
{
    /// <summary>The parcel's id.</summary>
    public Guid Id { get; set; }

    /// <summary>The version of the parcel's stream its entry event holds.</summary>
    public long Version { get; set; }

    /// <summary>The stage the parcel entered.</summary>
    public string Stage { get; set; } = string.Empty;

    /// <summary>The flow the parcel's type binds to that stage, which did not start.</summary>
    public string Flow { get; set; } = string.Empty;

    /// <summary>Why it is held: each blocker that will not release it, and why not.</summary>
    public string Reason { get; set; } = string.Empty;

    /// <summary>Every parcel that blocked the parcel at the entry, as it stood at the entry.</summary>
    public List<Guid> Blockers { get; set; } = [];

    /// <summary>The blockers the trigger loop judged will never release the parcel, each with what it closed as.</summary>
    public List<RefusingBlocker> Refusing { get; set; } = [];

    /// <summary>When this node recorded the hold.</summary>
    public DateTimeOffset HeldAt { get; set; }

    /// <summary>
    /// What a person acts on to release the parcel, as the attention query gives it. The command names
    /// <paramref name="project"/>, the parcel's project, since the attention list spans every project. The
    /// command is given only when the flow name and the project name may both stand in a copied command
    /// (<see cref="CopiedCommand.MayCarry"/>), since neither is quoted and a person copies it into a shell; otherwise
    /// the lever says why no command is given and names neither, which the attention entry carries in fields of its own.
    /// The parcel's short id is always eight hex digits (<see cref="Ids.Short"/>).
    /// </summary>
    public string Lever(string project) =>
        CopiedCommand.MayCarryAll(Flow, project)
            ? $"Start flow '{Flow}' on the parcel by hand (coa flow start {Flow} --parcel {Ids.Short(Id)} --project {project}), or close the parcel."
            : NoCommand;

    /// <summary>The lever when the flow name or the project name is not a plain name.</summary>
    private const string NoCommand =
        "No coa flow start command is given, because the flow name or the project name is not a plain name (letters, digits, hyphens, and underscores, not starting with a hyphen). Release the parcel by starting its stage's flow by hand, or close the parcel.";
}
