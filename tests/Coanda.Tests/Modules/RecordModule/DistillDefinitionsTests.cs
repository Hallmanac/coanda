using System.Text.Json;
using Coanda.Core.Agents;
using Coanda.Core.Flows;
using Coanda.Core.Parcels;
using Coanda.Core.Triggers;
using Coanda.Core.Types;
using Coanda.Daemon.SystemSteps;
using Coanda.Tests.Core;

namespace Coanda.Tests.Modules.RecordModule;

/// <summary>
/// The record module's distill definitions as data: the <c>distillation</c> type that may derive lessons, the
/// <c>distill</c> flow that accepts it alone, the confined <c>distill</c> agent and its answer schema's two shapes,
/// and the trigger that starts the flow at the end of a task's build flow run under an hourly cap.
/// </summary>
public sealed class DistillDefinitionsTests
{
    private static readonly AnswerSchema Schema = RecordDefinitions.DistillAgent.ResolveAnswerSchema();

    private static bool Accepts(string answer) => AnswerValidator.Validate(Schema, answer).IsValid;

    /// <summary>A lesson entry titled <paramref name="title"/>, in the form the derive step reads.</summary>
    private static string Entry(string title, string more = "") =>
        $$$"""{"type":"lesson","title":"{{{title}}}","fields":{"lesson":{"text":"Do the thing."},"provenance":{"text":"Task x, build flow run y."}{{{more}}}}}""";

    private static string Propose(int count) =>
        $$"""{"verdict":"propose","parcels":[{{string.Join(",", Enumerable.Range(1, count).Select(i => Entry($"Lesson {i}")))}}]}""";

    [Fact]
    public void The_distillation_type_may_derive_lessons_binds_no_flow_or_gate_and_closes_one_way()
    {
        ParcelType distillation = RecordDefinitions.Distillation;

        distillation.Validate(GateSet.Shipped.Names);
        Assert.Equal("distillation", distillation.Name);
        Assert.Equal(["lesson"], distillation.Derives);
        Assert.Empty(distillation.FlowBindings);
        Assert.Empty(distillation.GateBindings);
        Assert.Empty(distillation.Fields);
        Assert.Equal("closed", distillation.TerminalStage);
        Assert.Equal(["distilled"], distillation.Resolutions);
        Assert.Single(distillation.Stages, distillation.IsTerminal);
    }

    [Fact]
    public void The_distill_flow_accepts_only_distillation_reads_only_the_origin_and_closes_the_distillation_at_every_end()
    {
        Flow distill = RecordDefinitions.Distill;

        distill.Validate(ShippedSystemSteps.Names);
        Assert.Equal(["distillation"], distill.Accepts);
        Assert.Equal(["distill", "gate", "derive-parcels"], distill.Steps.Select(s => s.Name));
        Assert.Equal(
            [("distill", null), (null, CoreSystemSteps.WaitForHuman), (null, CoreSystemSteps.DeriveParcels)],
            distill.Steps.Select(s => (s.Agent, s.SystemStep)));
        Assert.Equal("distill", distill.Steps[2].Arguments["from"].GetString());

        // the agent step reads the origin and nothing else
        FlowSource source = Assert.Single(distill.Steps[0].Sources);
        Assert.Equal(new FlowSource { Origin = true }, source);

        // one resolution serves every end, and the outcome says how it ended
        Assert.Equal("distilled", distill.Closes);
        Assert.Equal(["distilled"], distill.ClosingResolutions);
        Assert.All(distill.Steps.SelectMany(s => s.Transitions), t => Assert.Null(t.Closes));
        Assert.Equal(["lessons-derived", "nothing-to-distill", "stopped"], distill.EndOutcomes.Order(StringComparer.Ordinal));

        // a refused list pauses rather than going back to the agent
        Assert.Equal(["done"], distill.Steps[2].Transitions.Select(t => t.Value.GetString()));

        // no larger than the discovery flow's budget and spawn cap
        Assert.InRange(distill.Budget, 0.01m, SoftwareFlows.Discovery.Budget);
        Assert.InRange(distill.SpawnCap, 1, SoftwareFlows.Discovery.SpawnCap);
    }

