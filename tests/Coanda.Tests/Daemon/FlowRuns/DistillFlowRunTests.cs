using System.Text.Json;
using Coanda.Cli;
using Coanda.Cli.Commands;
using Coanda.Core.Flows;
using Coanda.Core.Parcels;
using Coanda.Core.Registry;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Executors;
using Coanda.Daemon.Parcels;
using Coanda.Daemon.Projects;
using Coanda.Daemon.SystemSteps;
using Coanda.Modules.Software;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Daemon.FlowRuns;

/// <summary>
/// The record module's distill flow on the scripted executor, for a distillation parcel in a project the record
/// module is switched on for: a <c>propose</c> answer pauses the flow run at its gate, where an answer of
/// <c>pursue</c> derives one lesson per entry, at the lesson type's entry stage with the entry's field values and
/// derived from the distillation, and ends it with the outcome <c>lessons-derived</c>, and an answer of <c>stop</c>
/// ends it with the outcome <c>stopped</c> and none; a <c>none</c> answer ends it with the outcome
/// <c>nothing-to-distill</c>, with no pause and no lesson. Every end closes the distillation as distilled.
/// </summary>
public sealed class DistillFlowRunTests
{
    private const string Project = "kept";
    private static readonly CancellationToken None = CancellationToken.None;

    private const string TwoLessons =
        """
        {"verdict":"propose","summary":"The review found the same gap twice.","parcels":[
        {"type":"lesson","title":"Seal new records","fields":{"lesson":{"text":"Seal every new record, since the conformance reviewer refuses an unsealed one."},"provenance":{"text":"Task 1, build flow run 2, step review."}}},
        {"type":"lesson","title":"Count shipped definitions","fields":{"lesson":{"text":"Raise the stored definition count when a module ships a new definition."},"provenance":{"text":"Task 1, build flow run 2, step gates."}}}]}
        """;

    /// <summary>The lesson and provenance each entry of <see cref="TwoLessons"/> carries, in its order.</summary>
    private static readonly (string Title, string Lesson, string Provenance)[] TwoLessonsFields =
    [
        ("Seal new records", "Seal every new record, since the conformance reviewer refuses an unsealed one.", "Task 1, build flow run 2, step review."),
        ("Count shipped definitions", "Raise the stored definition count when a module ships a new definition.", "Task 1, build flow run 2, step gates."),
    ];

