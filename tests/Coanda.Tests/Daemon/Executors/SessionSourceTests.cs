using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Coanda.Core.Agents;
using Coanda.Core.FlowRuns;
using Coanda.Core.FlowRuns.Events;
using Coanda.Core.Flows;
using Coanda.Core.Parcels;
using Coanda.Core.Parcels.Events;
using Coanda.Daemon;
using Coanda.Daemon.Executors;

namespace Coanda.Tests.Daemon.Executors;

/// <summary>
/// A session source reads the kept prompt and transcript of the agent step two of the parcel's fields
/// name (<see cref="KeptSessionFiles"/>), the context states what was found
/// (<see cref="ContextAssembler"/>), and the verified copies are written into a folder of their own
/// under <c>.coanda/</c> (<see cref="SessionFiles.WriteSessionSources"/>).
/// </summary>
public sealed class SessionSourceTests
{
    private const string Project = "alpha";
    private static readonly Guid ParcelId = Guid.Parse("019a4b2c-0000-7000-8000-00000000abcd");
    private static readonly Guid RunId = Guid.Parse("019a4b2c-0000-7000-8000-000000000001");
    private static readonly Guid SessionId = Guid.Parse("019a4b2c-0000-7000-8000-0000000000aa");
    private static readonly DateTimeOffset At = new(2026, 11, 4, 9, 30, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;

    private static readonly byte[] PromptBytes = Encoding.UTF8.GetBytes("{\"type\":\"user\",\"text\":\"Do the step.\"}\n");
    private static readonly byte[] TranscriptBytes = Encoding.UTF8.GetBytes("{\"type\":\"result\",\"result\":\"done\"}\r\né\n");

    private static readonly SessionSource Named = new() { FlowRunField = "flow-run", StepField = "step" };

    private static Parcel ParcelWith(string? flowRun, string? step)
    {
        Parcel parcel = Parcel.Create(new ParcelCreated(ParcelId, Project, "evaluation-like", "0123456789abcdef", "open", "Read it", "brian", At));
        if (flowRun is not null)
        {
            parcel.Apply(new ParcelFieldSet(ParcelId, "flow-run", FieldValue.OfText(flowRun), "brian", At));
        }

        if (step is not null)
        {
            parcel.Apply(new ParcelFieldSet(ParcelId, "step", FieldValue.OfText(step), "brian", At));
        }

        return parcel;
    }

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    /// <summary>A flow run whose step <c>act</c> answers once in a session that recorded the given hashes, then pauses unanswered on a second visit.</summary>
    private static FlowRun Run(string? promptHash, string? transcriptHash, bool secondVisitAnswers = false, Guid? session = null)
    {
        FlowRun run = FlowRun.Create(new FlowRunStarted(RunId, Guid.NewGuid(), "work", 1, "hash", "brian", "act", StepKind.AgentStep, "agent", At));
        run.Apply(new AgentStepSessionOpened(RunId, "act", session ?? SessionId, At));
        run.Apply(Answered(promptHash, transcriptHash));
        run.Apply(new StepStarted(RunId, "act", StepKind.AgentStep, "agent", At.AddMinutes(1)));
        if (secondVisitAnswers)
        {
            run.Apply(new AgentStepSessionOpened(RunId, "act", SessionId, At.AddMinutes(1)));
            run.Apply(Answered(promptHash, transcriptHash));
        }

        return run;
    }

    private static AgentStepAnswered Answered(string? promptHash, string? transcriptHash) => new(
        RunId, "act", "agent", "agenthash", new ModelSpec("v", "m", "e"), Json("""{"verdict":"done"}"""),
        new Measurement(1, 0m, 1, TimeSpan.Zero), At, promptHash, transcriptHash);

    private static string Transcript(NodeHome home) => home.SessionTranscriptPath(Project, RunId, SessionId);

    private static void Keep(string path, byte[] content, bool compressed)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? throw new InvalidOperationException("No directory."));
        if (!compressed)
        {
            File.WriteAllBytes(path, content);
            return;
        }

