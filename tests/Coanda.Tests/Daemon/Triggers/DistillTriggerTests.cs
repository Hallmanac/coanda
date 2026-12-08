using System.Text.Json;
using Coanda.Cli;
using Coanda.Core.Flows;
using Coanda.Core.Parcels;
using Coanda.Core.Registry;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Executors;
using Coanda.Daemon.Projects;
using Coanda.Modules.Software;
using Coanda.Tests.Daemon.FlowRuns;
using Coanda.Tests.Modules.Software.GitHub;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Daemon.Triggers;

/// <summary>
/// The record module's trigger on the end of a task's build flow run: in a project the record module is switched
/// on for, it creates one distillation titled as the task, derived from the task and the build flow run, and starts
/// the distill flow on it; it fires on no other flow's end and on no build's end on a parcel of another type; in a
/// project the module is off for it does nothing; and it leaves the task it fired for as it found it.
/// </summary>
public sealed class DistillTriggerTests
{
    private const string On = "kept";
    private const string Off = "plain";
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>The distill agent's answer: nothing worth keeping, so the distill flow run ends at once.</summary>
    private static readonly ScriptEntry NothingToDistill =
        new("""{"verdict":"none","summary":"The build went as planned."}""", "/transcripts/distill.jsonl", Scripts.Usage(1));

