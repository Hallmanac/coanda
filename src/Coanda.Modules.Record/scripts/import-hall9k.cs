// Imports a project's rendered hall9k decisions and lessons as decision and lesson parcels at `recorded`,
// through `coa`. The README in this folder's parent says how to run it and why running it again is safe.
//
// It reads and checks both files completely before its first write. For each entry it then skips the entry
// when the project already holds a parcel of its type, open or closed, whose `original-id` is the entry's id;
// otherwise it completes the earliest open parcel of the type at `recorded` with the entry's title and an
// empty `original-id` (what a stopped run leaves), or creates one, and sets every field the entry gives,
// `original-id` last, so a parcel holding an `original-id` holds all of them.
//
// Reflection-based System.Text.Json is off under native AOT, the default for a file-based app; this script
// reads JSON through JsonDocument alone, and turns AOT off so no trimming analyzer reaches the process code.
#:property PublishAot=false

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

// Ctrl+C ends the run with a message rather than a stack trace; a write it cuts short leaves what a stopped run
// leaves, which the next run completes.
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, pressed) =>
{
    pressed.Cancel = true;
    stop.Cancel();
};
return await Importer.RunAsync(args, stop.Token);

/// <summary>The script's whole run: its arguments, the checks before any write, and the writes.</summary>
internal static class Importer
{
    private const string Usage =
        "Usage: dotnet run --file <this file> -- --project <project> --decisions <decisions.md> --lessons <lessons.md> [--coa <path to coa>]";

    private const string Again =
        "Any parcel this run created and did not finish is completed by the next run over the same files, so run it again once the cause is fixed.";

    public static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        Dictionary<string, string>? options = Options(args);
        if (options is null
            || !options.TryGetValue("project", out string? project)
            || !options.TryGetValue("decisions", out string? decisionsPath)
            || !options.TryGetValue("lessons", out string? lessonsPath))
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }

        RecordFile decisions = RecordFile.Read(decisionsPath, RecordKind.Decision);
        RecordFile lessons = RecordFile.Read(lessonsPath, RecordKind.Lesson);
        string[] problems = [.. decisions.Problems, .. lessons.Problems];
        if (problems.Length > 0)
        {
            Console.Error.WriteLine("Nothing was imported, because the files do not have the rendered shape:");
            foreach (string problem in problems)
            {
                Console.Error.WriteLine($"  {problem}");
            }

            return 1;
        }

        var coa = new Coa(options.GetValueOrDefault("coa", "coa"), project);
        try
        {
            List<Parcel> parcels = await coa.ListAsync(cancellationToken);
            Tally decisionTally = await ImportAsync(coa, parcels, decisions, cancellationToken);
            Tally lessonTally = await ImportAsync(coa, parcels, lessons, cancellationToken);
            Console.WriteLine(decisionTally.Line(RecordKind.Decision.Type));
            Console.WriteLine(lessonTally.Line(RecordKind.Lesson.Type));
            return 0;
        }
        catch (CoaFailed failed)
        {
            Console.Error.WriteLine(failed.Message);
            Console.Error.WriteLine(Again);
            return 1;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine($"Stopped. {Again}");
            return 130;
        }
    }

    /// <summary>The <c>--name value</c> pairs in <paramref name="args"/>, or null when they are not all pairs of a known name.</summary>
    private static Dictionary<string, string>? Options(string[] args)
    {
        string[] known = ["project", "decisions", "lessons", "coa"];
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < args.Length; i += 2)
        {
            if (i + 1 >= args.Length || !args[i].StartsWith("--", StringComparison.Ordinal) || !known.Contains(args[i][2..]))
            {
                return null;
            }

            options[args[i][2..]] = args[i + 1];
        }

        return options;
    }

    /// <summary>Imports every entry of <paramref name="file"/>, in the file's order, keeping <paramref name="parcels"/> current.</summary>
    private static async Task<Tally> ImportAsync(Coa coa, List<Parcel> parcels, RecordFile file, CancellationToken cancellationToken)
    {
        var tally = new Tally();
        string type = file.Kind.Type;
        foreach (Entry entry in file.Entries)
        {
            if (parcels.Any(p => p.Type == type && p.OriginalId == entry.Id))
            {
                tally.Imported++;
                continue;
            }

            Parcel? target = Stopped(parcels, type, entry.Title);
            if (target is null)
            {
                await coa.RunAsync(["parcel", "add", "--type", type, "--stage", "recorded", $"--title={entry.Title}"], cancellationToken);
                parcels.Clear();
                parcels.AddRange(await coa.ListAsync(cancellationToken));
                target = Stopped(parcels, type, entry.Title)
                    ?? throw new CoaFailed($"The {type} parcel created for {entry.Id} is not in coa parcel list --json --all.");
                tally.Created++;
            }
            else
            {
                tally.Completed++;
            }

            foreach ((string field, string value) in file.Kind.Fields(entry))
            {
                await coa.RunAsync(["parcel", "set", target.Id, field, $"--text={value}"], cancellationToken);
            }

            parcels[parcels.IndexOf(target)] = target with { OriginalId = entry.Id };
        }

        return tally;
    }

    /// <summary>
    /// The earliest created open parcel of <paramref name="type"/> at <c>recorded</c> titled <paramref name="title"/>
    /// with an empty <c>original-id</c>: a parcel a stopped run created and did not finish, or null when there is none.
    /// </summary>
    private static Parcel? Stopped(List<Parcel> parcels, string type, string title) =>
        parcels
            .Where(p => p.Type == type && p.Resolution is null && p.Stage == "recorded" && p.Title == title && string.IsNullOrEmpty(p.OriginalId))
            .OrderBy(p => p.CreatedAt)
            .FirstOrDefault();
}

