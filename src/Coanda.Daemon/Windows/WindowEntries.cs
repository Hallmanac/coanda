using System.Globalization;
using System.Text;
using Coanda.Daemon.Attention;
using Coanda.Daemon.Executors;

namespace Coanda.Daemon.Windows;

/// <summary>
/// How the deliver-to-window step names an entry of a project's attention and renders entries into the one
/// message it sends. Every string the daemon does not compose itself (the project name, each parcel title,
/// reason, and lever, and the flow and step names that registration or a definition supplies) is folded onto
/// one line and set inside the fences an agent step's context uses (<see cref="Fences.Inline"/>), below the
/// sentence that opens the message and says the fenced values are data (<see cref="Fences.MessageFraming"/>),
/// and is first shortened to <see cref="LongestValue"/> characters and marked as shortened, so no value can
/// start a line of its own and a message holding one entry stays far inside what an inbox reads.
/// </summary>
public static class WindowEntries
{
    /// <summary>The most characters of any one fenced value a message carries: the project name, a parcel title, a flow or step name, a reason, or a lever.</summary>
    public const int LongestValue = 2_000;

    /// <summary>
    /// What tells one entry from another: its flow run and the time of its latest pause, so a flow run
    /// resumed and paused again is a new entry; for a held parcel, which has no flow run, the parcel and the
    /// time of its hold.
    /// </summary>
    public static string KeyOf(AttentionEntry entry) =>
        entry.FlowRunId is Guid flowRun
            ? $"{flowRun:N}@{entry.PausedAt.UtcTicks.ToString(CultureInfo.InvariantCulture)}"
            : $"held:{entry.ParcelId:N}@{entry.PausedAt.UtcTicks.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>The message carrying <paramref name="entries"/>, oldest pause first as given, from <paramref name="project"/>'s attention.</summary>
    public static string MessageOf(string project, IReadOnlyList<AttentionEntry> entries)
    {
        var message = new StringBuilder();
        message.Append(Fences.MessageFraming).Append('\n');
        string count = entries.Count.ToString(CultureInfo.InvariantCulture);
        string opening = entries.All(e => e.FlowRunId is not null)
            ? $"Coanda has {(entries.Count == 1 ? "1 paused flow run" : $"{count} paused flow runs")} in project {Fenced(project)} that this node started and this window has not been sent, oldest pause first. Each one waits on a person; its lever says what resumes it."
            : $"Coanda has {(entries.Count == 1 ? "1 entry" : $"{count} entries")} of attention in project {Fenced(project)} that this window has not been sent, oldest first: paused flow runs this node started, and parcels held because a parcel blocking them closed without releasing them. Each one waits on a person; its lever says what moves it.";
        message.Append(opening).Append('\n');
        int position = 0;
        foreach (AttentionEntry entry in entries)
        {
            position++;
            message.Append('\n');
            string at = entry.PausedAt.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            if (entry.FlowRunId is Guid flowRun)
            {
                message.Append(CultureInfo.InvariantCulture, $"{position}. Flow run {flowRun}, paused at {at}\n");
                message.Append(CultureInfo.InvariantCulture, $"   Parcel {entry.ParcelId}, titled {Fenced(entry.ParcelTitle)}\n");
                message.Append(CultureInfo.InvariantCulture, $"   Flow {Fenced(entry.FlowName)}, step {Fenced(entry.Step)}\n");
            }
            else
            {
                message.Append(CultureInfo.InvariantCulture, $"{position}. Parcel {entry.ParcelId}, held at {at}, titled {Fenced(entry.ParcelTitle)}\n");
                message.Append(CultureInfo.InvariantCulture, $"   Flow {Fenced(entry.FlowName)}, not started\n");
            }

            message.Append(CultureInfo.InvariantCulture, $"   Reason: {Fenced(entry.Reason)}\n");
            message.Append(CultureInfo.InvariantCulture, $"   Lever: {Fenced(entry.Lever)}\n");
        }

        return message.ToString();
    }

    /// <summary>
    /// <paramref name="value"/> inside its fence, shortened to <see cref="LongestValue"/> characters when it is
    /// longer, with a note after the fence saying it was and how long it is whole.
    /// </summary>
    public static string Fenced(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length <= LongestValue)
        {
            return Fences.Inline(value);
        }

        // A cut between the two halves of a surrogate pair would leave half a character behind.
        int cut = char.IsHighSurrogate(value[LongestValue - 1]) ? LongestValue - 1 : LongestValue;
        return $"{Fences.Inline(value[..cut])} (shortened: the first {cut.ToString("N0", CultureInfo.InvariantCulture)} of its {value.Length.ToString("N0", CultureInfo.InvariantCulture)} characters)";
    }
}
