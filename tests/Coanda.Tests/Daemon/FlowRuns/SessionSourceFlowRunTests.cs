using System.IO.Compression;
using System.Text;
using Coanda.Cli;
using Coanda.Core.FlowRuns;
using Coanda.Core.Flows;
using Coanda.Core.Parcels;
using Coanda.Core.Registry;
using Coanda.Core.Types;
using Coanda.Daemon;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Executors;
using Coanda.Daemon.Parcels;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Daemon.FlowRuns;

/// <summary>
/// A published flow's agent step declaring a session source is given, in a flow run on the scripted
/// executor, verified copies of the prompt and transcript an earlier agent step kept on this node, and
/// a context line for each; a mismatched file and another project's flow run are stated and given nothing.
/// </summary>
public sealed class SessionSourceFlowRunTests
{
    private const string Project = "alpha";
    private const string Other = "beta";
    private static readonly CancellationToken None = CancellationToken.None;

    private static readonly ParcelType Probe = SoftwareTypes.UnownedTask with
    {
        Name = "probe",
        FlowBindings = [],
        Fields =
        [
            .. SoftwareTypes.UnownedTask.Fields,
            new FieldDeclaration { Name = "flow-run", Kind = FieldKinds.Text },
            new FieldDeclaration { Name = "step", Kind = FieldKinds.Text },
        ],
    };

    private static readonly byte[] PromptBytes = Encoding.UTF8.GetBytes("{\"type\":\"user\",\"message\":\"Do the work.\"}\n");
    private static readonly byte[] TranscriptBytes = Encoding.UTF8.GetBytes("{\"type\":\"result\",\"result\":\"worked\"}\n");

    private static FlowTransition Done(string target) =>
        new() { Field = "verdict", Value = FlowValue.Of("done"), VisitCap = 1, Target = target };

    private static Flow Of(string name, params FlowStep[] steps) => new()
    {
        Name = name,
        Accepts = [Probe.Name],
        Outcome = "done",
        Budget = 10m,
        SpawnCap = 2,
        Steps = [.. steps.Select((step, index) => step with
        {
            Agent = "build",
            AnswerSchema = "build",
            Transitions = [Done(index + 1 < steps.Length ? steps[index + 1].Name : Flow.End)],
        })],
    };

    private static readonly Flow Work = Of("work", new FlowStep { Name = "act" });

    private static readonly FlowSource Session = new() { Session = new SessionSource { FlowRunField = "flow-run", StepField = "step" } };

    private static readonly Flow Read = Of("read", new FlowStep { Name = "read", Sources = [Session] });

    private static readonly Flow ReadThenPlain = Of("read-then-plain", new FlowStep { Name = "read", Sources = [Session] }, new FlowStep { Name = "plain" });

    private static ScriptEntry Answer(int ordinal, SessionFileHashes? hashes = null) =>
        new("""{"verdict":"done","summary":"done"}""", $"/transcripts/{ordinal}.jsonl", Scripts.Usage(ordinal), hashes);

