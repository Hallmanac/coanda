using System.IO.Compression;
using System.Text;
using Coanda.Cli;
using Coanda.Core;
using Coanda.Core.FlowRuns;
using Coanda.Core.Flows;
using Coanda.Core.Parcels;
using Coanda.Core.Registry;
using Coanda.Core.Types;
using Coanda.Daemon;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Executors;
using Coanda.Daemon.Projects;
using Coanda.Modules.Software;
using Coanda.Tests.Daemon;
using Coanda.Tests.Daemon.FlowRuns;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Modules.EvalsModule;

/// <summary>
/// On a daemon composed as <c>coa daemon run</c> composes it (<see cref="ModuleComposition"/>), a project the
/// evals module is switched on for judges a finished flow run's agent step: an evaluation parcel created and
/// filled through the calls <c>coa parcel add</c> and <c>coa parcel set</c> make, and the <c>judge</c> flow
/// started on it through the call <c>coa flow start</c> makes, gives the judge that step's kept prompt and
/// transcript and keeps what it answered in the parcel's fields. A project the module is off for has neither
/// the type nor the flow.
/// </summary>
public sealed class JudgeFlowTests
{
    private const string On = "judged";
    private const string Off = "plain";
    private const string Judge = "judge";
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>A project type the judged step's flow runs on, so its flow run is the project's own and binds nothing.</summary>
    private static readonly ParcelType Work = SoftwareTypes.UnownedTask with { Name = "work", FlowBindings = [] };

    /// <summary>A one-step flow whose agent step is the step judged, named <c>act</c>.</summary>
    private static readonly Flow Act = new()
    {
        Name = "act",
        Accepts = [Work.Name],
        Outcome = "done",
        Budget = 10m,
        SpawnCap = 1,
        Steps =
        [
            new FlowStep
            {
                Name = "act",
                Agent = "build",
                AnswerSchema = "build",
                Transitions = [new FlowTransition { Field = "verdict", Value = FlowValue.Of("done"), VisitCap = 1, Target = Flow.End }],
            },
        ],
    };

    private static readonly byte[] PromptBytes = Encoding.UTF8.GetBytes("{\"type\":\"user\",\"message\":\"Write the release note.\"}\n");
    private static readonly byte[] TranscriptBytes = Encoding.UTF8.GetBytes("{\"type\":\"result\",\"result\":\"The release note is written.\"}\n");

    private static ScriptEntry Answer(string answer, int ordinal, SessionFileHashes? hashes = null) =>
        new(answer, $"/transcripts/{ordinal}.jsonl", Scripts.Usage(ordinal), hashes);

    [Fact]
    public async Task A_scored_answer_gives_the_judge_the_steps_kept_session_and_leaves_the_evaluation_at_scored_with_its_score_and_rationale()
    {
        const string Rationale = "The step wrote the note it was asked for and kept to the format its prompt set.";
        await using Judged judged = await Judged.StartAsync([Answer($$"""{"verdict":"scored","score":"4","rationale":"{{Rationale}}"}""", 2)]);

        FlowRunView judging = await judged.JudgeAsync();

        Assert.Equal(("ended", "scored"), (judging.Status, judging.Outcome));
        ScriptedSpawn judge = Assert.Single(judged.Executor.Spawns, s => s.Agent == Judge);
        string label = "Source session from fields `flow-run` and `step`:";
        Assert.Contains($"Field `flow-run`: `{judged.Worked}`", judge.Context, StringComparison.Ordinal);
        Assert.Contains("Field `step`: `act`", judge.Context, StringComparison.Ordinal);
        Assert.Contains(
            $"{label} the kept prompt of flow run {judged.Worked} step `act` visit 1, recorded hash `{FileHash.Of(PromptBytes)}`, is given at .coanda/sessions/source-1.prompt",
            judge.Context,
            StringComparison.Ordinal);
        Assert.Contains(
            $"{label} the kept transcript of flow run {judged.Worked} step `act` visit 1, recorded hash `{FileHash.Of(TranscriptBytes)}`, is given at .coanda/sessions/source-1.jsonl",
            judge.Context,
            StringComparison.Ordinal);
        string work = judged.Temp.Home.FlowRunWorkPath(On, judging.Id);
        Assert.Equal(PromptBytes, await File.ReadAllBytesAsync(Path.Combine(work, SessionFiles.SessionPromptFileOf(1)), None));
        Assert.Equal(TranscriptBytes, await File.ReadAllBytesAsync(Path.Combine(work, SessionFiles.SessionTranscriptFileOf(1)), None));

        ParcelView evaluation = await judged.EvaluationAsync();
        Assert.Equal("scored", evaluation.Stage);
        Assert.Null(evaluation.Resolution);
        Assert.Equal(("4", Rationale), (TextOf(evaluation, "score"), TextOf(evaluation, "rationale")));
    }

