using System.Text.Json;
using Coanda.Cli;
using Coanda.Core;
using Coanda.Core.Definitions;
using Coanda.Core.Flows;
using Coanda.Core.Parcels;
using Coanda.Core.Registry;
using Coanda.Core.Triggers;
using Coanda.Core.Types;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Definitions;
using Coanda.Daemon.Executors;
using Coanda.Daemon.Projects;
using Coanda.Modules.Software;
using Coanda.Tests.Daemon.FlowRuns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RegisteredProject = Coanda.Core.Projects.Project;
using static Coanda.Tests.Daemon.Triggers.TriggerFiring;

namespace Coanda.Tests.Daemon.Triggers;

/// <summary>
/// The evals module's <c>judge-on-end</c> trigger on a running daemon: in a project the evals module is switched on
/// for, the end of a flow run of a flow named <c>build</c> creates one evaluation naming that flow run and its
/// <c>build</c> step and starts the judge flow on it, an end handled again starts the judge on the evaluation it
/// created and creates no second, and a further end within the hour is dropped at the cap of 1. The end of another
/// flow, and a build's end in a project the module is off for, create nothing; a project trigger of the same name in
/// another letter case points the judge at another flow's step instead.
/// </summary>
/// <remarks>
/// Every test here counts the judge flow runs the trigger starts as part of what it asserts. Each judge spawn is
/// answered <c>unscorable</c>, since no kept session is written here, so each judge flow run ends at once.
/// </remarks>
public sealed class JudgeTriggerTests
{
    private const string On = "judged";
    private const string Off = "plain";
    private const string Judge = "judge";
    private const string Evaluation = "evaluation";
    private const string ShippedKey = "trigger:module:evals/judge-on-end";

    /// <summary>A project type the build and act flows run on, binding no flow, so nothing starts on it but what a test starts.</summary>
    private static readonly ParcelType Work = SoftwareTypes.UnownedTask with { Name = "work", FlowBindings = [] };

    /// <summary>A project flow named <c>build</c> with one agent step named <c>build</c>, which ends as the trigger reads any build's end.</summary>
    private static readonly Flow Build = OneAgentStep("build", "built");

    /// <summary>A project flow of another name with one agent step named <c>act</c>.</summary>
    private static readonly Flow Act = OneAgentStep("act", "acted");

    /// <summary>A project flow of another name with no agent step, which ends after a short timer.</summary>
    private static readonly Flow Polish = new()
    {
        Name = "polish",
        Accepts = [Work.Name],
        Outcome = "polished",
        Budget = 1m,
        SpawnCap = 1,
        Steps =
        [
            new FlowStep
            {
                Name = "wait",
                SystemStep = CoreSystemSteps.Timer,
                Arguments = new Dictionary<string, JsonElement> { ["seconds"] = FlowValue.Of(0.01) },
                Transitions = [new FlowTransition { Field = "verdict", Value = FlowValue.Of("done"), VisitCap = 1, Target = Flow.End }],
            },
        ],
    };

    private static Flow OneAgentStep(string name, string outcome) => new()
    {
        Name = name,
        Accepts = [Work.Name],
        Outcome = outcome,
        Budget = 1m,
        SpawnCap = 1,
        Steps =
        [
            new FlowStep
            {
                Name = name,
                Agent = "build",
                AnswerSchema = "build",
                Transitions = [new FlowTransition { Field = "verdict", Value = FlowValue.Of("done"), VisitCap = 1, Target = Flow.End }],
            },
        ],
    };

    private static ScriptEntry Answer(string answer, int ordinal) => new(answer, $"/transcripts/{ordinal}.jsonl", Scripts.Usage(ordinal));

    /// <summary>An executor answering <paramref name="builds"/> agent steps done and <paramref name="judges"/> judge spawns unscorable.</summary>
    private static ScriptedExecutor Executor(int builds, int judges) => new(new Dictionary<string, IReadOnlyList<ScriptEntry>>
    {
        ["build"] = [.. Enumerable.Range(1, builds).Select(i => Answer("""{"verdict":"done","summary":"done"}""", i))],
        [Judge] = [.. Enumerable.Range(1, judges).Select(i => Answer(
            """{"verdict":"unscorable","rationale":"The kept session of the step is not on this node, so it could not be judged."}""", 100 + i))],
    });

    /// <summary>Registers <paramref name="project"/>, switches the evals module on for it when <paramref name="evals"/>, and publishes the work type and the three flows.</summary>
    private static async Task AddAsync(RunningDaemon daemon, string project, bool evals)
    {
        await RegisteredProjects.AddAsync(daemon, project, None);
        if (evals)
        {
            await daemon.Services.GetRequiredService<ProjectService>().SetModulesAsync(
                Principal.LocalOwner, project, [SoftwareSteps.Module, ModuleComposition.EvalsModule], None);
        }

        await Publishing.TypeAsync(daemon, project, Work);
        foreach (Flow flow in new[] { Build, Act, Polish })
        {
            await Publishing.FlowAsync(daemon, project, flow);
        }
    }