    [Fact]
    public void The_gates_lever_says_how_to_read_the_proposal_and_answer_pursue_or_stop_and_never_suggests_stopping_the_flow_run()
    {
        string lever = RecordDefinitions.DistillGateLever;

        Assert.Contains("coa flow-run show", lever, StringComparison.Ordinal);
        Assert.Contains("coa flow-run resume with --answer pursue", lever, StringComparison.Ordinal);
        Assert.Contains("--answer stop", lever, StringComparison.Ordinal);
        Assert.Contains("To decline, answer stop", lever, StringComparison.Ordinal);
        Assert.DoesNotContain("coa flow-run stop", lever, StringComparison.Ordinal);
        Assert.Equal(
            ["pursue", "stop"],
            (RecordDefinitions.Distill.Step("gate")?.Transitions ?? []).Select(t => t.Value.GetString()));
    }

    [Fact]
    public void The_distill_agent_is_confined_holds_no_shell_web_or_edit_tool_and_names_the_fix_agents_model_and_effort()
    {
        AgentDefinition agent = RecordDefinitions.DistillAgent;

        agent.Validate();
        Assert.True(agent.Confined);
        Assert.All([ToolCatalog.Shell, ToolCatalog.Web, ToolCatalog.Edit], tool => Assert.False(agent.HoldsTool(tool), tool));
        Assert.Equal(SoftwareAgents.Fix.Model, agent.Model);
        Assert.Equal("distill", agent.AnswerSchema);
    }

