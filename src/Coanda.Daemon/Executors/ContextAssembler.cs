using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using Coanda.Core.Definitions;
using Coanda.Core.Flows;
using Coanda.Core.FlowRuns;
using Coanda.Core.Parcels;
using Coanda.Daemon.FlowRuns;

namespace Coanda.Daemon.Executors;

/// <summary>
/// Builds the per-parcel context body a step's spawn carries. It reads only the parcel record, the
/// step, the visits of the flow run the step runs on, and what the step's other sources read
/// (<see cref="SourceReads"/>); it never takes the agent definition, so the persona reaches the
/// executor only through the definition on the spawn and is never folded into the context. It opens
/// with <see cref="Fences.Framing"/> and a blank line; six fixed lines come next; after them, one
/// entry per field the step declares, in the step's order, holding the field's value or "not set";
/// after those, each source the step declares, in the step's order: a step of the same flow on one
/// line holding its latest recorded visit on this flow run or saying it has not run on this flow run
/// yet; a step of a named flow on one line holding its latest recording on this parcel or saying none
/// was made; the open parcels of a named type; the parcel's origin; the parcels the flow run derived
/// (<see cref="DerivedLines"/>), which are the ids its derive-parcels results list, each once, in derive
/// order, at most the source's limit or the type source's default of the most recently derived, under a
/// first line counting them and a line counting any earlier ones left out, each laid out as the origin
/// parcel is with its resolution or that it is still open, a parcel the record lacks and a flow run that
/// derived nothing each in one line saying so; and a session source's kept prompt
/// and transcript, each on its own line naming where its verified copy was given or stating why none
/// was (<see cref="SessionLines"/>). Each value is folded onto its
/// own line, so a title, a field value, or a recorded answer holding a line break cannot start a
/// labelled line of its own, and every field entry begins with <see cref="FieldLabel"/> and every
/// source line with <see cref="SourceLabel"/>, or with a hyphen, after any number of spaces, under
/// such a line, so none reads as one of the fixed labels. The title, every field value (a text, each
/// item of a list, a reference's id and URL), every recorded answer, and every project, type, flow,
/// stage, step, and field name sits inside an inline fence it cannot close (<see cref="Fences.Inline"/>):
/// a name comes from registration and definitions, which a module or a peer's ledger can supply, so it
/// is fenced as a value is. The labels and the assembler's own words stay outside every fence, so an
/// unset field and a text reading "not set" differ. The whole context is at most <see cref="Cap"/>
/// characters: one that would pass it keeps the longest prefix of whole lines that fits, from the
/// framing sentence on, and ends with one line outside every fence beginning with <see cref="CutLabel"/>
/// that says how much was left out (<see cref="AssembledContext"/>).
/// </summary>
public static class ContextAssembler
{
    /// <summary>The word every field entry's first line begins with.</summary>
    public const string FieldLabel = "Field";

    /// <summary>The word every source line begins with.</summary>
    public const string SourceLabel = "Source";

    /// <summary>The word the line closing a context the cap cut begins with.</summary>
    public const string CutLabel = "Cut";

    /// <summary>
    /// The most characters a context holds, closing line included, counted as <see cref="string.Length"/>
    /// counts them (the convention <see cref="ParcelCaps"/> uses). One parcel at its value caps renders
    /// to over three million characters and a type source lists up to fifty, while recorded answers
    /// and imported values have no cap at all, so only a cap on the whole bounds what a step is given.
    /// </summary>
    public const int Cap = 200_000;

    public const string NotSet = "not set";

    /// <summary>What a source line says of a step with no recorded visit on the flow run.</summary>
    public const string NotRun = "has not run on this flow run yet";

    /// <summary>
    /// Writes a recorded answer or result as compact JSON whose text reads as written: characters such
    /// as <c>&lt;</c>, <c>&amp;</c>, an apostrophe, and non-ASCII letters are not escaped. The context
    /// is never embedded in HTML, which is what the relaxed encoder's caution concerns, and the
    /// flow's canonical JSON and hash never use these options.
    /// </summary>
    private static readonly JsonSerializerOptions SourceJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <param name="parcel">The parcel the step's flow run is on.</param>
    /// <param name="step">The step about to spawn.</param>
    /// <param name="visits">Every visit of the flow run the step runs on, in the order entered (<see cref="FlowRun.Steps"/>).</param>
    /// <param name="reads">What the step's sources of a named flow, a type, the origin, the derived parcels, or a session read from this node's record.</param>
    public static string Assemble(Parcel parcel, FlowStep step, IReadOnlyList<FlowRunStepEntry> visits, SourceReads reads) =>
        AssembleCapped(parcel, step, visits, reads).Text;