    [Fact]
    public async Task An_unscorable_answer_keeps_the_rationale_ends_not_scored_and_leaves_the_evaluation_open_with_no_score()
    {
        const string Rationale = "The kept transcript did not match its recorded hash, so the step could not be judged.";
        await using Judged judged = await Judged.StartAsync([Answer($$"""{"verdict":"unscorable","rationale":"{{Rationale}}"}""", 2)]);

        FlowRunView judging = await judged.JudgeAsync();

        Assert.Equal(("ended", "not-scored"), (judging.Status, judging.Outcome));
        ParcelView evaluation = await judged.EvaluationAsync();
        Assert.Equal("open", evaluation.Stage);
        Assert.Null(evaluation.Resolution);
        Assert.Equal(((string?)null, Rationale), (TextOf(evaluation, "score"), TextOf(evaluation, "rationale")));
    }

    [Fact]
    public async Task Judging_a_scored_evaluation_again_with_an_unscorable_answer_pauses_the_flow_run_and_keeps_the_score_with_its_rationale()
    {
        const string Scored = "The step wrote the note it was asked for and kept to the format its prompt set.";
        const string Unscorable = "The kept transcript did not match its recorded hash, so the step could not be judged.";
        await using Judged judged = await Judged.StartAsync(
            [Answer($$"""{"verdict":"scored","score":"4","rationale":"{{Scored}}"}""", 2), Answer($$"""{"verdict":"unscorable","rationale":"{{Unscorable}}"}""", 3)]);
        Assert.Equal(("ended", "scored"), ((await judged.JudgeAsync()).Status, (await judged.EvaluationAsync()).Stage));

        FlowRunView again = await judged.JudgeAgainAsync("paused");

        Assert.Equal("paused", again.Status);
        Assert.Contains("does not allow a move from 'scored' to 'open'", again.PauseReason, StringComparison.Ordinal);
        Assert.DoesNotContain(again.Steps, s => s.Step == "keep-reason");
        ParcelView evaluation = await judged.EvaluationAsync();
        Assert.Equal(("scored", (string?)null, (Guid?)again.Id), (evaluation.Stage, evaluation.Resolution, evaluation.LiveFlowRunId));
        Assert.Equal(("4", Scored), (TextOf(evaluation, "score"), TextOf(evaluation, "rationale")));
    }

    [Fact]
    public async Task A_scored_answer_with_no_score_is_sent_back_once_and_pauses_the_flow_run_when_refused_again_with_no_field_written()
    {
        const string NoScore = """{"verdict":"scored","rationale":"The step did what was asked."}""";
        await using Judged judged = await Judged.StartAsync([Answer(NoScore, 2), Answer(NoScore, 3)], until: "paused");

        FlowRunView judging = await judged.JudgeAsync();

        Assert.Equal("paused", judging.Status);
        ScriptedSpawn judge = Assert.Single(judged.Executor.Spawns, s => s.Agent == Judge);
        Assert.Equal(judge.Handle, Assert.Single(judged.Executor.Resumes).Handle);
        ParcelView evaluation = await judged.EvaluationAsync();
        Assert.Equal("open", evaluation.Stage);
        Assert.Equal(((string?)null, (string?)null), (TextOf(evaluation, "score"), TextOf(evaluation, "rationale")));
    }

    [Fact]
    public async Task A_project_the_evals_module_is_off_for_cannot_create_an_evaluation_or_see_the_judge_flow_and_one_it_is_on_for_can()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        await RegisteredProjects.AddAsync(daemon, On, None);
        await RegisteredProjects.AddAsync(daemon, Off, None);
        await daemon.Services.GetRequiredService<ProjectService>().SetModulesAsync(
            Principal.LocalOwner, On, [SoftwareSteps.Module, ModuleComposition.EvalsModule], None);
        using var client = new DaemonClient(temp.Home);