    [Fact]
    public void The_persona_says_no_lesson_is_a_normal_answer_and_the_provenance_names_the_task_and_the_build_flow_run_by_id()
    {
        AgentPersona persona = RecordDefinitions.DistillAgent.Persona;

        Assert.Contains("Proposing no lesson is a normal answer", persona.Rules, StringComparison.Ordinal);
        Assert.Contains("The provenance names the task and the build flow run by their full ids", persona.Rules, StringComparison.Ordinal);
        Assert.Contains("at most five entries", persona.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void The_answer_schema_expresses_its_two_shapes_with_one_of_and_not_if_then()
    {
        using JsonDocument document = JsonDocument.Parse(Schema.Document);
        JsonElement root = document.RootElement;

        Assert.Equal(["propose", "none"], Schema.Verdicts);
        Assert.Equal(2, root.GetProperty("oneOf").GetArrayLength());
        Assert.False(root.TryGetProperty("if", out _));
        Assert.False(root.TryGetProperty("then", out _));
        Assert.DoesNotContain("\"if\"", Schema.Document, StringComparison.Ordinal);
        Assert.DoesNotContain("\"then\"", Schema.Document, StringComparison.Ordinal);
    }

    [Fact]
    public void The_answer_schema_accepts_a_propose_with_one_to_five_lessons_or_a_none_with_a_summary_and_no_list()
    {
        Assert.True(Accepts(Propose(1)));
        Assert.True(Accepts(Propose(5)));
        Assert.True(Accepts("""{"verdict":"none","summary":"The build went as planned."}"""));

        // a none answer carrying a list, or a propose answer with none, is refused
        Assert.False(Accepts($$"""{"verdict":"none","summary":"Nothing.","parcels":[{{Entry("A lesson")}}]}"""));
        Assert.False(Accepts("""{"verdict":"propose","summary":"Two lessons, described here."}"""));

        // a none answer needs its summary
        Assert.False(Accepts("""{"verdict":"none"}"""));
        Assert.False(Accepts("""{"verdict":"none","summary":" "}"""));

        // the list holds one to five entries, each a lesson with its lesson and provenance and nothing else
        Assert.False(Accepts("""{"verdict":"propose","parcels":[]}"""));
        Assert.False(Accepts(Propose(6)));
        Assert.False(Accepts("""{"verdict":"propose","parcels":[{"type":"task","title":"x","fields":{"lesson":{"text":"a"},"provenance":{"text":"b"}}}]}"""));
        Assert.False(Accepts("""{"verdict":"propose","parcels":[{"type":"lesson","title":"x","fields":{"lesson":{"text":"a"}}}]}"""));
        Assert.False(Accepts("""{"verdict":"propose","parcels":[{"type":"lesson","fields":{"lesson":{"text":"a"},"provenance":{"text":"b"}}}]}"""));
        Assert.False(Accepts($$"""{"verdict":"propose","parcels":[{{Entry("x", ""","original-id":{"text":"c"}""")}}]}"""));
        Assert.False(Accepts("""{"verdict":"propose","parcels":[{"type":"lesson","title":"x","fields":{"lesson":{"text":"a"},"provenance":{"text":"b"}},"blockedBy":[1]}]}"""));

        // no other verdict and no other member
        Assert.False(Accepts("""{"verdict":"derive","summary":"x"}"""));
        Assert.False(Accepts("""{"verdict":"none","summary":"x","note":"y"}"""));
    }

    [Fact]
    public void An_entry_the_schema_accepts_is_one_the_derive_step_reads_as_a_lesson_with_its_field_values()
    {
        using JsonDocument answer = JsonDocument.Parse(Propose(1));
        JsonElement entry = answer.RootElement.GetProperty("parcels")[0];

        Assert.Equal(["type", "title", DeriveParcelsSystemStep.FieldsMember], entry.EnumerateObject().Select(m => m.Name));
        Assert.Equal(
            ["lesson", "provenance"],
            entry.GetProperty(DeriveParcelsSystemStep.FieldsMember).EnumerateObject().Select(m => m.Name));
        Assert.All(
            entry.GetProperty(DeriveParcelsSystemStep.FieldsMember).EnumerateObject().Select(m => m.Name),
            field => Assert.Equal(FieldKinds.Text, RecordDefinitions.Lesson.Fields.Single(f => f.Name == field).Kind));
    }

    [Fact]
    public void The_trigger_creates_a_distillation_titled_as_the_task_and_starts_the_distill_flow_under_an_hourly_cap_of_four()
    {
        TriggerDefinition trigger = RecordDefinitions.DistillOnBuildEnd;

        trigger.Validate();
        Assert.Equal(TriggerEvent.FlowRunEndedKind, trigger.EventKind);
        Assert.Equal(4, trigger.HourlyCap);
        CreateParcelTarget create = trigger.Target.CreateParcel ?? throw new InvalidOperationException("The trigger creates no parcel.");
        Assert.Equal(("distillation", TriggerEvent.TitleField, "distill"), (create.ParcelType, create.TitleField, create.Flow));
        Assert.Null(trigger.Target.EventParcel);
    }

    [Fact]
    public void The_trigger_matches_the_end_of_a_build_flow_run_on_a_task_and_no_other_end()
    {
        Trigger matcher = Trigger.ForDefinition(RecordDefinitions.DistillOnBuildEnd);
        Guid flowRun = Guid.CreateVersion7();

        Assert.True(matcher.Matches(TriggerEvent.FlowRunEnded(flowRun, "build", "pr-opened", "task", "Write the parser")));
        // the flow's name and the type both compare without regard to case
        Assert.True(matcher.Matches(TriggerEvent.FlowRunEnded(flowRun, "Build", "pr-opened", "task", "Write the parser")));
        Assert.False(matcher.Matches(TriggerEvent.FlowRunEnded(flowRun, "merge", "merged", "task", "Write the parser")));
        Assert.False(matcher.Matches(TriggerEvent.FlowRunEnded(flowRun, "refine", "ready", "task", "Write the parser")));
        Assert.True(matcher.Matches(TriggerEvent.FlowRunEnded(flowRun, "build", "pr-opened", "Task", "Write the parser")));
        Assert.False(matcher.Matches(TriggerEvent.FlowRunEnded(flowRun, "build", "pr-opened", "idea", "Write the parser")));
        Assert.False(matcher.Matches(TriggerEvent.FlowRunEnded(flowRun, "distill", "lessons-derived", "distillation", "Write the parser")));
        Assert.False(matcher.Matches(TriggerEvent.Attention("build", "review", "task", "Write the parser")));
    }

    [Fact]
    public void The_readme_gives_the_triggers_hourly_cap_and_the_flows_budget_and_spawn_cap_as_they_are_shipped()
    {
        string readme = File.ReadAllText(Path.Combine(RecordDefinitions.ProjectPath, "README.md"));
        Flow distill = RecordDefinitions.Distill;

        Assert.Contains($"at most {RecordDefinitions.DistillOnBuildEnd.HourlyCap} distillations an hour in a project", readme, StringComparison.Ordinal);
        Assert.Contains($"caps each flow run at {distill.Budget:0.##} US dollars and {distill.SpawnCap} agent spawns", readme, StringComparison.Ordinal);
        Assert.Contains("distilled again", readme, StringComparison.Ordinal);
        Assert.Contains("Switching the module off for the project stops it", readme, StringComparison.Ordinal);
    }
}