    /// <summary>
    /// The context <see cref="Assemble"/> returns, with how many lines and characters of the context
    /// assembled without the cap were left out of it, so the caller can say a step ran on a cut context.
    /// </summary>
    /// <inheritdoc cref="Assemble" path="/param"/>
    public static AssembledContext AssembleCapped(Parcel parcel, FlowStep step, IReadOnlyList<FlowRunStepEntry> visits, SourceReads reads) =>
        Capped(Uncut(parcel, step, visits, reads));

    /// <summary>The context's lines as they are before the cap, in order.</summary>
    internal static string[] Uncut(Parcel parcel, FlowStep step, IReadOnlyList<FlowRunStepEntry> visits, SourceReads reads)
    {
        ArgumentNullException.ThrowIfNull(parcel);
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(visits);
        ArgumentNullException.ThrowIfNull(reads);

        string[] fixedLines =
        [
            $"Parcel: {parcel.Id}",
            $"Project: {Fences.Inline(parcel.Project)}",
            $"Type: {Fences.Inline(parcel.TypeName)}",
            $"Stage: {Fences.Inline(parcel.Stage)}",
            $"Title: {Fences.Inline(parcel.Title)}",
            $"Step: {Fences.Inline(step.Name)}",
        ];

        return
        [
            Fences.Framing,
            string.Empty,
            .. fixedLines,
            .. step.Fields.SelectMany(field => FieldLines(field, parcel.ValueOf(field))),
            .. step.Sources.SelectMany((source, index) => source switch
            {
                { Session: { } session } => SessionLines(session, index + 1, reads),
                { Derived: true } => DerivedLines(visits, source.Limit ?? FlowSource.DefaultLimit, reads),
                { Flow: null, Type: null, Origin: null, Step: { } own } => [SourceLine(own, visits)],
                { Flow: { } flow } => [NamedFlowLine(flow, source.Step ?? string.Empty, reads.FlowRuns)],
                { Type: { } type } => TypeLines(type, source.Limit ?? FlowSource.DefaultLimit, parcel.Id, reads),
                _ => OriginLines(parcel, reads),
            }),
        ];
    }

    /// <summary>
    /// <paramref name="lines"/> joined with line feeds when that fits <see cref="Cap"/>. Otherwise the
    /// longest prefix of them that fits with its closing line (<see cref="CutLine"/>), so that keeping
    /// one more line, with the closing line that would then be written, would pass the cap. Every
    /// value is fenced inline on its own line, so a prefix of whole lines never leaves a fence open.
    /// </summary>
    internal static AssembledContext Capped(string[] lines)
    {
        int whole = lines.Sum(line => line.Length) + Math.Max(0, lines.Length - 1);
        if (whole <= Cap)
        {
            return new AssembledContext(string.Join('\n', lines), 0, 0);
        }

        // kept counts the prefix's lines and prefix is their length joined by line feeds; the cut
        // context is the prefix, one more line feed, and the closing line.
        int kept = 0;
        int prefix = 0;
        while (kept < lines.Length)
        {
            int longer = kept == 0 ? lines[0].Length : prefix + 1 + lines[kept].Length;
            if (longer + 1 + CutLine(lines.Length - kept - 1, whole - longer).Length > Cap)
            {
                break;
            }

            prefix = longer;
            kept++;
        }

        int linesLeftOut = lines.Length - kept;
        int charactersLeftOut = whole - prefix;
        string closing = CutLine(linesLeftOut, charactersLeftOut);
        return new AssembledContext(
            kept == 0 ? closing : $"{string.Join('\n', lines, 0, kept)}\n{closing}",
            linesLeftOut,
            charactersLeftOut);
    }