    private static void Keep(string path, byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? throw new InvalidOperationException("No directory."));
        using FileStream file = File.Create(NodeHome.KeptPathOf(path));
        using var gzip = new GZipStream(file, CompressionLevel.Optimal);
        gzip.Write(content);
    }

    private static async Task<Guid> ProbeAsync(RunningDaemon daemon, DaemonClient client, string project, string? flowRun, string? step)
    {
        ParcelView parcel = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(project, Probe.Name, "Probe", null), None);
        ParcelService parcels = daemon.Services.GetRequiredService<ParcelService>();
        if (flowRun is not null)
        {
            await parcels.SetFieldAsync(Principal.LocalOwner, project, parcel.Id, "flow-run", FieldValue.OfText(flowRun), None);
        }

        if (step is not null)
        {
            await parcels.SetFieldAsync(Principal.LocalOwner, project, parcel.Id, "step", FieldValue.OfText(step), None);
        }

        return parcel.Id;
    }

    private static async Task<FlowRunView> RunAsync(DaemonClient client, string project, Guid parcel, Flow flow) =>
        await FlowRunDriver.UntilAsync(client, project, (await FlowRunDriver.StartAsync(client, project, parcel, flow.Name)).Id, "ended");

    [Fact]
    public async Task A_session_source_gives_verified_copies_states_a_mismatch_and_another_projects_flow_run_and_leaves_no_copy_for_a_later_spawn()
    {
        using var temp = new TemporaryHome();
        string promptHash = FileHash.Of(PromptBytes);
        string transcriptHash = FileHash.Of(TranscriptBytes);
        var hashes = new SessionFileHashes(promptHash, transcriptHash);
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["build"] = [Answer(1, hashes), Answer(2, hashes), Answer(3), Answer(4), Answer(5), Answer(6), Answer(7)],
        });
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, None);
        foreach (string project in (string[])[Project, Other])
        {
            await RegisteredProjects.AddAsync(daemon, project, None);
            await Publishing.TypeAsync(daemon, project, Probe);
            await Publishing.FlowAsync(daemon, project, Work);
        }

        await Publishing.FlowAsync(daemon, Project, Read);
        await Publishing.FlowAsync(daemon, Project, ReadThenPlain);
        using var client = new DaemonClient(temp.Home);

        // The step whose files are read, in this project and in another, each keeping matching files on this node.
        FlowRunView worked = await RunAsync(client, Project, await ProbeAsync(daemon, client, Project, null, null), Work);
        FlowRunView elsewhere = await RunAsync(client, Other, await ProbeAsync(daemon, client, Other, null, null), Work);
        string transcript = temp.Home.SessionTranscriptPath(Project, worked.Id, executor.Spawns[0].Handle.Id);
        Keep(NodeHome.SessionPromptPathOf(transcript), PromptBytes);
        Keep(transcript, TranscriptBytes);
        string otherTranscript = temp.Home.SessionTranscriptPath(Other, elsewhere.Id, executor.Spawns[1].Handle.Id);
        Keep(NodeHome.SessionPromptPathOf(otherTranscript), PromptBytes);
        Keep(otherTranscript, TranscriptBytes);

        FlowRunView read = await RunAsync(client, Project, await ProbeAsync(daemon, client, Project, worked.Id.ToString(), "act"), Read);

        string label = "Source session from fields `flow-run` and `step`:";
        Assert.Equal(
            [
                $"{label} the kept prompt of flow run {worked.Id} step `act` visit 1, recorded hash `{promptHash}`, is given at .coanda/sessions/source-1.prompt",
                $"{label} the kept transcript of flow run {worked.Id} step `act` visit 1, recorded hash `{transcriptHash}`, is given at .coanda/sessions/source-1.jsonl",
            ],
            executor.Spawns[2].Context.Split('\n')[^2..]);
        string work = temp.Home.FlowRunWorkPath(Project, read.Id);
        Assert.Equal(PromptBytes, await File.ReadAllBytesAsync(Path.Combine(work, SessionFiles.SessionPromptFileOf(1)), None));
        Assert.Equal(TranscriptBytes, await File.ReadAllBytesAsync(Path.Combine(work, SessionFiles.SessionTranscriptFileOf(1)), None));

        // Another project's flow run reads as an id this node's record does not hold.
        await RunAsync(client, Project, await ProbeAsync(daemon, client, Project, elsewhere.Id.ToString(), "act"), Read);
        Assert.Equal(
            $"{label} field `flow-run` holds `{elsewhere.Id}`, which is not the id of a flow run of this project in this node's record",
            executor.Spawns[3].Context.Split('\n')[^1]);

        // A transcript altered since its answer is stated, and only the matching prompt is copied.
        byte[] altered = Encoding.UTF8.GetBytes("altered since the answer");
        Keep(transcript, altered);
        FlowRunView mismatched = await RunAsync(client, Project, await ProbeAsync(daemon, client, Project, worked.Id.ToString(), "act"), Read);
        Assert.Equal(
            $"{label} the kept transcript of flow run {worked.Id} step `act` visit 1, recorded hash `{transcriptHash}`, is on this node but does not match that hash, so it is not given",
            executor.Spawns[4].Context.Split('\n')[^1]);
        Assert.DoesNotContain("altered", executor.Spawns[4].Context, StringComparison.Ordinal);
        Assert.Equal(
            ["source-1.prompt"],
            Directory.EnumerateFileSystemEntries(SessionFiles.SessionSourcesRootIn(temp.Home.FlowRunWorkPath(Project, mismatched.Id))).Select(Path.GetFileName));

        // A later step of the same flow run that declares no session source finds no copy the earlier spawn left.
        Keep(transcript, TranscriptBytes);
        FlowRunView twoSteps = await RunAsync(client, Project, await ProbeAsync(daemon, client, Project, worked.Id.ToString(), "act"), ReadThenPlain);
        Assert.EndsWith("is given at .coanda/sessions/source-1.jsonl", executor.Spawns[5].Context, StringComparison.Ordinal);
        Assert.False(Directory.Exists(SessionFiles.SessionSourcesRootIn(temp.Home.FlowRunWorkPath(Project, twoSteps.Id))));

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_members_session_source_naming_its_own_flow_run_and_a_sibling_that_answered_gives_no_file_and_says_why()
    {
        using var temp = new TemporaryHome();
        string promptHash = FileHash.Of(PromptBytes);
        string transcriptHash = FileHash.Of(TranscriptBytes);
        ScriptEntry Review(string answer, int ordinal, SessionFileHashes? hashes = null) =>
            new(answer, $"/transcripts/{ordinal}.jsonl", Scripts.Usage(ordinal), hashes);
        const string Clean = """{"verdict":"clean"}""";
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["reviewer-adversarial"] = [Review(Clean, 1, new SessionFileHashes(promptHash, transcriptHash))],
            ["reviewer-conformance"] = [Review("not an answer", 2), Review("not an answer", 3), Review(Clean, 4)],
        });
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await Publishing.TypeAsync(daemon, Project, Probe);
        // The reader's session source is no step source, so drafting lets it name whatever its parcel's fields name.
        var members = new Flow
        {
            Name = "members",
            Accepts = [Probe.Name],
            Outcome = "done",
            Budget = 10m,
            SpawnCap = 4,
            Steps =
            [
                new FlowStep
                {
                    Name = "reviews",
                    Members = ["writer", "reader"],
                    Join = "verdict",
                    Transitions = [new FlowTransition { Field = "verdict", Value = FlowValue.Of("clean"), VisitCap = 1, Target = Flow.End }],
                },
                new FlowStep { Name = "writer", Agent = "reviewer-adversarial", AnswerSchema = "review" },
                new FlowStep { Name = "reader", Agent = "reviewer-conformance", AnswerSchema = "review", Sources = [Session] },
            ],
        };
        await Publishing.FlowAsync(daemon, Project, members);
        using var client = new DaemonClient(temp.Home);
        Guid parcelId = await ProbeAsync(daemon, client, Project, null, null);
        Guid flowRunId = (await FlowRunDriver.StartAsync(client, Project, parcelId, members.Name)).Id;

        // The reader ends with no answer while the writer answers, keeping files that match its answer's hashes.
        await FlowRunDriver.UntilAsync(client, Project, flowRunId, "paused");
        string transcript = temp.Home.SessionTranscriptPath(
            Project, flowRunId, Assert.Single(executor.Spawns, s => s.Agent == "reviewer-adversarial").Handle.Id);
        Keep(NodeHome.SessionPromptPathOf(transcript), PromptBytes);
        Keep(transcript, TranscriptBytes);
        ParcelService parcels = daemon.Services.GetRequiredService<ParcelService>();
        await parcels.SetFieldAsync(Principal.LocalOwner, Project, parcelId, "flow-run", FieldValue.OfText(flowRunId.ToString()), None);
        await parcels.SetFieldAsync(Principal.LocalOwner, Project, parcelId, "step", FieldValue.OfText("writer"), None);

        await FlowRunDriver.ResumeAsync(client, Project, flowRunId, "Read again.");
        await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");

        ScriptedSpawn reread = executor.Spawns[^1];
        Assert.Equal("reviewer-conformance", reread.Agent);
        Assert.Equal(
            $"Source session from fields `flow-run` and `step`: flow run {flowRunId} step `writer` is a sibling member of this step's group `reviews`, and a member's session source never gives a sibling's kept session, so neither its prompt nor its transcript is given",
            reread.Context.Split('\n')[^1]);
        string work = temp.Home.FlowRunWorkPath(Project, flowRunId);
        Assert.False(Directory.Exists(SessionFolder.OfMember(1, 2, "reader").SessionSourcesRootIn(work)));
        Assert.False(Directory.Exists(SessionFiles.SessionSourcesRootIn(work)));

        await daemon.StopAsync(None);
    }
}