    /// <summary>
    /// Starts a daemon whose distill agent answers <paramref name="answer"/>, switches the record module on for the
    /// project, adds a distillation, and starts the distill flow on it.
    /// </summary>
    private static async Task<(RunningDaemon Daemon, DaemonClient Client, ScriptedExecutor Executor, ParcelView Distillation, Guid FlowRunId)> DistillingAsync(
        TemporaryHome temp, string answer)
    {
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["distill"] = [new ScriptEntry(answer, "/transcripts/1.jsonl", Scripts.Usage(1))],
        });
        RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await daemon.Services.GetRequiredService<ProjectService>().SetModulesAsync(
            Principal.LocalOwner, Project, [SoftwareSteps.Module, ModuleComposition.RecordModule], None);
        var client = new DaemonClient(temp.Home);
        ParcelView distillation = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "distillation", "Write the parser", null), None);
        Assert.Equal(("distilling", RecordDefinitions.Distillation.Hash), (distillation.Stage, distillation.TypeHash));
        FlowRunView flowRun = await FlowRunDriver.StartAsync(client, Project, distillation.Id, "distill");
        Assert.Equal(("distill", RecordDefinitions.Distill.Hash), (flowRun.FlowName, flowRun.FlowHash));
        return (daemon, client, executor, distillation, flowRun.Id);
    }

    /// <summary>Every parcel in the project but the window deliveries the courier makes of each pause.</summary>
    private static async Task<List<Parcel>> ParcelsAsync(RunningDaemon daemon) =>
        CourierParcels.Without(await daemon.Services.GetRequiredService<ParcelService>().ListAsync(Principal.LocalOwner, Project, None));

    /// <summary>Waits for the flow run to pause at its gate, and holds it to the gate's lever, with no lesson derived yet.</summary>
    private static async Task AtGateAsync(RunningDaemon daemon, DaemonClient client, ScriptedExecutor executor, ParcelView distillation, Guid flowRunId)
    {
        FlowRunView paused = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "paused");

        Assert.Equal("gate", paused.CurrentStep);
        Assert.Equal(["distill", "gate"], paused.Steps.Select(s => s.Step));
        Assert.Equal("Step 'gate' waits for a person.", paused.PauseReason);
        Assert.Equal(RecordDefinitions.DistillGateLever, paused.Lever);
        IReadOnlyList<string> shown = FlowRunRendering.Show(paused);
        int distill = shown.ToList().FindIndex(line => line.StartsWith("  distill  ", StringComparison.Ordinal));
        // the lever sends the person here to read each lesson whole: its title, its lesson text, and its provenance
        Assert.Equal(
            [
                "    parcels[1]  type=lesson  title=Seal new records",
                "      fields.lesson.text=Seal every new record, since the conformance reviewer refuses an unsealed one.",
                "      fields.provenance.text=Task 1, build flow run 2, step review.",
                "    parcels[2]  type=lesson  title=Count shipped definitions",
                "      fields.lesson.text=Raise the stored definition count when a module ships a new definition.",
                "      fields.provenance.text=Task 1, build flow run 2, step gates.",
            ],
            shown.Skip(distill + 1).Take(6));

        // the confined distill agent the record module ships, launched once
        ScriptedSpawn spawned = Assert.Single(executor.Spawns);
        Assert.Equal("distill", spawned.Agent);
        Assert.Equal(distillation.Id, Assert.Single(await ParcelsAsync(daemon)).Id);
    }

    /// <summary>The distillation closed as distilled, and the outcome the flow run ended with.</summary>
    private static async Task<string?> ClosedAsync(DaemonClient client, ParcelView distillation, Guid flowRunId)
    {
        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");
        ParcelView closed = await client.GetAsync<ParcelView>($"/parcels/{distillation.Id}?project={Project}", None);
        Assert.Equal(("closed", "distilled", (Guid?)null), (closed.Stage, closed.Resolution, closed.LiveFlowRunId));
        return ended.Outcome;
    }

    [Fact]
    public async Task A_propose_answer_waits_at_the_gate_and_pursue_derives_one_lesson_per_entry_with_its_fields_ends_with_lessons_derived_and_closes_the_distillation()
    {
        using var temp = new TemporaryHome();
        (RunningDaemon daemon, DaemonClient client, ScriptedExecutor executor, ParcelView distillation, Guid flowRunId) = await DistillingAsync(temp, TwoLessons);
        await using (daemon)
        using (client)
        {
            await AtGateAsync(daemon, client, executor, distillation, flowRunId);

            await FlowRunDriver.ResumeAsync(client, Project, flowRunId, null, "pursue");

            Assert.Equal("lessons-derived", await ClosedAsync(client, distillation, flowRunId));
            FlowRunView ended = await FlowRunDriver.ShowAsync(client, Project, flowRunId);
            Assert.Equal(["distill", "gate", "derive-parcels"], ended.Steps.Select(s => s.Step));
            JsonElement result = ended.Steps[^1].Result ?? throw new InvalidOperationException("The derive-parcels step recorded no result.");
            List<Guid> ids = [.. result.GetProperty(DeriveParcelsSystemStep.ParcelIdsMember).EnumerateArray().Select(id => Guid.Parse(id.GetString() ?? string.Empty))];

            List<Parcel> lessons = [.. (await ParcelsAsync(daemon)).Where(p => p.Id != distillation.Id)];
            Assert.Equal(ids.Order(), lessons.Select(p => p.Id).Order());
            List<Parcel> listed = [.. ids.Select(id => lessons.Single(p => p.Id == id))];
            foreach ((Parcel lesson, (string title, string text, string provenance)) in listed.Zip(TwoLessonsFields))
            {
                Assert.Equal(
                    (RecordDefinitions.Lesson.Name, RecordDefinitions.Lesson.Hash, RecordDefinitions.Lesson.EntryStages[0], title, (string?)null),
                    (lesson.TypeName, lesson.TypeHash, lesson.Stage, lesson.Title, lesson.Resolution));
                Assert.Equal(["lesson", "provenance"], lesson.Fields.Keys.Order(StringComparer.Ordinal));
                Assert.Equal(text, lesson.ValueOf("lesson")?.Text);
                Assert.Equal(provenance, lesson.ValueOf("provenance")?.Text);
                ParcelRelation relation = Assert.Single(lesson.Relations);
                Assert.Equal((RelationKinds.DerivedFrom, distillation.Id, (Guid?)flowRunId), (relation.Kind, relation.RelatedParcelId, relation.FlowRunId));
            }

            await daemon.StopAsync(None);
        }
    }

    [Fact]
    public async Task A_propose_answer_waits_at_the_gate_and_stop_ends_the_flow_run_with_stopped_derives_nothing_and_closes_the_distillation()
    {
        using var temp = new TemporaryHome();
        (RunningDaemon daemon, DaemonClient client, ScriptedExecutor executor, ParcelView distillation, Guid flowRunId) = await DistillingAsync(temp, TwoLessons);
        await using (daemon)
        using (client)
        {
            await AtGateAsync(daemon, client, executor, distillation, flowRunId);

            await FlowRunDriver.ResumeAsync(client, Project, flowRunId, null, "stop");

            Assert.Equal("stopped", await ClosedAsync(client, distillation, flowRunId));
            FlowRunView ended = await FlowRunDriver.ShowAsync(client, Project, flowRunId);
            Assert.Equal(["distill", "gate"], ended.Steps.Select(s => s.Step));
            JsonElement answered = ended.Steps[1].Result ?? throw new InvalidOperationException("The gate recorded no result.");
            Assert.Equal("stop", answered.GetProperty(WaitForHumanAnswer.Field).GetString());
            Assert.Equal(distillation.Id, Assert.Single(await ParcelsAsync(daemon)).Id);

            await daemon.StopAsync(None);
        }
    }

    [Fact]
    public async Task A_none_answer_ends_the_flow_run_with_nothing_to_distill_without_a_gate_or_a_lesson_and_closes_the_distillation()
    {
        using var temp = new TemporaryHome();
        (RunningDaemon daemon, DaemonClient client, ScriptedExecutor executor, ParcelView distillation, Guid flowRunId) = await DistillingAsync(
            temp, """{"verdict":"none","summary":"The build went as planned; nothing in it holds beyond this task."}""");
        await using (daemon)
        using (client)
        {
            Assert.Equal("nothing-to-distill", await ClosedAsync(client, distillation, flowRunId));
            FlowRunView ended = await FlowRunDriver.ShowAsync(client, Project, flowRunId);
            Assert.Equal(["distill"], ended.Steps.Select(s => s.Step));
            Assert.Equal("distill", Assert.Single(executor.Spawns).Agent);
            Assert.Equal(distillation.Id, Assert.Single(await ParcelsAsync(daemon)).Id);

            await daemon.StopAsync(None);
        }
    }
}