    /// <summary>
    /// The line closing a context the cap cut: that it was cut, how much of it was left out, and that
    /// the step's files are still there, since a line left out may have been the one naming them.
    /// </summary>
    internal static string CutLine(int lines, int characters) =>
        $"{CutLabel}: this context was cut at its cap of {Count(Cap)} characters, leaving out its last {Counted(lines, "line")}, {Counted(characters, "character")} in all. Every file this step was given under .coanda/ is still there to read, including any that a line left out named.";

    private static string Counted(int count, string noun) => $"{Count(count)} {noun}{(count == 1 ? string.Empty : "s")}";

    private static string Count(int count) => count.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>
    /// The parcel's derived-from relation an origin source reads: the first one its stream records, or
    /// null when it records none. It is not <see cref="Parcel.Origin"/>, which keys a parcel to the cause
    /// that created it.
    /// </summary>
    public static ParcelRelation? OriginOf(Parcel parcel)
    {
        ArgumentNullException.ThrowIfNull(parcel);
        return parcel.Relations.FirstOrDefault(relation => string.Equals(relation.Kind, RelationKinds.DerivedFrom, StringComparison.Ordinal));
    }

    /// <summary>
    /// A source's line: the step's latest visit on the flow run that recorded an answer or result, with
    /// that visit's number among the step's visits counting from 1, when it recorded, and what it
    /// recorded; or, when no visit of the step has recorded, that it has not run on this flow run yet.
    /// </summary>
    private static string SourceLine(string source, IReadOnlyList<FlowRunStepEntry> visits)
    {
        string label = $"{SourceLabel} {Fences.Inline(source)}:";
        FlowRunStepEntry[] ofSource = [.. visits.Where(entry => string.Equals(entry.Step, source, StringComparison.Ordinal))];
        int latest = Array.FindLastIndex(ofSource, entry => entry.IsRecorded && (entry.Answer ?? entry.Result) is not null);

        return latest >= 0 && ofSource[latest] is { RecordedAt: { } recordedAt } visit && (visit.Answer ?? visit.Result) is JsonElement recorded
            ? $"{label} visit {latest + 1}, recorded {recordedAt.ToString("O", CultureInfo.InvariantCulture)}: {Fences.Inline(JsonSerializer.Serialize(recorded, SourceJson))}"
            : $"{label} {NotRun}";
    }

    /// <summary>
    /// A named flow's source line: the latest recording of <paramref name="step"/> across every flow run
    /// of <paramref name="flow"/> on the parcel, with the flow run's id, the visit's number among that
    /// step's visits in that flow run, when it was recorded, and what it recorded; or, when none
    /// recorded it, that no flow run of that flow on this parcel has. The latest is the one with the
    /// latest recorded time; a tie goes to the later flow run in <paramref name="flowRuns"/>'s order,
    /// and within one flow run to the later visit.
    /// </summary>
    private static string NamedFlowLine(string flow, string step, IReadOnlyList<FlowRun> flowRuns)
    {
        string label = $"{SourceLabel} flow {Fences.Inline(flow)} step {Fences.Inline(step)}:";
        (FlowRun Run, Recording Recording)? latest = null;
        foreach (FlowRun run in flowRuns.Where(run => DefinitionResolution.SameName(run.FlowName, flow)))
        {
            foreach (Recording recording in RecordingsOf(run, step))
            {
                if (latest is not { } kept || recording.At >= kept.Recording.At)
                {
                    latest = (run, recording);
                }
            }
        }

        return latest is { } found
            ? $"{label} flow run {found.Run.Id}, {Recorded(found.Recording)}"
            : $"{label} no flow run of flow {Fences.Inline(flow)} on this parcel has recorded step {Fences.Inline(step)}";
    }

    /// <summary>A visit that recorded an answer or result, with its number among its step's visits in its flow run counting from 1.</summary>
    private sealed record Recording(int Visit, DateTimeOffset At, JsonElement Value);

    /// <summary>Every recorded visit of <paramref name="step"/> in <paramref name="run"/>, in the order entered.</summary>
    private static IEnumerable<Recording> RecordingsOf(FlowRun run, string step) =>
        run.Steps
            .Where(entry => string.Equals(entry.Step, step, StringComparison.Ordinal))
            .Select((entry, index) => entry is { RecordedAt: { } at } && (entry.Answer ?? entry.Result) is JsonElement value
                ? new Recording(index + 1, at, value)
                : null)
            .OfType<Recording>();