    /// <summary>A flow of one short timer step that ends with <paramref name="outcome"/>, named <paramref name="name"/> and accepting <paramref name="accepts"/>.</summary>
    private static Flow Quick(string name, string outcome, params string[] accepts) => new()
    {
        Name = name,
        Accepts = accepts,
        Outcome = outcome,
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

    private static Task SwitchOnRecordAsync(RunningDaemon daemon, string project) =>
        daemon.Services.GetRequiredService<ProjectService>().SetModulesAsync(
            Principal.LocalOwner, project, [SoftwareSteps.Module, ModuleComposition.RecordModule], None);

    private static Task<List<ParcelView>> ParcelsAsync(DaemonClient client, string project) =>
        client.GetAsync<List<ParcelView>>($"/parcels?project={project}", None);

    private static async Task<List<ParcelView>> DistillationsAsync(DaemonClient client, string project) =>
        [.. (await ParcelsAsync(client, project)).Where(p => p.Type == RecordDefinitions.Distillation.Name)];

    /// <summary>
    /// Waits for the first distillation to appear in <paramref name="project"/> and for the distill flow run on it to
    /// end, and reads both again once it has: the scripted <c>none</c> answer ends the run and closes the distillation
    /// at once, so a read before that end could catch the distillation at either stage.
    /// </summary>
    private static async Task<(ParcelView Distillation, FlowRunView Distill)> DistilledAsync(DaemonClient client, string project)
    {
        await FlowRunDriver.UntilAsync(async () => (await DistillationsAsync(client, project)).Count > 0, $"a distillation appears in {project}");
        Guid distillationId = (await DistillationsAsync(client, project))[0].Id;
        FlowRunView bound = await FlowRunDriver.BoundAsync(client, project, distillationId);
        FlowRunView distill = await FlowRunDriver.UntilAsync(client, project, bound.Id, "ended");
        ParcelView distillation = await client.GetAsync<ParcelView>($"/parcels/{distillationId}?project={project}", None);
        return (distillation, distill);
    }

    /// <summary>Starts <paramref name="flow"/> on <paramref name="parcelId"/> and waits for it to end.</summary>
    private static async Task<FlowRunView> RunAsync(DaemonClient client, string project, Guid parcelId, string flow)
    {
        FlowRunView started = await FlowRunDriver.StartAsync(client, project, parcelId, flow);
        return await FlowRunDriver.UntilAsync(client, project, started.Id, "ended");
    }

    /// <summary>
    /// The distillation the trigger made for the end of <paramref name="build"/> on <paramref name="task"/>: titled as
    /// the task, derived from the task by that flow run, and the distill flow run started on it by the same trigger,
    /// which found nothing to distill and closed it.
    /// </summary>
    private static void AssertDistilled(ParcelView distillation, FlowRunView distill, ParcelView task, FlowRunView build)
    {
        Assert.Equal(
            (RecordDefinitions.Distillation.Hash, "closed", "distilled", task.Title),
            (distillation.TypeHash, distillation.Stage, distillation.Resolution, distillation.Title));
        Assert.Equal([new ParcelRelation(RelationKinds.DerivedFrom, task.Id, build.Id)], distillation.Relations);
        Assert.Contains("distill-on-build-end", distillation.CreatedBy, StringComparison.Ordinal);
        Assert.Contains(build.Id.ToString(), distillation.CreatedBy, StringComparison.Ordinal);
        Assert.Equal(
            ("distill", RecordDefinitions.Distill.Hash, distillation.CreatedBy, "nothing-to-distill"),
            (distill.FlowName, distill.FlowHash, distill.StartedBy, distill.Outcome));
    }

    [Fact]
    public async Task The_shipped_build_on_a_task_is_distilled_in_the_project_the_record_module_is_on_for_only_and_the_task_is_left_alike_in_both()
    {
        using var temp = new TemporaryHome();
        Dictionary<string, IReadOnlyList<ScriptEntry>> script = new()
        {
            ["build"] = [Scripts.Answer("done", 11), Scripts.Answer("done", 12), Scripts.Answer("done", 13)],
            ["reviewer-adversarial"] = [Scripts.Answer("clean", 21), Scripts.Answer("clean", 22), Scripts.Answer("clean", 23)],
            ["reviewer-conformance"] = [Scripts.Answer("clean", 31), Scripts.Answer("clean", 32), Scripts.Answer("clean", 33)],
            ["reviewer-security"] = [Scripts.Answer("clean", 41), Scripts.Answer("clean", 42), Scripts.Answer("clean", 43)],
            ["distill"] = [NothingToDistill],
        };
        var executor = new ScriptedExecutor(script);
        await using RunningDaemon daemon = await Daemons.StartAsync(
            temp.Home, new DaemonOptions { Executor = executor }, new SoftwareHosting { GitHubHandler = new FakeGitHub().Handler }, None);
        await RegisteredProjects.AddAsync(daemon, Off, None);
        await RegisteredProjects.AddAsync(daemon, On, None);
        await SwitchOnRecordAsync(daemon, On);
        using var client = new DaemonClient(temp.Home);

        // the shipped build runs to its end on a task in each project, and the shipped merge follows it there
        Dictionary<string, (ParcelView Task, FlowRunView Build)> ran = [];
        foreach (string project in new[] { Off, On })
        {
            ParcelView task = await FlowRunDriver.TaskAtBuildAsync(client, project, "Write the parser");
            FlowRunView build = await FlowRunDriver.BoundAsync(client, project, task.Id);
            build = await FlowRunDriver.UntilAsync(client, project, build.Id, "ended");
            Assert.Equal(("build", "pr-opened"), (build.FlowName, build.Outcome));
            FlowRunView merge = await FlowRunDriver.FollowerAsync(client, project, task.Id, build.Id, "merge");
            await FlowRunDriver.HeldAsync(client, project, merge.Id);
            ran[project] = (task, build);
        }

        // on: one distillation of the task and its build, with the distill flow run started on it
        (ParcelView distillation, FlowRunView distill) = await DistilledAsync(client, On);
        AssertDistilled(distillation, distill, ran[On].Task, ran[On].Build);
        Assert.Single(await DistillationsAsync(client, On));

        // the distill step read the task's fields and the build flow run's recordings through the origin source
        string context = Assert.Single(executor.Spawns, s => s.Agent == "distill").Context;
        Assert.Contains($"origin parcel: parcel {ran[On].Task.Id}", context, StringComparison.Ordinal);
        Assert.Contains(TaskFields.ObjectiveValue.Text ?? string.Empty, context, StringComparison.Ordinal);
        Assert.Contains($"origin flow run: flow run {ran[On].Build.Id} of flow", context, StringComparison.Ordinal);
        Assert.Contains("answer 12", context, StringComparison.Ordinal);
        Assert.Contains("answer 22", context, StringComparison.Ordinal);

        // off: a later task's bound build proves the trigger loop has read past the first build's end, and no
        // distillation was made of it
        ParcelView later = await FlowRunDriver.TaskAtBuildAsync(client, Off, "A later task");
        await FlowRunDriver.BoundAsync(client, Off, later.Id);
        Assert.Empty(await DistillationsAsync(client, Off));
        Assert.DoesNotContain(
            await FlowRunDriver.OfParcelAsync(client, Off, ran[Off].Task.Id), f => f.FlowName == "distill");

        // the task the trigger fired for stands as the one it did not fire for
        ParcelView onTask = await client.GetAsync<ParcelView>($"/parcels/{ran[On].Task.Id}?project={On}", None);
        ParcelView offTask = await client.GetAsync<ParcelView>($"/parcels/{ran[Off].Task.Id}?project={Off}", None);
        Assert.Equal((offTask.Stage, offTask.Resolution), (onTask.Stage, onTask.Resolution));
        Assert.Equal(Shown(offTask.Fields), Shown(onTask.Fields));
        Assert.Empty(onTask.Relations);
        Assert.Empty(offTask.Relations);

        await daemon.StopAsync(None);
    }

    /// <summary>Each field as its name, kind, and value written as JSON, so two parcels' fields compare by value.</summary>
    private static List<(string Name, string Kind, string Value)> Shown(IReadOnlyList<ParcelFieldView> fields) =>
        [.. fields.Select(f => (f.Name, f.Kind, JsonSerializer.Serialize(f.Value)))];

    [Fact]
    public async Task The_end_of_another_flow_on_a_task_or_of_a_flow_named_build_on_another_type_creates_no_distillation()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>> { ["distill"] = [NothingToDistill] });
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, None);
        await RegisteredProjects.AddAsync(daemon, On, None);
        await SwitchOnRecordAsync(daemon, On);
        // a project flow of another name on a task, and a stand-in named build, which resolves ahead of the shipped one
        await Publishing.FlowAsync(daemon, On, Quick("polish", "polished", "task"));
        await Publishing.FlowAsync(daemon, On, Quick("build", "built", "idea", "task"));
        using var client = new DaemonClient(temp.Home);

        ParcelView polished = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(On, "task", "Polish the parser", null), None);
        FlowRunView polish = await RunAsync(client, On, polished.Id, "polish");
        Assert.Equal("polished", polish.Outcome);

        ParcelView idea = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(On, "idea", "Build an idea", null), None);
        FlowRunView ideaBuild = await RunAsync(client, On, idea.Id, "build");
        Assert.Equal("built", ideaBuild.Outcome);

        // a build's end on a task after both proves the trigger loop read past them, since it reads one project's
        // events in order, and is the only end distilled
        ParcelView task = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(On, "task", "Write the parser", null), None);
        FlowRunView build = await RunAsync(client, On, task.Id, "build");
        (ParcelView distillation, FlowRunView distill) = await DistilledAsync(client, On);

        AssertDistilled(distillation, distill, task, build);
        Assert.Single(await DistillationsAsync(client, On));

        await daemon.StopAsync(None);
    }
}