        // Off: the add is refused, nothing is created, and neither the type nor the flow is the project's.
        DomainException refused = await Assert.ThrowsAsync<DomainException>(
            () => client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Off, "evaluation", "Judge a step", null), None));
        Assert.Contains("'evaluation' is not an installed parcel type", refused.Message, StringComparison.Ordinal);
        Assert.Empty(await client.GetAsync<List<ParcelView>>($"/parcels?project={Off}", None));
        Assert.DoesNotContain("evaluation", (await client.GetAsync<List<TypeView>>($"/types?project={Off}", None)).Select(t => t.Name));
        Assert.DoesNotContain(Judge, (await client.GetAsync<List<FlowView>>($"/flows?project={Off}", None)).Select(f => f.Name));

        // On: both are the project's, and an evaluation is created at open with nothing started on it.
        Assert.Contains("evaluation", (await client.GetAsync<List<TypeView>>($"/types?project={On}", None)).Select(t => t.Name));
        Assert.Contains(Judge, (await client.GetAsync<List<FlowView>>($"/flows?project={On}", None)).Select(f => f.Name));
        ParcelView added = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(On, "evaluation", "Judge a step", null), None);
        Assert.Equal(("evaluation", "open", (Guid?)null), (added.Type, added.Stage, added.LiveFlowRunId));
        Assert.Empty(await client.GetAsync<List<FlowRunView>>($"/flow-runs?project={On}", None));

        await daemon.StopAsync(None);
    }

    private static string? TextOf(ParcelView parcel, string field) => Assert.Single(parcel.Fields, f => f.Name == field).Value?.Text;

    /// <summary>
    /// A composed daemon with the evals module on for <see cref="On"/>, holding a finished flow run whose
    /// <c>act</c> step kept a prompt and a transcript on this node that match the hashes its answer recorded,
    /// and an executor whose judge answers as the test scripts it.
    /// </summary>
    private sealed class Judged : IAsyncDisposable
    {
        private readonly string until;

        private Judged(TemporaryHome temp, ScriptedExecutor executor, RunningDaemon daemon, DaemonClient client, Guid worked, string until)
        {
            Temp = temp;
            Executor = executor;
            Daemon = daemon;
            Client = client;
            Worked = worked;
            this.until = until;
        }

        public TemporaryHome Temp { get; }

        public ScriptedExecutor Executor { get; }

        public RunningDaemon Daemon { get; }

        public DaemonClient Client { get; }

        /// <summary>The finished flow run whose <c>act</c> step is judged.</summary>
        public Guid Worked { get; }

        public Guid EvaluationId { get; private set; }

        public static async Task<Judged> StartAsync(IReadOnlyList<ScriptEntry> judge, string until = "ended")
        {
            var temp = new TemporaryHome();
            var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
            {
                ["build"] = [Answer("""{"verdict":"done","summary":"done"}""", 1, new SessionFileHashes(FileHash.Of(PromptBytes), FileHash.Of(TranscriptBytes)))],
                [Judge] = judge,
            });
            RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, None);
            await RegisteredProjects.AddAsync(daemon, On, None);
            await daemon.Services.GetRequiredService<ProjectService>().SetModulesAsync(
                Principal.LocalOwner, On, [SoftwareSteps.Module, ModuleComposition.EvalsModule], None);
            await Publishing.TypeAsync(daemon, On, Work);
            await Publishing.FlowAsync(daemon, On, Act);
            var client = new DaemonClient(temp.Home);

            ParcelView worked = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(On, Work.Name, "Write the release note", null), None);
            FlowRunView acted = await FlowRunDriver.UntilAsync(client, On, (await FlowRunDriver.StartAsync(client, On, worked.Id, Act.Name)).Id, "ended");
            string transcript = temp.Home.SessionTranscriptPath(On, acted.Id, Assert.Single(executor.Spawns).Handle.Id);
            Keep(NodeHome.SessionPromptPathOf(transcript), PromptBytes);
            Keep(transcript, TranscriptBytes);
            return new Judged(temp, executor, daemon, client, acted.Id, until);
        }

        /// <summary>
        /// Adds an evaluation, sets its <c>flow-run</c> and <c>step</c> fields to the finished flow run and its
        /// <c>act</c> step, and starts the <c>judge</c> flow on it, each through the call its <c>coa</c> command
        /// makes, then waits for the flow run to reach the state the test expects.
        /// </summary>
        public async Task<FlowRunView> JudgeAsync()
        {
            ParcelView added = await Client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(On, "evaluation", "Judge the release note", null), None);
            Assert.Equal("open", added.Stage);
            EvaluationId = added.Id;
            await Client.PostAsync<ParcelView>("/parcels/set-field", new ParcelSetFieldRequest(On, added.Id, "flow-run", FieldValue.OfText(Worked.ToString())), None);
            await Client.PostAsync<ParcelView>("/parcels/set-field", new ParcelSetFieldRequest(On, added.Id, "step", FieldValue.OfText("act")), None);
            return await JudgeAgainAsync();
        }

        /// <summary>
        /// Starts the <c>judge</c> flow on the evaluation <see cref="JudgeAsync"/> added, through the call
        /// <c>coa flow start</c> makes, and waits for the flow run to reach <paramref name="state"/>, or the
        /// state the test expects when it names none.
        /// </summary>
        public async Task<FlowRunView> JudgeAgainAsync(string? state = null)
        {
            FlowRunView started = await Client.PostAsync<FlowRunView>("/flow-runs", new FlowRunStartRequest(On, EvaluationId, Judge), None);
            return await FlowRunDriver.UntilAsync(Client, On, started.Id, state ?? until);
        }

        /// <summary>The evaluation as <c>GET /parcels</c> lists it for the project.</summary>
        public async Task<ParcelView> EvaluationAsync() =>
            Assert.Single(await Client.GetAsync<List<ParcelView>>($"/parcels?project={On}", None), p => p.Id == EvaluationId);

        public async ValueTask DisposeAsync()
        {
            await Daemon.StopAsync(None);
            await Daemon.DisposeAsync();
            Client.Dispose();
            Temp.Dispose();
        }

        private static void Keep(string path, byte[] content)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path) ?? throw new InvalidOperationException("No directory."));
            using FileStream file = File.Create(NodeHome.KeptPathOf(path));
            using var gzip = new GZipStream(file, CompressionLevel.Optimal);
            gzip.Write(content);
        }
    }
}