    /// <summary>The latest of <paramref name="step"/>'s recordings in <paramref name="run"/>, a tie going to the later visit, or null.</summary>
    private static Recording? LatestOf(FlowRun run, string step) =>
        RecordingsOf(run, step).Aggregate((Recording?)null, (kept, recording) => kept is null || recording.At >= kept.At ? recording : kept);

    private static string Recorded(Recording recording) =>
        $"visit {recording.Visit}, recorded {recording.At.ToString("O", CultureInfo.InvariantCulture)}: {Fences.Inline(JsonSerializer.Serialize(recording.Value, SourceJson))}";

    /// <summary>
    /// A type source's lines. A type that does not resolve for the project gets one line saying it is
    /// not present, whatever parcels of that name the record holds. Otherwise the open parcels of the
    /// type other than <paramref name="own"/>, at most <paramref name="limit"/> of the most recently
    /// created, in creation order with a tie ordered by id, each with its fields, and a line saying how
    /// many were left out when more are open; or one line saying no other open parcel of it is held.
    /// </summary>
    private static IEnumerable<string> TypeLines(string type, int limit, Guid own, SourceReads reads)
    {
        string name = Fences.Inline(type);
        string label = $"{SourceLabel} open parcels of type {name}:";
        if (!reads.ResolvedTypes.Contains(type))
        {
            return [$"{label} type {name} is not present in this project"];
        }

        Parcel[] open =
        [
            .. reads.Parcels
                .Where(parcel => !parcel.IsClosed && parcel.Id != own && DefinitionResolution.SameName(parcel.TypeName, type))
                .OrderBy(parcel => parcel.CreatedAt)
                .ThenBy(parcel => parcel.Id),
        ];
        if (open.Length == 0)
        {
            return [$"{label} no other open parcel of type {name} is in this node's record"];
        }

        int left = Math.Max(0, open.Length - limit);
        return
        [
            label,
            .. left > 0 ? [$"- {left} earlier created open parcels of type {name} were left out"] : Array.Empty<string>(),
            .. open.Skip(left).SelectMany(parcel => (string[])
            [
                $"- parcel {parcel.Id}, stage {Fences.Inline(parcel.Stage)}, title {Fences.Inline(parcel.Title)}",
                .. HeldFieldLines(parcel, "  "),
            ]),
        ];
    }

    /// <summary>
    /// An origin source's lines, from the parcel's derived-from relation (<see cref="OriginOf"/>): one
    /// line when it records none; otherwise the parcel it was derived from and then the flow run the
    /// relation names, each under its own source line and each rendered whether or not the other is.
    /// </summary>
    private static IEnumerable<string> OriginLines(Parcel parcel, SourceReads reads)
    {
        if (OriginOf(parcel) is not { } relation)
        {
            return [$"{SourceLabel} origin: this parcel records no origin"];
        }

        string parcelLabel = $"{SourceLabel} origin parcel:";
        string[] fromParcel = reads.OriginParcel is { } from && from.Id == relation.RelatedParcelId
            ?
            [
                $"{parcelLabel} parcel {from.Id}, type {Fences.Inline(from.TypeName)}, stage {Fences.Inline(from.Stage)}, title {Fences.Inline(from.Title)}",
                .. HeldFieldLines(from, string.Empty),
            ]
            : [$"{parcelLabel} parcel {relation.RelatedParcelId} is not in this node's record"];

        string runLabel = $"{SourceLabel} origin flow run:";
        string[] fromRun = (relation.FlowRunId, reads.OriginFlowRun) switch
        {
            (null, _) => [$"{runLabel} the derived-from relation names no flow run"],
            ({ } id, { } run) when run.Id == id => [$"{runLabel} flow run {run.Id} of flow {Fences.Inline(run.FlowName)}", .. RunLines(run)],
            ({ } id, _) => [$"{runLabel} flow run {id} is not in this node's record"],
        };

        return [.. fromParcel, .. fromRun];
    }

