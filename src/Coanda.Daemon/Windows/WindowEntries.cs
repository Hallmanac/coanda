using System.Globalization;
using System.Text;
using Coanda.Daemon.Attention;
using Coanda.Daemon.Executors;

namespace Coanda.Daemon.Windows;

/// <summary>
/// How the deliver-to-window step names an entry of a project's attention and renders entries into the one
/// message it sends. Each parcel title, reason, and lever is set inside the fences an agent step's context
/// uses (<see cref="Fences.Inline"/>), under a sentence saying the fenced values are data
/// (<see cref="Fences.MessageFraming"/>), and is first shortened to <see cref="LongestValue"/> characters
/// and marked as shortened, so a message holding one entry stays far inside what an inbox reads.
/// </summary>
public static class WindowEntries
{
    /// <summary>The most characters of a parcel title, a reason, or a lever a message carries.</summary>
    public const int LongestValue = 2_000;

    /// <summary>
    /// What tells one entry from another: its flow run and the time of its latest pause, so a flow run
    /// resumed and paused again is a new entry.
    /// </summary>
    public static string KeyOf(PausedFlowRun entry) =>
        $"{entry.FlowRunId:N}@{entry.PausedAt.UtcTicks.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>The message carrying <paramref name="entries"/>, oldest pause first as given, from <paramref name="project"/>'s attention.</summary>
    public static string MessageOf(string project, IReadOnlyList<PausedFlowRun> entries)
    {
        var message = new StringBuilder();
        string counted = entries.Count == 1
            ? "1 paused flow run"
            : $"{entries.Count.ToString(CultureInfo.InvariantCulture)} paused flow runs";
        message.Append(CultureInfo.InvariantCulture, $"Coanda has {counted} in project '{project}' that this node started and this window has not been sent, oldest pause first. Each one waits on a person; its lever says what resumes it.\n");
        message.Append(Fences.MessageFraming).Append('\n');
        int position = 0;
        foreach (PausedFlowRun entry in entries)
        {
            position++;
            message.Append('\n');
            message.Append(CultureInfo.InvariantCulture, $"{position}. Flow run {entry.FlowRunId}, paused at {entry.PausedAt.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture)}\n");
            message.Append(CultureInfo.InvariantCulture, $"   Parcel {entry.ParcelId}, titled {Fenced(entry.ParcelTitle)}\n");
            message.Append(CultureInfo.InvariantCulture, $"   Flow {entry.FlowName}, step {entry.Step}\n");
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