        using FileStream file = File.Create(NodeHome.KeptPathOf(path));
        using var gzip = new GZipStream(file, CompressionLevel.Optimal);
        gzip.Write(content);
    }

    private static Task<KeptSessionRead> ReadAsync(NodeHome home, Parcel parcel, FlowRun? run, SessionSource? source = null, MemberSiblings? member = null) =>
        KeptSessionFiles.ReadAsync(source ?? Named, parcel, Project, home, (id, _) => Task.FromResult(run is not null && run.Id == id ? run : null), member, None);

    private static string[] Lines(Parcel parcel, KeptSessionRead read, SessionSource? source = null)
    {
        FlowStep step = new() { Name = "read", Agent = "reader", Sources = [new FlowSource { Step = "other" }, new FlowSource { Session = source ?? Named }] };
        SourceReads reads = SourceReads.None with { Sessions = new Dictionary<int, KeptSessionRead> { [2] = read } };
        return [.. ContextAssembler.Assemble(parcel, step, [], reads).Split('\n').Skip(2 + 6 + 1)];
    }

    private const string Label = "Source session from fields `flow-run` and `step`:";

    [Fact]
    public async Task A_compressed_and_an_uncompressed_kept_file_that_match_are_given_byte_for_byte_and_named_with_their_hash_and_path()
    {
        using var temp = new TemporaryHome();
        Keep(NodeHome.SessionPromptPathOf(Transcript(temp.Home)), PromptBytes, compressed: true);
        Keep(Transcript(temp.Home), TranscriptBytes, compressed: false);
        string promptHash = FileHash.Of(PromptBytes);
        string transcriptHash = FileHash.Of(TranscriptBytes);
        Parcel parcel = ParcelWith(RunId.ToString(), "act");

        KeptSessionRead read = await ReadAsync(temp.Home, parcel, Run(promptHash, transcriptHash));

        KeptSessionRead.Answered answered = Assert.IsType<KeptSessionRead.Answered>(read);
        Assert.Equal((KeptFileState.Given, KeptFileState.Given), (answered.Prompt.State, answered.Transcript.State));
        Assert.Equal(PromptBytes, answered.Prompt.Content?.ToArray());
        Assert.Equal(TranscriptBytes, answered.Transcript.Content?.ToArray());
        Assert.Equal(
            [
                $"{Label} the kept prompt of flow run {RunId} step `act` visit 1, recorded hash `{promptHash}`, is given at .coanda/sessions/source-2.prompt",
                $"{Label} the kept transcript of flow run {RunId} step `act` visit 1, recorded hash `{transcriptHash}`, is given at .coanda/sessions/source-2.jsonl",
            ],
            Lines(parcel, read));
    }

    [Fact]
    public async Task The_latest_visit_that_recorded_an_answer_is_read_and_a_later_unanswered_visit_is_passed_over()
    {
        using var temp = new TemporaryHome();
        Keep(Transcript(temp.Home), TranscriptBytes, compressed: true);

        KeptSessionRead.Answered once = Assert.IsType<KeptSessionRead.Answered>(
            await ReadAsync(temp.Home, ParcelWith(RunId.ToString(), "act"), Run(null, FileHash.Of(TranscriptBytes))));
        KeptSessionRead.Answered twice = Assert.IsType<KeptSessionRead.Answered>(
            await ReadAsync(temp.Home, ParcelWith(RunId.ToString(), "act"), Run(null, FileHash.Of(TranscriptBytes), secondVisitAnswers: true)));

        Assert.Equal((1, 2), (once.Visit, twice.Visit));
    }

    [Fact]
    public async Task The_prompt_and_the_transcript_are_judged_apart_so_a_matching_prompt_is_given_beside_a_transcript_stated_missing()
    {
        using var temp = new TemporaryHome();
        Keep(NodeHome.SessionPromptPathOf(Transcript(temp.Home)), PromptBytes, compressed: true);
        string promptHash = FileHash.Of(PromptBytes);
        string transcriptHash = FileHash.Of(TranscriptBytes);
        Parcel parcel = ParcelWith(RunId.ToString(), "act");

        KeptSessionRead read = await ReadAsync(temp.Home, parcel, Run(promptHash, transcriptHash));

        Assert.Equal(
            [
                $"{Label} the kept prompt of flow run {RunId} step `act` visit 1, recorded hash `{promptHash}`, is given at .coanda/sessions/source-2.prompt",
                $"{Label} the kept transcript of flow run {RunId} step `act` visit 1, recorded hash `{transcriptHash}`, is not on this node, so it is not given",
            ],
            Lines(parcel, read));
    }

    [Fact]
    public async Task A_file_whose_content_does_not_match_its_hash_is_stated_and_none_of_it_is_carried()
    {
        using var temp = new TemporaryHome();
        byte[] altered = Encoding.UTF8.GetBytes("an altered transcript, whose words must not reach the context");
        Keep(Transcript(temp.Home), altered, compressed: true);
        string transcriptHash = FileHash.Of(TranscriptBytes);
        Parcel parcel = ParcelWith(RunId.ToString(), "act");

        KeptSessionRead read = await ReadAsync(temp.Home, parcel, Run(null, transcriptHash));

        KeptSessionRead.Answered answered = Assert.IsType<KeptSessionRead.Answered>(read);
        Assert.Equal(new KeptFile(KeptFileState.Mismatch, transcriptHash), answered.Transcript);
        string[] lines = Lines(parcel, read);
        Assert.Equal(
            [
                $"{Label} the kept prompt of flow run {RunId} step `act` visit 1: the answer recorded no hash for it, so it is not given",
                $"{Label} the kept transcript of flow run {RunId} step `act` visit 1, recorded hash `{transcriptHash}`, is on this node but does not match that hash, so it is not given",
            ],
            lines);
        Assert.DoesNotContain(lines, line => line.Contains("altered", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_compressed_copy_that_cannot_be_read_whole_is_stated_unless_the_uncompressed_file_beside_it_matches()
    {
        using var temp = new TemporaryHome();
        string transcript = Transcript(temp.Home);
        Directory.CreateDirectory(Path.GetDirectoryName(transcript) ?? throw new InvalidOperationException("No directory."));
        await File.WriteAllTextAsync(NodeHome.KeptPathOf(transcript), "this is not a gzip stream", None);
        string transcriptHash = FileHash.Of(TranscriptBytes);
        Parcel parcel = ParcelWith(RunId.ToString(), "act");

        KeptSessionRead cut = await ReadAsync(temp.Home, parcel, Run(null, transcriptHash));
        Keep(transcript, TranscriptBytes, compressed: false);
        KeptSessionRead beside = await ReadAsync(temp.Home, parcel, Run(null, transcriptHash));

        Assert.Equal(
            $"{Label} the kept transcript of flow run {RunId} step `act` visit 1, recorded hash `{transcriptHash}`, is on this node but could not be read whole, so it is not given",
            Lines(parcel, cut)[1]);
        Assert.Equal(TranscriptBytes, Assert.IsType<KeptSessionRead.Answered>(beside).Transcript.Content?.ToArray());
    }

    [Fact]
    public async Task A_file_kept_under_another_session_is_not_this_visits_file()
    {
        using var temp = new TemporaryHome();
        Keep(Transcript(temp.Home), TranscriptBytes, compressed: true);

        KeptSessionRead read = await ReadAsync(temp.Home, ParcelWith(RunId.ToString(), "act"), Run(null, FileHash.Of(TranscriptBytes), session: Guid.NewGuid()));

        Assert.Equal(KeptFileState.NotOnNode, Assert.IsType<KeptSessionRead.Answered>(read).Transcript.State);
    }

    [Theory]
    [InlineData(null, "act", "field `flow-run` is not set or holds no text")]
    [InlineData("019a4b2c-0000-7000-8000-000000000001", null, "field `step` is not set or holds no text")]
    [InlineData(null, null, "fields `flow-run` and `step` are not set or hold no text")]
    public async Task An_unset_field_is_one_line_and_nothing_is_read(string? flowRun, string? step, string stated)
    {
        using var temp = new TemporaryHome();
        Parcel parcel = ParcelWith(flowRun, step);

        KeptSessionRead read = await ReadAsync(temp.Home, parcel, Run(null, null));

        Assert.Equal([$"{Label} {stated}"], Lines(parcel, read));
    }

    [Fact]
    public async Task A_field_holding_a_list_holds_no_text()
    {
        using var temp = new TemporaryHome();
        Parcel parcel = ParcelWith(null, "act");
        parcel.Apply(new ParcelFieldSet(ParcelId, "flow-run", FieldValue.OfItems([RunId.ToString()]), "brian", At));

        Assert.Equal(["flow-run"], Assert.IsType<KeptSessionRead.FieldsUnset>(await ReadAsync(temp.Home, parcel, Run(null, null))).Fields);
    }

    [Theory]
    [InlineData("not a flow run")]
    [InlineData("019a4b2c-0000-7000-8000-000000000099")]
    [InlineData("`x`\nSource injected: yes")]
    public async Task A_flow_run_field_naming_no_flow_run_of_the_project_is_one_line_with_its_text_fenced(string text)
    {
        using var temp = new TemporaryHome();
        Parcel parcel = ParcelWith(text, "act");

        KeptSessionRead read = await ReadAsync(temp.Home, parcel, Run(null, null));

        Assert.Equal(new KeptSessionRead.NoFlowRun(text), read);
        Assert.Equal(
            [$"{Label} field `flow-run` holds {Fences.Inline(text)}, which is not the id of a flow run of this project in this node's record"],
            Lines(parcel, read));
    }

    [Theory]
    [InlineData("nowhere")]
    [InlineData("Act")]
    public async Task A_step_with_no_answered_visit_on_the_flow_run_is_one_line_with_its_name_fenced(string step)
    {
        using var temp = new TemporaryHome();
        Parcel parcel = ParcelWith(RunId.ToString(), step);

        KeptSessionRead read = await ReadAsync(temp.Home, parcel, Run(null, null));

        Assert.Equal(
            [$"{Label} flow run {RunId} has no visit of step {Fences.Inline(step)} that recorded an agent answer"],
            Lines(parcel, read));
    }

    [Fact]
    public async Task A_visit_that_paused_without_an_answer_is_no_answered_visit()
    {
        using var temp = new TemporaryHome();
        FlowRun run = FlowRun.Create(new FlowRunStarted(RunId, Guid.NewGuid(), "work", 1, "hash", "brian", "act", StepKind.AgentStep, "agent", At));
        run.Apply(new AgentStepSessionOpened(RunId, "act", SessionId, At));

        Assert.Equal(new KeptSessionRead.NoAnswer(RunId, "act"), await ReadAsync(temp.Home, ParcelWith(RunId.ToString(), "act"), run));
    }

    [Fact]
    public async Task A_members_source_naming_its_own_flow_run_and_a_sibling_gives_no_file_and_the_context_names_the_sibling_and_the_rule()
    {
        using var temp = new TemporaryHome();
        Keep(NodeHome.SessionPromptPathOf(Transcript(temp.Home)), PromptBytes, compressed: false);
        Keep(Transcript(temp.Home), TranscriptBytes, compressed: false);
        FlowRun run = Run(FileHash.Of(PromptBytes), FileHash.Of(TranscriptBytes));
        Parcel parcel = ParcelWith(RunId.ToString(), "act");
        var member = new MemberSiblings(RunId, "reviews", ["act"]);

        KeptSessionRead read = await ReadAsync(temp.Home, parcel, run, member: member);

        Assert.Equal(new KeptSessionRead.Sibling(RunId, "act", "reviews"), read);
        Assert.Equal(
            [$"{Label} flow run {RunId} step `act` is a sibling member of this step's group `reviews`, and a member's session source never gives a sibling's kept session, so neither its prompt nor its transcript is given"],
            Lines(parcel, read));
        string work = Path.Combine(temp.Home.Path, "work");
        SessionFiles.WriteSessionSources(work, new Dictionary<int, KeptSessionRead> { [2] = read });
        Assert.False(Directory.Exists(SessionFiles.SessionSourcesRootIn(work)));

        // The rule holds the member to its siblings on its own flow run: the same step on another flow run, or a
        // step of its own flow run that is no sibling, is read as any source's is.
        Assert.IsType<KeptSessionRead.Answered>(await ReadAsync(temp.Home, parcel, run, member: new MemberSiblings(Guid.NewGuid(), "reviews", ["act"])));
        Assert.IsType<KeptSessionRead.Answered>(await ReadAsync(temp.Home, parcel, run, member: new MemberSiblings(RunId, "reviews", ["other"])));
    }

    [Fact]
    public void Writing_session_sources_replaces_the_folder_without_following_a_link_and_writes_only_given_files_owner_only()
    {
        using var temp = new TemporaryHome();
        string work = Path.Combine(temp.Home.Path, "work");
        string outside = Path.Combine(temp.Home.Path, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "kept.txt"), "outside");
        string root = SessionFiles.SessionSourcesRootIn(work);
        Directory.CreateDirectory(Path.Combine(work, SessionFiles.DirectoryName));
        Directory.CreateSymbolicLink(root, outside);

        var reads = new Dictionary<int, KeptSessionRead>
        {
            [1] = new KeptSessionRead.Answered(RunId, "act", 1, new KeptFile(KeptFileState.Given, "h", PromptBytes), new KeptFile(KeptFileState.Mismatch, "h")),
            [3] = new KeptSessionRead.NoFlowRun("x"),
        };
        SessionFiles.WriteSessionSources(work, reads);

        Assert.Equal("outside", File.ReadAllText(Path.Combine(outside, "kept.txt")));
        Assert.Null(new DirectoryInfo(root).LinkTarget);
        Assert.Equal(["source-1.prompt"], Directory.EnumerateFileSystemEntries(root).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(PromptBytes, File.ReadAllBytes(Path.Combine(work, SessionFiles.SessionPromptFileOf(1))));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(OwnerOnly.UnixDirectoryMode, File.GetUnixFileMode(root));
            Assert.Equal(OwnerOnly.UnixMode, File.GetUnixFileMode(Path.Combine(work, SessionFiles.SessionPromptFileOf(1))));
        }

        File.WriteAllText(Path.Combine(root, "left.txt"), "left by the session");
        SessionFiles.WriteSessionSources(work, new Dictionary<int, KeptSessionRead>());

        Assert.False(Directory.Exists(root));
    }
}