    /// <summary>
    /// The parcels a derived source lists: of every parcel the flow run derived (<see cref="DerivedParcelsWait.Children(IReadOnlyList{FlowRunStepEntry})"/>),
    /// in derive order, the last <paramref name="limit"/>, which are the most recently derived; and how many
    /// derived before them are left out.
    /// </summary>
    /// <param name="visits">Every visit of the flow run, in the order entered (<see cref="FlowRun.Steps"/>).</param>
    /// <param name="limit">The derived source's declared limit, or <see cref="FlowSource.DefaultLimit"/>.</param>
    public static (IReadOnlyList<Guid> Listed, int LeftOut) DerivedListed(IReadOnlyList<FlowRunStepEntry> visits, int limit)
    {
        IReadOnlyList<Guid> derived = DerivedParcelsWait.Children(visits);
        int left = Math.Max(0, derived.Count - limit);
        return ([.. derived.Skip(left)], left);
    }

    /// <summary>
    /// A derived source's lines. One line when the flow run derived no parcel. Otherwise a first line
    /// saying how many parcels it lists and that they are in derive order, then, when more were derived
    /// than <paramref name="limit"/>, a line counting the earlier ones left out, and then each listed
    /// parcel (<see cref="DerivedListed"/>) as the origin source renders the parcel it came from: one line
    /// with its id, type, stage, title, and its resolution after a label or, in the assembler's own words,
    /// that it is still open, and then every field it holds. A listed parcel not in <paramref name="reads"/>
    /// is one line saying it is not in this node's record.
    /// </summary>
    private static IEnumerable<string> DerivedLines(IReadOnlyList<FlowRunStepEntry> visits, int limit, SourceReads reads)
    {
        string label = $"{SourceLabel} derived parcels:";
        (IReadOnlyList<Guid> listed, int left) = DerivedListed(visits, limit);
        if (listed.Count == 0)
        {
            return [$"{label} this flow run derived no parcel"];
        }

        string parcelLabel = $"{SourceLabel} derived parcel:";
        return
        [
            $"{label} listing {Counted(listed.Count, "parcel")} this flow run derived, in derive order",
            .. left > 0 ? [$"- {Counted(left, "earlier derived parcel")} {(left == 1 ? "was" : "were")} left out"] : Array.Empty<string>(),
            .. listed.SelectMany(id => reads.DerivedParcels.GetValueOrDefault(id) is { } child
                ?
                [
                    $"{parcelLabel} parcel {child.Id}, type {Fences.Inline(child.TypeName)}, stage {Fences.Inline(child.Stage)}, title {Fences.Inline(child.Title)}, {Ending(child)}",
                    .. HeldFieldLines(child, string.Empty),
                ]
                : (string[])[$"{parcelLabel} parcel {id} is not in this node's record"]),
        ];
    }

    /// <summary>How a derived parcel stands: its resolution after a label of the assembler's own, or that it is still open.</summary>
    private static string Ending(Parcel parcel) =>
        parcel.Resolution is { } resolution
            ? $"resolution {Fences.Inline(resolution)}"
            : "still open";

    /// <summary>
    /// A session source's lines. One line, in the assembler's own words, when a named field is unset or
    /// holds no text, when the flow run field names no flow run of this project in this node's record,
    /// when the step is a group's member and the fields name its own flow run and a sibling member,
    /// or when the named step has no visit on that flow run that recorded an agent answer. Otherwise one
    /// line for the prompt and one for the transcript, each naming the flow run, the step, the visit,
    /// and the hash the answer recorded, and then either the path of the copy given in the step's session
    /// folder (<see cref="SourceReads.Folder"/>) or why none was given. The text read from either field appears only fenced.
    /// </summary>
    private static IEnumerable<string> SessionLines(SessionSource source, int position, SourceReads reads)
    {
        string runField = Fences.Inline(source.FlowRunField ?? string.Empty);
        string label = $"{SourceLabel} session from fields {runField} and {Fences.Inline(source.StepField ?? string.Empty)}:";
        return reads.Sessions.GetValueOrDefault(position) switch
        {
            null => [$"{label} it was not read"],
            KeptSessionRead.FieldsUnset { Fields: [var one] } => [$"{label} field {Fences.Inline(one)} is not set or holds no text"],
            KeptSessionRead.FieldsUnset unset =>
                [$"{label} fields {string.Join(" and ", unset.Fields.Select(Fences.Inline))} are not set or hold no text"],
            KeptSessionRead.NoFlowRun none =>
                [$"{label} field {runField} holds {Fences.Inline(none.Text)}, which is not the id of a flow run of this project in this node's record"],
            KeptSessionRead.Sibling sibling =>
                [$"{label} flow run {sibling.FlowRunId} step {Fences.Inline(sibling.Step)} is a sibling member of this step's group {Fences.Inline(sibling.Group)}, and a member's session source never gives a sibling's kept session, so neither its prompt nor its transcript is given"],
            KeptSessionRead.NoAnswer none =>
                [$"{label} flow run {none.FlowRunId} has no visit of step {Fences.Inline(none.Step)} that recorded an agent answer"],
            KeptSessionRead.Answered answered =>
            [
                KeptFileLine(label, "prompt", answered, answered.Prompt, reads.Folder.SessionPromptFileOf(position)),
                KeptFileLine(label, "transcript", answered, answered.Transcript, reads.Folder.SessionTranscriptFileOf(position)),
            ],
            _ => throw new InvalidOperationException("A session source read a state the assembler does not render."),
        };
    }

