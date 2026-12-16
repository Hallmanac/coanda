using System.Text.Json;
using Coanda.Cli;
using Coanda.Cli.Commands;
using Coanda.Core.Definitions;
using Coanda.Core.FlowRuns.Events;
using Coanda.Core.Flows;
using Coanda.Core.Parcels;
using Coanda.Core.Registry;
using Coanda.Core.Triggers;
using Coanda.Tests.Core;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Executors;
using Coanda.Daemon.Parcels;
using Coanda.Daemon.SystemSteps;
using Fisher;
using JasperFx.Events;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Daemon.FlowRuns;

/// <summary>
/// The shipped discovery flow on the scripted executor, for an idea created on this build and moved into its
/// discovery stage: a <c>derive</c> answer listing tasks pauses the flow run at its gate, where an answer of
/// <c>pursue</c> ends it with the outcome <c>parcels-derived</c> and one task parcel per entry, each derived
/// from the idea by that flow run, and closes the idea as split, and an answer of <c>stop</c> ends it with the
/// outcome <c>stopped</c> and none, and closes the idea as concluded; a list the derive-parcels step refuses once
/// pursued, a <c>derive</c> answer with no list among them, goes back to the discover step with the reason it was
/// refused, and a <c>carry-forward</c> answer ends the flow run with the outcome <c>carried-forward</c>, no gate,
/// and no parcel, and leaves the idea open.
/// </summary>
public sealed class DiscoveryFlowRunTests
{
    private const string Project = "alpha";
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>An executor whose discovery agent answers each of <paramref name="answers"/> in turn, one per session.</summary>
    private static ScriptedExecutor Discovering(params string[] answers) => new(new Dictionary<string, IReadOnlyList<ScriptEntry>>
    {
        ["discovery"] = [.. answers.Select((answer, index) => new ScriptEntry(answer, $"/transcripts/{index + 1}.jsonl", Scripts.Usage(1)))],
    });

    /// <summary>Starts a daemon whose discovery agent answers <paramref name="answer"/>, and moves a new idea into discovery.</summary>
    private static Task<(RunningDaemon Daemon, DaemonClient Client, Parcel Idea, Guid FlowRunId)> DiscoveringAsync(TemporaryHome temp, string answer) =>
        DiscoveringAsync(temp, Discovering(answer));