/// <summary>How many parcels one type's import created, found already imported, and completed after a stopped run.</summary>
internal sealed class Tally
{
    public int Created { get; set; }

    public int Imported { get; set; }

    public int Completed { get; set; }

    public string Line(string type) =>
        $"{type}: {Created} created, {Imported} already imported, {Completed} completed after a stopped run.";
}

/// <summary>A parcel as <c>coa parcel list --json</c> shows it, with the one field the import looks it up by.</summary>
internal sealed record Parcel(string Id, string Type, string Stage, string Title, string? Resolution, DateTimeOffset CreatedAt, string? OriginalId);

/// <summary>One entry of a rendered file, with every value the import sets from it.</summary>
internal sealed record Entry(
    string Id, int Line, string Text, string Title, string OriginalDate, string Provenance, string? OriginIncident);

/// <summary>Which of the two rendered files, and the parcel type and fields its entries become.</summary>
internal sealed record RecordKind(string Type, string TextField)
{
    public static readonly RecordKind Decision = new("decision", "claim");

    public static readonly RecordKind Lesson = new("lesson", "lesson");

    /// <summary>The fields to set from <paramref name="entry"/>, in order, with <c>original-id</c> last.</summary>
    public IEnumerable<(string Field, string Value)> Fields(Entry entry)
    {
        yield return (TextField, entry.Text);
        if (entry.OriginIncident is not null)
        {
            yield return ("origin-incident", entry.OriginIncident);
        }

        yield return ("provenance", entry.Provenance);
        yield return ("original-date", entry.OriginalDate);
        yield return ("original-id", entry.Id);
    }
}

/// <summary>A rendered file read in full: its entries in the file's order, and every way it departs from the shape.</summary>
internal sealed partial class RecordFile
{
    private const int TitleLength = 100;

    /// <summary>
    /// The most a value may weigh, in UTF-8 bytes with each double quote and backslash counted twice. Each value
    /// reaches <c>coa</c> as one command-line argument, which is held to 32,767 UTF-16 code units for the whole
    /// command line on Windows, where a double quote or backslash may be escaped with a second character, and to
    /// 128 KiB per argument on Linux; this cap keeps every value inside both with room for the rest of the line,
    /// and well under the daemon's 65,536-character cap on a text field.
    /// </summary>
    private const int ArgumentWeight = 30_000;

    private RecordFile(RecordKind kind, List<Entry> entries, List<string> problems)
    {
        Kind = kind;
        Entries = entries;
        Problems = problems;
    }

    public RecordKind Kind { get; }

    public IReadOnlyList<Entry> Entries { get; }

    /// <summary>Each problem as <c>file:line: what is wrong</c>, the line being the entry's heading.</summary>
    public IReadOnlyList<string> Problems { get; }

    public static RecordFile Read(string path, RecordKind kind)
    {
        List<Entry> entries = [];
        List<string> problems = [];
        if (!File.Exists(path))
        {
            problems.Add($"{path}: no such file.");
            return new RecordFile(kind, entries, problems);
        }

        string[] lines = File.ReadAllText(path, Encoding.UTF8).ReplaceLineEndings("\n").Split('\n');
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);