    /// <summary>One kept file's line: whose file it is, the hash its answer recorded, and where its copy was given or why none was.</summary>
    private static string KeptFileLine(string label, string kind, KeptSessionRead.Answered answered, KeptFile file, string path)
    {
        string which = $"{label} the kept {kind} of flow run {answered.FlowRunId} step {Fences.Inline(answered.Step)} visit {answered.Visit}";
        string recorded = $"{which}, recorded hash {Fences.Inline(file.Hash ?? string.Empty)},";
        return file.State switch
        {
            KeptFileState.NoHash => $"{which}: the answer recorded no hash for it, so it is not given",
            KeptFileState.NotOnNode => $"{recorded} is not on this node, so it is not given",
            KeptFileState.Unreadable => $"{recorded} is on this node but could not be read whole, so it is not given",
            KeptFileState.Mismatch => $"{recorded} is on this node but does not match that hash, so it is not given",
            KeptFileState.Given => $"{recorded} is given at {path}",
            _ => throw new InvalidOperationException($"A kept file read the state {file.State}, which the assembler does not render."),
        };
    }

    /// <summary>For each step <paramref name="run"/> recorded, in the order its steps were first entered, its latest recording.</summary>
    private static IEnumerable<string> RunLines(FlowRun run)
    {
        string[] lines =
        [
            .. run.Steps
                .Select(entry => entry.Step)
                .Distinct(StringComparer.Ordinal)
                .Select(step => LatestOf(run, step) is { } latest
                    ? $"- step {Fences.Inline(step)}: {Recorded(latest)}"
                    : null)
                .OfType<string>(),
        ];
        return lines.Length > 0 ? lines : ["- no step of this flow run has recorded"];
    }

    /// <summary>Every field <paramref name="parcel"/> holds, in ordinal order of field name, each under a hyphen after <paramref name="indent"/>.</summary>
    private static IEnumerable<string> HeldFieldLines(Parcel parcel, string indent) =>
        parcel.Fields
            .OrderBy(field => field.Key, StringComparer.Ordinal)
            .SelectMany(field => ValueLines($"{indent}- field {Fences.Inline(field.Key)}:", field.Value, $"{indent}  - "));

    /// <summary>
    /// A field's entry: its label and its value on one line, or for a list, its label alone and then
    /// each item on a line of its own beginning with a hyphen.
    /// </summary>
    private static IEnumerable<string> FieldLines(string field, FieldValue? value) =>
        ValueLines($"{FieldLabel} {Fences.Inline(field)}:", value, "- ");

    /// <summary>A value after its label on one line, or for a list, the label alone and then each item on a line of its own after <paramref name="itemPrefix"/>.</summary>
    private static IEnumerable<string> ValueLines(string label, FieldValue? value, string itemPrefix) =>
        value switch
        {
            { Text: { } text } => [$"{label} {Fences.Inline(text)}"],
            { Items: { } items } => [label, .. items.Select(item => $"{itemPrefix}{Fences.Inline(item)}")],
            { Reference: { Url: { } url } reference } => [$"{label} {Fences.Inline(reference.Id)} ({Fences.Inline(url)})"],
            { Reference: { } reference } => [$"{label} {Fences.Inline(reference.Id)}"],
            _ => [$"{label} {NotSet}"],
        };
}