    /// <summary>Publishes <paramref name="trigger"/> in <paramref name="project"/>'s scope through the running daemon's definition service.</summary>
    private static async Task PublishAsync(RunningDaemon daemon, string project, TriggerDefinition trigger)
    {
        DefinitionService definitions = daemon.Services.GetRequiredService<DefinitionService>();
        Definition draft = await definitions.DraftAsync(
            Principal.LocalOwner, DefinitionKind.Trigger, DefinitionScope.Project, project, trigger.Name,
            TriggerDefinition.CanonicalJson(trigger), trigger.Hash, null, None);
        await definitions.PublishAsync(Principal.LocalOwner, project, draft.Id, None);
    }

    /// <summary>Adds a work parcel titled <paramref name="title"/>, runs <paramref name="flow"/> on it to its end, and gives both.</summary>
    private static async Task<(ParcelView Parcel, FlowRunView Ended)> RunAsync(DaemonClient client, string project, string title, Flow flow)
    {
        ParcelView parcel = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(project, Work.Name, title, null), None);
        FlowRunView started = await FlowRunDriver.StartAsync(client, project, parcel.Id, flow.Name);
        FlowRunView ended = await FlowRunDriver.UntilAsync(client, project, started.Id, "ended");
        Assert.Equal((flow.Name, flow.Outcome), (ended.FlowName, ended.Outcome));
        return (parcel, ended);
    }

    private static async Task<List<ParcelView>> EvaluationsAsync(DaemonClient client, string project) =>
        [.. (await client.GetAsync<List<ParcelView>>($"/parcels?project={project}", None)).Where(p => p.Type == Evaluation)];

    private static async Task<List<FlowRunView>> JudgeRunsAsync(DaemonClient client, string project) =>
        [.. (await client.GetAsync<List<FlowRunView>>($"/flow-runs?project={project}", None)).Where(f => f.FlowName == Judge)];

    /// <summary>Waits for an evaluation to appear in <paramref name="project"/> and gives the first.</summary>
    private static async Task<ParcelView> FirstEvaluationAsync(DaemonClient client, string project)
    {
        await FlowRunDriver.UntilAsync(async () => (await EvaluationsAsync(client, project)).Count > 0, $"an evaluation appears in {project}");
        return (await EvaluationsAsync(client, project))[0];
    }

    /// <summary>Waits for the judge flow run on <paramref name="evaluation"/> to end and gives it.</summary>
    private static async Task<FlowRunView> JudgedAsync(DaemonClient client, string project, ParcelView evaluation)
    {
        FlowRunView bound = await FlowRunDriver.BoundAsync(client, project, evaluation.Id);
        return await FlowRunDriver.UntilAsync(client, project, bound.Id, "ended");
    }

    private static string? TextOf(ParcelView parcel, string field) => Assert.Single(parcel.Fields, f => f.Name == field).Value?.Text;

    /// <summary>
    /// The evaluation <paramref name="key"/> made for the end of <paramref name="ended"/> on <paramref name="parcel"/>, naming
    /// <paramref name="step"/>, and the one judge flow run started on it, which the same firing started and which ended.
    /// </summary>
    private static void AssertJudged(ParcelView evaluation, FlowRunView judged, ParcelView parcel, FlowRunView ended, string step, string key)
    {
        Assert.Equal(parcel.Title, evaluation.Title);
        Assert.Equal((TriggerEvent.FlowRunId(ended.Id), step), (TextOf(evaluation, "flow-run"), TextOf(evaluation, "step")));
        Assert.Equal([new ParcelRelation(RelationKinds.DerivedFrom, parcel.Id, ended.Id)], evaluation.Relations);
        Assert.Equal(TriggerKey.ForFlowRunEnd(key, ended.Id), evaluation.CreatedBy);
        Assert.Equal((Judge, evaluation.CreatedBy, "not-scored"), (judged.FlowName, judged.StartedBy, judged.Outcome));
    }

    private static bool OverCap(RecordingLogger logs, string project, Guid flowRun) =>
        logs.Entries.Any(entry => entry.Level == LogLevel.Warning
            && entry.Message.Contains(ShippedKey, StringComparison.Ordinal)
            && entry.Message.Contains($"project {project}", StringComparison.Ordinal)
            && entry.Message.Contains("hourly cap of 1", StringComparison.Ordinal)
            && entry.Message.Contains($"the end of flow run {Ids.Short(flowRun)}", StringComparison.Ordinal));

    [Fact]
    public async Task The_end_of_a_build_creates_one_evaluation_of_its_build_step_and_starts_the_judge_flow_on_it()
    {
        using var temp = new TemporaryHome();
        ScriptedExecutor executor = Executor(builds: 1, judges: 1);
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, None);
        await AddAsync(daemon, On, evals: true);
        using var client = new DaemonClient(temp.Home);

        (ParcelView parcel, FlowRunView build) = await RunAsync(client, On, "Write the parser", Build);
        ParcelView evaluation = await FirstEvaluationAsync(client, On);
        FlowRunView judged = await JudgedAsync(client, On, evaluation);

        AssertJudged(evaluation, judged, parcel, build, "build", ShippedKey);
        Assert.Single(await EvaluationsAsync(client, On));

        // the project's flow runs are the build and the one judge flow run the trigger started, and nothing else
        Assert.Equal(
            [("build", parcel.Id), (Judge, evaluation.Id)],
            (await client.GetAsync<List<FlowRunView>>($"/flow-runs?project={On}", None)).Select(f => (f.FlowName, f.ParcelId)).Order());

        // the judge read the evaluation's fields: the build's full id and its build step
        string context = Assert.Single(executor.Spawns, s => s.Agent == Judge).Context;
        Assert.Contains($"Field `flow-run`: `{build.Id}`", context, StringComparison.Ordinal);
        Assert.Contains("Field `step`: `build`", context, StringComparison.Ordinal);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task An_end_handled_again_starts_the_judge_on_the_evaluation_it_created_and_creates_no_second_and_logs_no_over_cap_warning()
    {
        using var temp = new TemporaryHome();
        Flow build = Waiting("build", "approved");
        Guid parcelId = Guid.Empty;
        Guid ended = Guid.Empty;
        Guid created = Guid.Empty;
        string origin = string.Empty;
        await SeedAsync(temp, async seeded =>
        {
            ProjectService projects = ProjectServices.Software(seeded.Store, TimeProvider.System);
            RegisteredProject registered = await projects.ShowAsync(Principal.LocalOwner, Project, None)
                ?? throw new InvalidOperationException($"No project '{Project}'.");
            await projects.SetModulesAsync(Principal.LocalOwner, Project, [.. registered.Modules, ModuleComposition.EvalsModule], None);
            await FlowAsync(seeded.Store, build);
            parcelId = await TaskAsync(seeded.Store, "Ended before a stop");
            ended = await seeded.EndedAsync(parcelId, build);

            // the evaluation this node's trigger created for that end before the daemon stopped, with no flow run on it
            origin = TriggerKey.ForFlowRunEnd(ShippedKey, ended);
            created = (await seeded.Parcels.AddAsync(
                new Principal(origin, Role.Member), Project, Evaluation, "Ended before a stop", null, origin, new DerivedFrom(parcelId, ended),
                [("flow-run", FieldValue.OfText(TriggerEvent.FlowRunId(ended))), ("step", FieldValue.OfText("build"))], [], None)).Id;
            await MarkAsync(seeded.Store, "Marker");
        });

        var logs = new RecordingLogger();
        await using RunningDaemon daemon = await Daemons.StartAsync(
            temp.Home, new DaemonOptions { Executor = Executor(builds: 0, judges: 1), LoggerProvider = logs }, None);
        using var client = new DaemonClient(temp.Home);
        await ParcelTitledAsync(client, "Marker");

        Assert.Equal([created], (await EvaluationsAsync(client, Project)).Select(p => p.Id));
        FlowRunView started = Assert.Single(await JudgeRunsAsync(client, Project));
        Assert.Equal((created, origin), (started.ParcelId, started.StartedBy));
        await FlowRunDriver.UntilAsync(client, Project, started.Id, "ended");

        // the evaluation it found already counts against the cap of 1, and finding it is not weighed against the cap
        Assert.DoesNotContain(logs.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains(ShippedKey, StringComparison.Ordinal));
        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task The_end_of_another_flow_creates_no_evaluation_and_a_build_end_handled_after_it_creates_one()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = Executor(builds: 2, judges: 1) }, None);
        await AddAsync(daemon, On, evals: true);
        using var client = new DaemonClient(temp.Home);

        // no evaluation exists in the project yet, so the cap is not why these ends create none
        await RunAsync(client, On, "Polish the parser", Polish);
        await RunAsync(client, On, "Act on the parser", Act);

        // the loop reads one project's ends in order, so the build's evaluation proves it read past both, and it is the only one
        (ParcelView parcel, FlowRunView build) = await RunAsync(client, On, "Write the parser", Build);
        ParcelView evaluation = await FirstEvaluationAsync(client, On);
        AssertJudged(evaluation, await JudgedAsync(client, On, evaluation), parcel, build, "build", ShippedKey);
        Assert.Single(await EvaluationsAsync(client, On));
        Assert.Single(await JudgeRunsAsync(client, On));

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task The_end_of_a_build_in_a_project_the_evals_module_is_off_for_creates_no_evaluation_and_starts_no_judge()
    {
        using var temp = new TemporaryHome();
        var logs = new RecordingLogger();
        await using RunningDaemon daemon = await Daemons.StartAsync(
            temp.Home, new DaemonOptions { Executor = Executor(builds: 2, judges: 0), LoggerProvider = logs }, None);
        await AddAsync(daemon, Off, evals: false);

        // a marker on the end of a later act run, which the loop handles only after the build's end before it
        await PublishAsync(daemon, Off, Creating("marker", TriggerEvent.FlowRunEndedKind, Fields(("flow", Act.Name)), flow: Polish.Name, type: Work.Name));
        using var client = new DaemonClient(temp.Home);

        await RunAsync(client, Off, "Write the parser", Build);
        (ParcelView acted, _) = await RunAsync(client, Off, "Act on the parser", Act);
        await FlowRunDriver.UntilAsync(
            async () => (await client.GetAsync<List<ParcelView>>($"/parcels?project={Off}", None)).Any(p => p.Id != acted.Id && p.Title == acted.Title),
            "the marker's parcel appears");

        // the project cannot hold an evaluation, so the cap is not why none appears
        Assert.Empty(await EvaluationsAsync(client, Off));
        Assert.Empty(await JudgeRunsAsync(client, Off));

        // the shipped trigger never fired here: a firing refused for want of the evaluation type would be logged under its key
        Assert.DoesNotContain(logs.Entries, entry => entry.Message.Contains(ShippedKey, StringComparison.Ordinal));

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_build_end_past_the_cap_of_one_an_hour_creates_no_evaluation_starts_no_judge_and_logs_the_over_cap_warning()
    {
        using var temp = new TemporaryHome();
        var logs = new RecordingLogger();
        await using RunningDaemon daemon = await Daemons.StartAsync(
            temp.Home, new DaemonOptions { Executor = Executor(builds: 2, judges: 1), LoggerProvider = logs }, None);
        await AddAsync(daemon, On, evals: true);
        using var client = new DaemonClient(temp.Home);

        (ParcelView first, FlowRunView firstBuild) = await RunAsync(client, On, "Write the parser", Build);
        ParcelView evaluation = await FirstEvaluationAsync(client, On);
        AssertJudged(evaluation, await JudgedAsync(client, On, evaluation), first, firstBuild, "build", ShippedKey);

        // the warning is logged as the loop handles the second end, so the counts read after it are final for that end
        (_, FlowRunView secondBuild) = await RunAsync(client, On, "Write the lexer", Build);
        await FlowRunDriver.UntilAsync(() => OverCap(logs, On, secondBuild.Id), "the second build's end is dropped at the cap");

        Assert.Equal([evaluation.Id], (await EvaluationsAsync(client, On)).Select(p => p.Id));
        Assert.Single(await JudgeRunsAsync(client, On));

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_project_trigger_of_the_same_name_in_another_case_judges_another_flows_step_and_no_build()
    {
        using var temp = new TemporaryHome();
        ScriptedExecutor executor = Executor(builds: 2, judges: 1);
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, None);
        await AddAsync(daemon, On, evals: true);

        // the shadow carries a higher cap than the shipped trigger's, so the cap is not why the build is not judged
        TriggerDefinition shadow = EvalsDefinitions.JudgeOnEnd with
        {
            Name = "Judge-On-End",
            Filters = Fields(("flow", Act.Name)),
            Target = new TriggerTarget
            {
                CreateParcel = (EvalsDefinitions.JudgeOnEnd.Target.CreateParcel ?? throw new InvalidOperationException("The trigger creates no parcel.")) with
                {
                    FixedValues = Fields(("step", Act.Steps[0].Name)),
                },
            },
            HourlyCap = 5,
        };
        await PublishAsync(daemon, On, shadow);
        using var client = new DaemonClient(temp.Home);

        // the loop reads one project's ends in order, so the act run's evaluation proves it read past the build's end
        await RunAsync(client, On, "Write the parser", Build);
        (ParcelView parcel, FlowRunView act) = await RunAsync(client, On, "Act on the parser", Act);
        ParcelView evaluation = await FirstEvaluationAsync(client, On);

        AssertJudged(evaluation, await JudgedAsync(client, On, evaluation), parcel, act, "act", $"trigger:project:{On}/judge-on-end");
        Assert.Single(await EvaluationsAsync(client, On));
        Assert.Single(await JudgeRunsAsync(client, On));
        Assert.Contains("Field `step`: `act`", Assert.Single(executor.Spawns, s => s.Agent == Judge).Context, StringComparison.Ordinal);

        await daemon.StopAsync(None);
    }
}