        // The entries end at the section naming ended entries, which lists citations and holds no entry.
        int ended = Array.FindIndex(lines, l => l.StartsWith(EndedHeading, StringComparison.Ordinal));
        int last = ended < 0 ? lines.Length : ended;
        int index = Array.FindIndex(lines, 0, last, IsHeading);
        while (index >= 0)
        {
            int next = index + 1 < last ? Array.FindIndex(lines, index + 1, last - index - 1, IsHeading) : -1;
            int end = next < 0 ? last : next;
            int lineNumber = index + 1;
            void Problem(string message) => problems.Add($"{path}:{lineNumber}: {message}");

            Match heading = EntryHeading().Match(lines[index]);
            string id = heading.Groups["id"].Value;
            string citation = heading.Groups["citation"].Value;
            string[] body = lines[(index + 1)..end];
            int firstBullet = Array.FindIndex(body, IsBullet);
            string text = string.Join('\n', firstBullet < 0 ? body : body[..firstBullet]).Trim();
            string[] bullets = firstBullet < 0 ? [] : [.. body[firstBullet..].Where(IsBullet)];
            int before = problems.Count;

            if (!heading.Success)
            {
                Problem($"the heading '{lines[index]}' does not name an id of eight hexadecimal characters, optionally followed by a citation in parentheses.");
            }
            else if (seen.TryGetValue(id, out int earlier))
            {
                Problem($"the id {id} is also the id of the entry headed on line {earlier}.");
            }
            else
            {
                seen[id] = lineNumber;
            }

            if (text.Length == 0)
            {
                Problem("the entry has no text between its heading and its first bullet line.");
            }

            // Past the first bullet an entry holds only its labelled bullets, each at most once; any other line
            // would otherwise be dropped from the parcel, so it is refused instead.
            if (firstBullet >= 0)
            {
                foreach ((string line, int stray) in body[firstBullet..].Select((l, i) => (l, index + 2 + firstBullet + i)))
                {
                    if (line.Trim().Length > 0 && Array.FindIndex(BulletLabels, label => line.StartsWith(label, StringComparison.Ordinal)) < 0)
                    {
                        Problem($"line {stray} follows the entry's first bullet line and is not a Recorded, Origin incident, or Supersedes line.");
                    }
                }

                foreach (string label in BulletLabels.Where(label => bullets.Count(b => b.StartsWith(label, StringComparison.Ordinal)) > 1))
                {
                    Problem($"the entry has more than one '{label.Trim()}' line.");
                }
            }

            string? recordedLine = bullets.FirstOrDefault(b => Recorded().IsMatch(b));
            Match recorded = Recorded().Match(recordedLine ?? string.Empty);
            string originalDate = string.Empty;
            string provenance = string.Empty;
            if (!recorded.Success
                || !DateTime.TryParseExact(
                    recorded.Groups["at"].Value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime at))
            {
                Problem("the entry has no '- Recorded <yyyy-MM-dd HH:mm:ss>Z, <provenance>' line.");
            }
            else
            {
                originalDate = at.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
                provenance = recorded.Groups["provenance"].Value;
                if (string.IsNullOrWhiteSpace(provenance))
                {
                    Problem("the Recorded line has no text after its comma.");
                }
            }

            string? originIncident = Labelled(bullets, "Origin incident:", Problem);
            string? supersedes = Labelled(bullets, "Supersedes:", Problem);
            if (originIncident is not null && kind == RecordKind.Lesson)
            {
                Problem("a lesson has an Origin incident line, and the lesson type has no field to hold it.");
            }

            if (citation.Length > 0)
            {
                provenance = $"{provenance}\nCited as: {citation}";
            }

            if (supersedes is not null)
            {
                provenance = $"{provenance}\nSupersedes: {supersedes}";
            }

            foreach ((string field, string value) in new[] { (kind.TextField, text), ("provenance", provenance), ("origin-incident", originIncident ?? string.Empty) })
            {
                int weight = Encoding.UTF8.GetByteCount(value) + value.Count(c => c is '"' or '\\');
                if (weight > ArgumentWeight)
                {
                    Problem(
                        $"its {field} weighs {weight} (UTF-8 bytes, with each double quote and backslash counted twice), "
                        + $"and a value passed to coa as one command-line argument weighs at most {ArgumentWeight}.");
                }
            }

            if (problems.Count == before)
            {
                entries.Add(new Entry(id, lineNumber, text, Title(id, text), originalDate, provenance, originIncident));
            }

            index = next;
        }