    /// <summary>Starts a daemon on <paramref name="executor"/>, and moves a new idea into discovery.</summary>
    private static async Task<(RunningDaemon Daemon, DaemonClient Client, Parcel Idea, Guid FlowRunId)> DiscoveringAsync(TemporaryHome temp, ScriptedExecutor executor)
    {
        RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        var client = new DaemonClient(temp.Home);
        ParcelView idea = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "idea", "Split the work", null), None);
        await client.PostAsync<ParcelView>("/parcels/move", new ParcelMoveRequest(Project, idea.Id, "discovery"), None);
        FlowRunView flowRun = await FlowRunDriver.BoundAsync(client, Project, idea.Id);
        Assert.Equal(("discovery", SoftwareFlows.Discovery.Hash), (flowRun.FlowName, flowRun.FlowHash));

        Parcel created = await daemon.Services.GetRequiredService<ParcelService>().ShowAsync(Principal.LocalOwner, Project, idea.Id, None)
            ?? throw new InvalidOperationException("No idea.");
        // created under the idea type this build ships, which may derive tasks
        Assert.Equal(SoftwareTypes.Idea.Hash, created.TypeHash);
        return (daemon, client, created, flowRun.Id);
    }

    private const string TwoTasks =
        """
        {"verdict":"derive","summary":"Two bounded tasks.","parcels":[
        {"type":"task","title":"Write the parser","fields":{"objective":{"text":"The parser reads every form the grammar names."},"criteria":{"items":["A test parses each form.","A malformed form is refused with its position."]},"non-goals":{"items":["No pretty printer."]}}},
        {"type":"task","title":"Wire the parser in","fields":{"objective":{"text":"The command reads its input through the parser."},"criteria":{"items":["The command refuses what the parser refuses."]},"non-goals":{"items":["No new command.","No change to the grammar."]}}}]}
        """;

    /// <summary>The objective, criteria, and non-goals each entry of <see cref="TwoTasks"/> carries, in its order.</summary>
    private static readonly (string Objective, string[] Criteria, string[] NonGoals)[] TwoTasksFields =
    [
        ("The parser reads every form the grammar names.", ["A test parses each form.", "A malformed form is refused with its position."], ["No pretty printer."]),
        ("The command reads its input through the parser.", ["The command refuses what the parser refuses."], ["No new command.", "No change to the grammar."]),
    ];

    /// <summary>
    /// Waits for the flow run to pause at the gate, and holds it to the gate's lever on the loopback view and in
    /// what <c>coa flow-run show</c> prints, with no parcel but the idea created yet.
    /// </summary>
    private static async Task AtGateAsync(RunningDaemon daemon, DaemonClient client, Parcel idea, Guid flowRunId)
    {
        FlowRunView paused = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "paused");

        Assert.Equal("gate", paused.CurrentStep);
        Assert.Equal(["checkout", "discover", "gate"], paused.Steps.Select(s => s.Step));
        Assert.Equal("Step 'gate' waits for a person.", paused.PauseReason);
        Assert.Equal(SoftwareFlows.DiscoveryGateLever, paused.Lever);
        IReadOnlyList<string> shown = FlowRunRendering.Show(paused);
        Assert.Contains($"{"Lever",-8}{SoftwareFlows.DiscoveryGateLever}", shown);
        Assert.Contains(shown, line => line.Contains("verdict=derive", StringComparison.Ordinal) && line.Contains("summary=Two bounded tasks.", StringComparison.Ordinal));
        // the tasks a pursue would derive, which the lever sends the person to read here first
        int discover = shown.ToList().FindIndex(line => line.StartsWith("  discover  ", StringComparison.Ordinal));
        Assert.Equal(
            [
                "    parcels[1]  type=task  title=Write the parser",
                "      fields.objective.text=The parser reads every form the grammar names.",
                "      fields.criteria.items[1]=A test parses each form.",
                "      fields.criteria.items[2]=A malformed form is refused with its position.",
                "      fields.non-goals.items[1]=No pretty printer.",
                "    parcels[2]  type=task  title=Wire the parser in",
                "      fields.objective.text=The command reads its input through the parser.",
                "      fields.criteria.items[1]=The command refuses what the parser refuses.",
                "      fields.non-goals.items[1]=No new command.",
                "      fields.non-goals.items[2]=No change to the grammar.",
            ],
            shown.Skip(discover + 1).Take(10));

        Parcel only = Assert.Single(CourierParcels.Without(await daemon.Services.GetRequiredService<ParcelService>().ListAsync(Principal.LocalOwner, Project, None)));
        Assert.Equal(idea.Id, only.Id);
    }

    /// <summary>
    /// Runs a discovery flow run to its gate on a daemon of its own, answers it <paramref name="answer"/>, and
    /// returns the ended flow run's view and the idea it ran for.
    /// </summary>
    private static async Task<(FlowRunView Ended, Parcel Idea)> EndedAtGateAsync(string answer)
    {
        using var temp = new TemporaryHome();
        (RunningDaemon daemon, DaemonClient client, Parcel idea, Guid flowRunId) = await DiscoveringAsync(temp, TwoTasks);
        await using (daemon)
        using (client)
        {
            await AtGateAsync(daemon, client, idea, flowRunId);
            await FlowRunDriver.ResumeAsync(client, Project, flowRunId, null, answer);
            FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");
            await daemon.StopAsync(None);
            return (ended, idea);
        }
    }

    /// <summary>The flow-run-ended event the trigger loop builds for <paramref name="ended"/>, from the outcome it recorded.</summary>
    private static TriggerEvent EndedEvent(FlowRunView ended, Parcel idea) => TriggerEvent.FlowRunEnded(
        ended.Id,
        ended.FlowName,
        ended.Outcome ?? throw new InvalidOperationException("The ended flow run recorded no outcome."),
        idea.TypeName,
        idea.Title);

    /// <summary>The resolution <paramref name="idea"/> holds in the node's record now, or null while it is open.</summary>
    private static async Task<string?> ResolutionOfAsync(RunningDaemon daemon, Parcel idea)
    {
        Parcel read = await daemon.Services.GetRequiredService<ParcelService>().ShowAsync(Principal.LocalOwner, Project, idea.Id, None)
            ?? throw new InvalidOperationException("The idea is gone.");
        return read.Resolution;
    }

    private static void AssertAnswered(FlowRunStepView gate, string answer)
    {
        Assert.Equal("gate", gate.Step);
        JsonElement result = gate.Result ?? throw new InvalidOperationException("The gate recorded no result.");
        Assert.Equal(answer, result.GetProperty(WaitForHumanAnswer.Field).GetString());
    }

    [Fact]
    public async Task The_discover_step_launches_the_confined_discovery_agent_this_build_ships_and_a_derive_answer_brings_the_flow_run_to_its_gate()
    {
        using var temp = new TemporaryHome();
        (RunningDaemon daemon, DaemonClient client, Parcel idea, Guid flowRunId) = await DiscoveringAsync(temp, TwoTasks);
        await using (daemon)
        using (client)
        {
            await AtGateAsync(daemon, client, idea, flowRunId);

            await using (IQuerySession session = daemon.Services.GetRequiredService<IDocumentStore>().QuerySession(Project))
            {
                IReadOnlyList<IEvent> stream = await session.Events.FetchStreamAsync(flowRunId, token: None);
                AgentStepSpawned spawned = Assert.Single(stream.Select(e => e.Data).OfType<AgentStepSpawned>());
                Assert.Equal(("discover", "discovery"), (spawned.Step, spawned.Agent));
                Assert.Equal(ShippedDefinitionHashes.Of(DefinitionKind.Agent, "discovery"), spawned.AgentHash);
                Assert.Equal(SoftwareAgents.Discovery.Hash, spawned.AgentHash);
            }

            await daemon.StopAsync(None);
        }
    }

    [Fact]
    public async Task A_derive_answer_listing_two_tasks_waits_at_the_gate_and_an_answer_of_pursue_ends_the_flow_run_with_parcels_derived_two_task_parcels_derived_from_the_idea_and_the_idea_closed_as_split()
    {
        using var temp = new TemporaryHome();
        (RunningDaemon daemon, DaemonClient client, Parcel idea, Guid flowRunId) = await DiscoveringAsync(temp, TwoTasks);
        await using (daemon)
        using (client)
        {
            await AtGateAsync(daemon, client, idea, flowRunId);

            await FlowRunDriver.ResumeAsync(client, Project, flowRunId, null, "pursue");
            FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");

            Assert.Equal("parcels-derived", ended.Outcome);
            Assert.Equal("split", await ResolutionOfAsync(daemon, idea));
            Assert.Equal(["checkout", "discover", "gate", "derive-parcels"], ended.Steps.Select(s => s.Step));
            AssertAnswered(ended.Steps[2], "pursue");
            JsonElement result = ended.Steps[^1].Result ?? throw new InvalidOperationException("The derive-parcels step recorded no result.");
            Assert.Equal(SystemStepAnswer.DoneVerdict, result.GetProperty(SystemStepAnswer.Verdict).GetString());
            List<Guid> ids = [.. result.GetProperty(DeriveParcelsSystemStep.ParcelIdsMember).EnumerateArray().Select(id => Guid.Parse(id.GetString() ?? string.Empty))];

            ParcelService parcels = daemon.Services.GetRequiredService<ParcelService>();
            List<Parcel> tasks = [.. CourierParcels.Without(await parcels.ListAsync(Principal.LocalOwner, Project, None)).Where(p => p.Id != idea.Id)];
            Assert.Equal(2, tasks.Count);
            Assert.Equal(ids.Order(), tasks.Select(p => p.Id).Order());

            List<Parcel> listed = [.. ids.Select(id => tasks.Single(p => p.Id == id))];
            Assert.Equal(["Write the parser", "Wire the parser in"], listed.Select(p => p.Title));
            Assert.All(listed, task =>
            {
                // created under the task type the test daemon hosts, the shipped one without its refine binding
                Assert.Equal((SoftwareTypes.Task.Name, PreviousTypes.TaskBeforeRefineBinding.Hash, SoftwareTypes.Task.EntryStages[0]), (task.TypeName, task.TypeHash, task.Stage));
                ParcelRelation relation = Assert.Single(task.Relations);
                Assert.Equal((RelationKinds.DerivedFrom, idea.Id, (Guid?)flowRunId), (relation.Kind, relation.RelatedParcelId, relation.FlowRunId));
            });

            // each holds the objective, criteria, and non-goals its entry carried, and nothing else
            foreach ((Parcel task, (string objective, string[] criteria, string[] nonGoals)) in listed.Zip(TwoTasksFields))
            {
                Assert.Equal(["criteria", "non-goals", "objective"], task.Fields.Keys.Order(StringComparer.Ordinal));
                Assert.Equal(objective, task.ValueOf("objective")?.Text);
                Assert.Equal(criteria, task.ValueOf("criteria")?.Items);
                Assert.Equal(nonGoals, task.ValueOf("non-goals")?.Items);
            }

            // so a person moves either out of refine with no field set first, through the required-fields gate
            foreach (Parcel task in listed)
            {
                ParcelView moved = await client.PostAsync<ParcelView>("/parcels/move", new ParcelMoveRequest(Project, task.Id, "build"), None);
                Assert.Equal("build", moved.Stage);
            }

            await daemon.StopAsync(None);
        }
    }

    [Fact]
    public async Task A_derive_answer_listing_two_tasks_waits_at_the_gate_and_an_answer_of_stop_ends_the_flow_run_with_stopped_nothing_derived_and_the_idea_closed_as_concluded()
    {
        using var temp = new TemporaryHome();
        (RunningDaemon daemon, DaemonClient client, Parcel idea, Guid flowRunId) = await DiscoveringAsync(temp, TwoTasks);
        await using (daemon)
        using (client)
        {
            await AtGateAsync(daemon, client, idea, flowRunId);

            await FlowRunDriver.ResumeAsync(client, Project, flowRunId, null, "stop");
            FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");

            Assert.Equal("stopped", ended.Outcome);
            Assert.Equal("concluded", await ResolutionOfAsync(daemon, idea));
            Assert.Contains($"{"Outcome",-8}stopped", FlowRunRendering.Show(ended));
            Assert.Equal(["checkout", "discover", "gate"], ended.Steps.Select(s => s.Step));
            AssertAnswered(ended.Steps[2], "stop");
            Parcel only = Assert.Single(CourierParcels.Without(await daemon.Services.GetRequiredService<ParcelService>().ListAsync(Principal.LocalOwner, Project, None)));
            Assert.Equal(idea.Id, only.Id);

            await daemon.StopAsync(None);
        }
    }

    /// <summary>The entry of a derive answer for a task titled <paramref name="title"/>, with <paramref name="more"/> after its fields.</summary>
    private static string TaskEntry(string title, string more = "") =>
        $$"""{"type":"task","title":"{{title}}","fields":{{EntryFields}}{{more}}}""";

    /// <summary>The <c>fields</c> object each entry <see cref="TaskEntry"/> writes carries.</summary>
    private const string EntryFields = """{"objective":{"text":"One outcome."},"criteria":{"items":["Checkable."]},"non-goals":{"items":["Not this."]}}""";

    /// <summary>A derive answer listing <paramref name="entries"/>.</summary>
    private static string DeriveOf(params string[] entries) =>
        $$"""{"verdict":"derive","summary":"Bounded tasks.","parcels":[{{string.Join(",", entries)}}]}""";

    /// <summary>The parcels <paramref name="parcel"/> records a blocked-by relation to, in the order recorded.</summary>
    private static Guid[] BlockersOf(Parcel parcel) =>
        [.. parcel.Relations.Where(r => r.Kind == RelationKinds.BlockedBy).Select(r => r.RelatedParcelId)];

    /// <summary>The ids of the parcels a derive-parcels step's <paramref name="result"/> names, in the order of its list.</summary>
    private static List<Guid> DerivedIds(JsonElement? result) =>
        [.. (result ?? throw new InvalidOperationException("The derive-parcels step recorded no result."))
            .GetProperty(DeriveParcelsSystemStep.ParcelIdsMember).EnumerateArray().Select(id => Guid.Parse(id.GetString() ?? string.Empty))];

    /// <summary>Waits for the flow run to pause at its gate after <paramref name="visits"/> step visits in all.</summary>
    private static async Task<FlowRunView> AtGateAfterAsync(DaemonClient client, Guid flowRunId, int visits)
    {
        FlowRunView? paused = null;
        await FlowRunDriver.UntilAsync(
            async () =>
            {
                paused = await FlowRunDriver.ShowAsync(client, Project, flowRunId);
                return paused is { Status: "paused", CurrentStep: "gate" } && paused.Steps.Count == visits;
            },
            $"the flow run pauses at its gate after {visits} visits");
        return paused ?? throw new InvalidOperationException("No flow run.");
    }

    /// <summary>The line the discover step's context carries for its source on the derive-parcels step when that step has not run.</summary>
    private static readonly string DeriveNotRun = $"{ContextAssembler.SourceLabel} `derive-parcels`: {ContextAssembler.NotRun}";

    [Fact]
    public async Task A_derive_answer_whose_entries_name_earlier_entries_in_blocked_by_once_pursued_derives_each_task_blocked_by_the_tasks_of_the_entries_it_names()
    {
        using var temp = new TemporaryHome();
        string answer = DeriveOf(
            TaskEntry("Lay the foundation"),
            TaskEntry("Raise the walls", ""","blockedBy":[1]"""),
            TaskEntry("Put the roof on", ""","blockedBy":[1,2]"""));
        (RunningDaemon daemon, DaemonClient client, Parcel idea, Guid flowRunId) = await DiscoveringAsync(temp, answer);
        await using (daemon)
        using (client)
        {
            await AtGateAfterAsync(client, flowRunId, 3);
            await FlowRunDriver.ResumeAsync(client, Project, flowRunId, null, "pursue");
            FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");

            Assert.Equal("parcels-derived", ended.Outcome);
            Assert.Equal(["checkout", "discover", "gate", "derive-parcels"], ended.Steps.Select(s => s.Step));
            List<Guid> ids = DerivedIds(ended.Steps[^1].Result);
            ParcelService parcels = daemon.Services.GetRequiredService<ParcelService>();
            List<Parcel> tasks = [.. CourierParcels.Without(await parcels.ListAsync(Principal.LocalOwner, Project, None)).Where(p => p.Id != idea.Id)];
            Assert.Equal(ids.Order(), tasks.Select(p => p.Id).Order());
            List<Parcel> listed = [.. ids.Select(id => tasks.Single(p => p.Id == id))];
            Assert.Equal(["Lay the foundation", "Raise the walls", "Put the roof on"], listed.Select(p => p.Title));
            Assert.All(listed, task =>
            {
                Assert.Equal(SoftwareTypes.Task.Name, task.TypeName);
                ParcelRelation derivedFrom = Assert.Single(task.Relations, r => r.Kind == RelationKinds.DerivedFrom);
                Assert.Equal((idea.Id, (Guid?)flowRunId), (derivedFrom.RelatedParcelId, derivedFrom.FlowRunId));
            });

            Assert.Empty(BlockersOf(listed[0]));
            Assert.Equal([ids[0]], BlockersOf(listed[1]));
            Assert.Equal([ids[0], ids[1]], BlockersOf(listed[2]));

            await daemon.StopAsync(None);
        }
    }

    [Fact]
    public async Task A_list_the_derive_step_refuses_goes_back_to_the_discover_step_with_the_reason_and_the_refused_list_and_a_corrected_list_once_pursued_derives_its_tasks()
    {
        using var temp = new TemporaryHome();
        string refused = DeriveOf(TaskEntry("Lay the foundation"), TaskEntry("Raise the walls", ""","blockedBy":[2]"""));
        string corrected = DeriveOf(TaskEntry("Lay the foundation"), TaskEntry("Raise the walls", ""","blockedBy":[1]"""));
        ScriptedExecutor executor = Discovering(refused, corrected);
        (RunningDaemon daemon, DaemonClient client, Parcel idea, Guid flowRunId) = await DiscoveringAsync(temp, executor);
        await using (daemon)
        using (client)
        {
            await AtGateAfterAsync(client, flowRunId, 3);
            // the first visit is told the derive step has not run on this flow run yet
            Assert.Contains(DeriveNotRun, Assert.Single(executor.Spawns).Context, StringComparison.Ordinal);

            await FlowRunDriver.ResumeAsync(client, Project, flowRunId, null, "pursue");
            FlowRunView again = await AtGateAfterAsync(client, flowRunId, 6);

            // the derive step answered failed rather than pausing, and the flow run went back to the discover step
            Assert.Equal(["checkout", "discover", "gate", "derive-parcels", "discover", "gate"], again.Steps.Select(s => s.Step));
            JsonElement result = again.Steps[3].Result ?? throw new InvalidOperationException("The derive-parcels step recorded no result.");
            Assert.Equal(SystemStepAnswer.FailedVerdict, result.GetProperty(SystemStepAnswer.Verdict).GetString());
            string reason = result.GetProperty("reason").GetString() ?? string.Empty;
            Assert.Equal(
                "Step 'derive-parcels' could not derive parcels: entry 2 of the answer of step 'discover' names 2 in its 'blockedBy', "
                + "which is not the position of an earlier entry; an entry is blocked only by entries listed before it, here 1 to 1.",
                reason);
            ParcelService parcels = daemon.Services.GetRequiredService<ParcelService>();
            Parcel only = Assert.Single(CourierParcels.Without(await parcels.ListAsync(Principal.LocalOwner, Project, None)));
            Assert.Equal(idea.Id, only.Id);

            // the second visit is given the reason and the list it refused
            Assert.Equal(2, executor.Spawns.Count);
            string context = executor.Spawns[1].Context;
            Assert.Contains(reason, context, StringComparison.Ordinal);
            Assert.Contains("Raise the walls", context, StringComparison.Ordinal);
            Assert.Contains("\"blockedBy\":[2]", context, StringComparison.Ordinal);
            Assert.DoesNotContain(DeriveNotRun, context, StringComparison.Ordinal);

            await FlowRunDriver.ResumeAsync(client, Project, flowRunId, null, "pursue");
            FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");

            Assert.Equal("parcels-derived", ended.Outcome);
            Assert.Equal("split", await ResolutionOfAsync(daemon, idea));
            Assert.Equal(["checkout", "discover", "gate", "derive-parcels", "discover", "gate", "derive-parcels"], ended.Steps.Select(s => s.Step));
            List<Guid> ids = DerivedIds(ended.Steps[^1].Result);
            List<Parcel> tasks = [.. CourierParcels.Without(await parcels.ListAsync(Principal.LocalOwner, Project, None)).Where(p => p.Id != idea.Id)];
            Assert.Equal(ids.Order(), tasks.Select(p => p.Id).Order());
            List<Parcel> listed = [.. ids.Select(id => tasks.Single(p => p.Id == id))];
            Assert.Equal(["Lay the foundation", "Raise the walls"], listed.Select(p => p.Title));
            Assert.Empty(BlockersOf(listed[0]));
            Assert.Equal([ids[0]], BlockersOf(listed[1]));

            await daemon.StopAsync(None);
        }
    }

    [Fact]
    public async Task A_derive_answer_with_no_parcels_list_passes_the_answer_schema_and_once_pursued_goes_back_to_the_discover_step_with_the_reason_creating_nothing()
    {
        using var temp = new TemporaryHome();
        ScriptedExecutor executor = Discovering(
            """{"verdict":"derive","summary":"Two tasks, described here."}""",
            """{"verdict":"carry-forward","summary":"The tasks are not settled yet."}""");
        (RunningDaemon daemon, DaemonClient client, Parcel idea, Guid flowRunId) = await DiscoveringAsync(temp, executor);
        await using (daemon)
        using (client)
        {
            FlowRunView atGate = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "paused");
            Assert.Equal("gate", atGate.CurrentStep);

            await FlowRunDriver.ResumeAsync(client, Project, flowRunId, null, "pursue");
            FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");

            // the derive step answered failed rather than pausing, and the flow run went back to the discover step
            Assert.Equal(["checkout", "discover", "gate", "derive-parcels", "discover"], ended.Steps.Select(s => s.Step));
            Assert.Equal("carried-forward", ended.Outcome);
            Assert.Null(await ResolutionOfAsync(daemon, idea));
            const string reason = "Step 'derive-parcels' could not derive parcels: the answer of step 'discover' has no 'parcels' array.";
            JsonElement result = ended.Steps[3].Result ?? throw new InvalidOperationException("The derive-parcels step recorded no result.");
            Assert.Equal(SystemStepAnswer.FailedVerdict, result.GetProperty(SystemStepAnswer.Verdict).GetString());
            Assert.Equal(reason, result.GetProperty("reason").GetString());
            Assert.Equal(2, executor.Spawns.Count);
            Assert.Contains(reason, executor.Spawns[1].Context, StringComparison.Ordinal);
            Parcel only = Assert.Single(CourierParcels.Without(await daemon.Services.GetRequiredService<ParcelService>().ListAsync(Principal.LocalOwner, Project, None)));
            Assert.Equal(idea.Id, only.Id);

            await daemon.StopAsync(None);
        }
    }

    [Fact]
    public async Task A_carry_forward_answer_ends_the_flow_run_with_carried_forward_without_visiting_derive_parcels_or_creating_a_parcel_and_leaves_the_idea_open()
    {
        using var temp = new TemporaryHome();
        (RunningDaemon daemon, DaemonClient client, Parcel idea, Guid flowRunId) = await DiscoveringAsync(
            temp, """{"verdict":"carry-forward","summary":"The storage shape is still unknown."}""");
        await using (daemon)
        using (client)
        {
            FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");

            Assert.Equal("carried-forward", ended.Outcome);
            Assert.Null(await ResolutionOfAsync(daemon, idea));
            Assert.Contains($"{"Outcome",-8}carried-forward", FlowRunRendering.Show(ended));
            Assert.Equal(["checkout", "discover"], ended.Steps.Select(s => s.Step));
            Parcel only = Assert.Single(CourierParcels.Without(await daemon.Services.GetRequiredService<ParcelService>().ListAsync(Principal.LocalOwner, Project, None)));
            Assert.Equal(idea.Id, only.Id);

            await daemon.StopAsync(None);
        }
    }

    [Fact]
    public async Task A_trigger_on_the_discovery_flows_end_filtered_on_stopped_matches_the_stopped_flow_runs_end_and_not_the_pursued_one()
    {
        TriggerDefinition onStop = SampleTriggers.EvaluateBuild with
        {
            Name = "on-discovery-stopped",
            Filters = SampleTriggers.Filters((TriggerEvent.FlowField, SoftwareFlows.Discovery.Name), (TriggerEvent.OutcomeField, "stopped")),
        };
        Trigger matcher = Trigger.ForDefinition(onStop);

        (FlowRunView stopped, Parcel stoppedIdea) = await EndedAtGateAsync("stop");
        (FlowRunView pursued, Parcel pursuedIdea) = await EndedAtGateAsync("pursue");

        Assert.True(matcher.Matches(EndedEvent(stopped, stoppedIdea)));
        Assert.False(matcher.Matches(EndedEvent(pursued, pursuedIdea)));
    }
}
