using System.Globalization;
using Coanda.Core;
using Coanda.Daemon.Api.Endpoints;

namespace Coanda.Cli.Commands;

/// <summary>
/// What <c>coa attention list</c> asks the daemon and prints, as plain text built from the daemon's views
/// alone, so a test over the endpoint can read exactly what a person would: the paused flow runs in one table, then,
/// under a heading of their own, the parcels held because a blocker closed without releasing them in another, then,
/// under a heading of their own, the follows held after a failed start in a third. Every row and
/// sentence it returns has its control characters escaped; the command escapes the row's cells as markup where it
/// prints them.
/// </summary>
internal static class AttentionRendering
{
    public static readonly string[] Columns = ["Project", "Flow run", "Parcel", "Title", "Flow", "Step", "Reason", "Lever", "Paused"];

    /// <summary>The columns of the held parcels' table.</summary>
    public static readonly string[] ParcelColumns = ["Project", "Parcel", "Title", "Stage", "Flow", "Not released by", "Still open", "Lever", "Held"];

    /// <summary>The heading line printed above the held parcels' table.</summary>
    public const string ParcelHeading = "Parcels held because a parcel blocking them closed without releasing them:";

    /// <summary>The columns of the held follows' table.</summary>
    public static readonly string[] HeldColumns = ["Project", "Parcel", "Title", "Flow", "Follows flow run", "Failure", "Failed", "Tried again"];

    /// <summary>The heading line printed above the held follows' table.</summary>
    public const string HeldHeading = "Follows held in a parcel's follow queue after a failed start:";

    /// <summary>The width the table is written at when the output is not a terminal, wide enough that no row wraps.</summary>
    public const int UnwrappedWidth = 1000;

    /// <summary>The columns holding free text, which wrap in a narrow terminal; every other column keeps to one line.</summary>
    private static readonly string[] Free = ["Title", "Reason", "Lever", "Failure", "Tried again", "Not released by", "Still open"];

    /// <summary>Whether <paramref name="column"/> holds free text, and so may wrap.</summary>
    public static bool Wraps(string column) => Free.Contains(column, StringComparer.Ordinal);

    /// <summary>The loopback path the command reads: every project's attention, or only <paramref name="project"/>'s when it is given.</summary>
    public static string PathFor(string? project) => WithProject("/attention", project);

    /// <summary>The loopback path of the entries held apart from the paused flow runs, every project's or only <paramref name="project"/>'s.</summary>
    public static string HeldPathFor(string? project) => WithProject("/attention/held", project);

    public static string[] Row(AttentionView entry) => Escaped(
    [
        entry.Project,
        Ids.Short(entry.FlowRunId),
        Ids.Short(entry.ParcelId),
        entry.ParcelTitle,
        entry.FlowName,
        entry.Step,
        entry.Reason,
        entry.Lever,
        entry.PausedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
    ]);

    /// <summary>
    /// The row of a held parcel, or null for a held entry of any other kind. Its blockers that will not release it are
    /// each given with why, or, for a hold recorded before the hold kept its blockers, the reason the hold recorded; and
    /// the entry's other blockers not yet closed by their short ids, or "none".
    /// </summary>
    public static string[]? ParcelRow(HeldView entry) =>
        entry is { Kind: HeldView.ParcelKind, Parcel: { } parcel }
            ? Escaped(
            [
                entry.Project,
                Ids.Short(entry.ParcelId),
                entry.ParcelTitle,
                parcel.Stage,
                parcel.Flow,
                parcel.NotReleasing.Count == 0
                    ? parcel.Reason
                    : string.Join("; ", parcel.NotReleasing.Select(b => b.Why)),
                parcel.StillOpen.Count == 0
                    ? "none"
                    : string.Join(", ", parcel.StillOpen.Select(Ids.Short)),
                parcel.Lever,
                parcel.HeldAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            ])
            : null;

    /// <summary>
    /// The row of a held follow, or null for a held entry of a kind this command does not know, which it leaves out.
    /// </summary>
    public static string[]? HeldRow(HeldView entry) =>
        entry is { Kind: HeldView.FollowKind, Follow: { } follow }
            ? Escaped(
            [
                entry.Project,
                Ids.Short(entry.ParcelId),
                entry.ParcelTitle,
                follow.Flow,
                Ids.Short(follow.FollowedFlowRunId),
                follow.Failure,
                follow.FailedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                follow.Retry,
            ])
            : null;

    /// <summary>
    /// The sentence printed in place of the first table when no flow run is paused but a parcel or a follow is held, in
    /// <paramref name="project"/> when one was named.
    /// </summary>
    public static string NothingPaused(string? project) =>
        project is null
            ? "No flow run on this node is paused."
            : $"No flow run in project '{Printable.Text(project.Trim())}' is paused on this node.";

    /// <summary>The sentence printed when nothing at all needs a person, in <paramref name="project"/> when one was named.</summary>
    public static string Nothing(string? project) =>
        project is null
            ? "Nothing on this node needs a person."
            : $"Nothing in project '{Printable.Text(project.Trim())}' needs a person on this node.";

    private static string WithProject(string path, string? project) =>
        project is null
            ? path
            : $"{path}?project={Uri.EscapeDataString(project)}";

    private static string[] Escaped(string[] cells) => [.. cells.Select(Printable.Text)];
}