        return new RecordFile(kind, entries, problems);
    }

    /// <summary>
    /// The entry's title: its first paragraph, with each line break and the spaces and tabs around it made one space, when that is at most 100 UTF-16 code units, and
    /// otherwise the first 100 cut back to the last white space, never through a surrogate pair, trimmed and
    /// followed by three periods; then, in both cases, a space and the id in parentheses, so every title is unique.
    /// </summary>
    public static string Title(string id, string text)
    {
        string paragraph = LineBreak().Replace(ParagraphBreak().Split(text)[0], " ").Trim();
        if (paragraph.Length > TitleLength)
        {
            string cut = paragraph[..(char.IsHighSurrogate(paragraph[TitleLength - 1]) ? TitleLength - 1 : TitleLength)];
            int space = -1;
            for (int i = cut.Length - 1; i > 0 && space < 0; i--)
            {
                space = char.IsWhiteSpace(cut[i]) ? i : -1;
            }

            paragraph = $"{(space > 0 ? cut[..space] : cut).Trim()}...";
        }

        return $"{paragraph} ({id})";
    }

    /// <summary>The text after <paramref name="label"/> and the space after it on the first bullet carrying it, or null when none does.</summary>
    private static string? Labelled(string[] bullets, string label, Action<string> problem)
    {
        string? line = bullets.FirstOrDefault(b => b.StartsWith($"- {label}", StringComparison.Ordinal));
        if (line is null)
        {
            return null;
        }

        string value = line[(label.Length + 2)..];
        value = value.StartsWith(' ') ? value[1..] : value;
        if (string.IsNullOrWhiteSpace(value))
        {
            problem($"the {label[..^1]} line has no text after its colon.");
        }

        return value;
    }

    private static bool IsHeading(string line) => line.StartsWith("## ", StringComparison.Ordinal);

    private static bool IsBullet(string line) => line.StartsWith("- ", StringComparison.Ordinal);

    /// <summary>How each line an entry may hold after its first bullet line begins.</summary>
    private static readonly string[] BulletLabels = ["- Recorded ", "- Origin incident:", "- Supersedes:"];

    /// <summary>The heading of the section a rendered decisions file closes with, naming ended entries by citation.</summary>
    private const string EndedHeading = "## Ended";

    /// <summary>An entry's heading: its id, and the citation in parentheses an entry older than the store kept.</summary>
    [GeneratedRegex(@"^## [ \t]*(?<id>[0-9a-fA-F]{8})(?: \((?<citation>[^()]*\S[^()]*)\))?[ \t]*$")]
    private static partial Regex EntryHeading();

    [GeneratedRegex(@"^- Recorded (?<at>\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2})Z, ?(?<provenance>.*)$")]
    private static partial Regex Recorded();

    [GeneratedRegex(@"\n[ \t]*\n")]
    private static partial Regex ParagraphBreak();

    [GeneratedRegex(@"[ \t]*\n[ \t]*")]
    private static partial Regex LineBreak();
}

/// <summary>A <c>coa</c> run that exited non-zero, with what it printed.</summary>
internal sealed class CoaFailed(string message) : Exception(message);

/// <summary>Runs <c>coa</c> against one project, found on the PATH unless a path is named.</summary>
internal sealed class Coa(string path, string project)
{
    /// <summary>Every parcel the project holds, open or closed, oldest first.</summary>
    public async Task<List<Parcel>> ListAsync(CancellationToken cancellationToken)
    {
        string json = await RunAsync(["parcel", "list", "--json", "--all"], cancellationToken);
        using JsonDocument document = JsonDocument.Parse(json);
        return [.. document.RootElement.EnumerateArray().Select(Parcel)];
    }

    /// <summary>Runs <c>coa</c> with <paramref name="arguments"/> and the project, and returns what it wrote, or throws when it exits non-zero.</summary>
    public async Task<string> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardErrorEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        start.ArgumentList.Add("--project");
        start.ArgumentList.Add(project);

        using Process process = Start(start);
        Task<string> output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        string written = await output;
        string failed = await error;
        return process.ExitCode == 0
            ? written
            : throw new CoaFailed($"coa {arguments[0]} {arguments[1]} exited {process.ExitCode}: {(written + failed).Trim()}");
    }

    private static Process Start(ProcessStartInfo start)
    {
        try
        {
            return Process.Start(start) ?? throw new CoaFailed($"{start.FileName} did not start.");
        }
        catch (Win32Exception failed)
        {
            throw new CoaFailed($"{start.FileName} did not start ({failed.Message}). Put coa on the PATH, or name it with --coa <path>.");
        }
    }

    private static Parcel Parcel(JsonElement parcel)
    {
        string? originalId = parcel.GetProperty("fields").EnumerateArray()
            .Where(f => f.GetProperty("name").GetString() == "original-id")
            .Select(f => f.GetProperty("value") is { ValueKind: JsonValueKind.Object } value && value.TryGetProperty("text", out JsonElement text)
                ? text.GetString()
                : null)
            .FirstOrDefault();
        return new Parcel(
            parcel.GetProperty("id").GetString() ?? string.Empty,
            parcel.GetProperty("type").GetString() ?? string.Empty,
            parcel.GetProperty("stage").GetString() ?? string.Empty,
            parcel.GetProperty("title").GetString() ?? string.Empty,
            parcel.TryGetProperty("resolution", out JsonElement resolution) ? resolution.GetString() : null,
            parcel.GetProperty("createdAt").GetDateTimeOffset(),
            originalId);
    }
}
