using System.Text.Json;
using Coanda.Cli;
using Coanda.Core.Flows;
using Coanda.Core.Registry;
using Coanda.Core.Types;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Executors;
using Coanda.Daemon.Parcels;
using Coanda.Daemon.SystemSteps;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Daemon.FlowRuns;

/// <summary>
/// A person's or a teammate's review joins a group step's result as flow content, with no human step kind and no
/// non-agent member: a wait-for-human step after the group, whose answer a later step reads beside each member's, or
/// parcels derived before the group and waited on after it, whose resolutions a later step reads beside the group's
/// joined result.
/// </summary>
public sealed class GroupReviewContentFlowRunTests
{
    private const string Project = "alpha";
    private const string Adversarial = "adversarial-review";
    private const string Conformance = "conformance-review";
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>The type the flows run on, which may derive <see cref="Review"/>.</summary>
    private static readonly ParcelType Source = SoftwareTypes.UnownedTask with { Name = "source", FlowBindings = [], Derives = ["review"] };

    /// <summary>The type a teammate's review is derived as, bound to no flow, so nothing starts on a derived parcel.</summary>
    private static readonly ParcelType Review = SoftwareTypes.UnownedTask with { Name = "review", FlowBindings = [] };

    private static FlowTransition On(string field, string value, string target, string? outcome = null) =>
        new() { Field = field, Value = FlowValue.Of(value), VisitCap = 1, Target = target, Outcome = outcome };

    private static FlowStep Member(string name, string agent) => new() { Name = name, Agent = agent, AnswerSchema = "review" };

    /// <summary>The two shipped reviewers as a group joined on their verdict, going on to <paramref name="next"/> however they settle.</summary>
    private static FlowStep[] Reviews(string next) =>
    [
        new FlowStep
        {
            Name = "reviews",
            Members = [Adversarial, Conformance],
            Join = "verdict",
            Transitions = [On("settled", "alike", next), On("settled", "mixed", next)],
        },
        Member(Adversarial, "reviewer-adversarial"),
        Member(Conformance, "reviewer-conformance"),
    ];

    private static FlowStep Fix(params FlowSource[] sources) => new()
    {
        Name = "fix",
        Agent = "fix",
        AnswerSchema = "fix",
        Sources = sources,
        Transitions = [On("verdict", "done", Flow.End, outcome: "fixed")],
    };

    /// <summary>
    /// The group's reviews, then a person's review at a wait-for-human step that routes on its answer, then a fix that
    /// reads each member and the person.
    /// </summary>
    private static readonly Flow PersonAfter = new()
    {
        Name = "person-after",
        Accepts = [Source.Name],
        Outcome = "reviewed",
        Budget = 10m,
        SpawnCap = 3,
        Steps =
        [
            .. Reviews("person"),
            new FlowStep
            {
                Name = "person",
                SystemStep = CoreSystemSteps.WaitForHuman,
                Arguments = new Dictionary<string, JsonElement> { ["lever"] = FlowValue.Of("Review the change beside the group's reviews.") },
                Transitions = [On(WaitForHumanAnswer.Field, "fix", "fix"), On(WaitForHumanAnswer.Field, "accept", Flow.End)],
            },
            Fix(new FlowSource { Step = Adversarial }, new FlowSource { Step = Conformance }, new FlowSource { Step = "person" }),
        ],
    };

    /// <summary>
    /// A plan whose answer lists a teammate's review to derive, the derive, the group's reviews, a wait for the derived
    /// review, then a fix that reads the group and the wait.
    /// </summary>
    private static readonly Flow TeammateAround = new()
    {
        Name = "teammate-around",
        Accepts = [Source.Name],
        Outcome = "reviewed",
        Budget = 10m,
        SpawnCap = 4,
        Steps =
        [
            new FlowStep { Name = "plan", Agent = "build", AnswerSchema = "build", Transitions = [On("verdict", "done", "derive")] },
            new FlowStep
            {
                Name = "derive",
                SystemStep = CoreSystemSteps.DeriveParcels,
                Arguments = new Dictionary<string, JsonElement> { [DeriveParcelsSystemStep.FromArgument] = FlowValue.Of("plan") },
                Transitions = [On("verdict", "done", "reviews")],
            },
            .. Reviews("wait"),
            new FlowStep
            {
                Name = "wait",
                SystemStep = CoreSystemSteps.WaitForDerivedParcels,
                Transitions = [On("verdict", "done", "fix")],
            },
            Fix(new FlowSource { Step = "reviews" }, new FlowSource { Step = "wait" }),
        ],
    };

    [Fact]
    public async Task A_persons_answer_at_a_wait_after_the_group_routes_to_a_fix_that_reads_each_members_answer_and_the_persons()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["reviewer-adversarial"] = [Scripts.Answer("clean", 1)],
            ["reviewer-conformance"] = [Scripts.Answer("not-clean", 2)],
            ["fix"] = [Scripts.Answer("done", 3)],
        });
        await using RunningDaemon daemon = await StartAsync(temp, executor);
        using var client = new DaemonClient(temp.Home);
        Guid flowRunId = await StartedAsync(daemon, client, PersonAfter);

        FlowRunView waiting = await PausedIdleAtAsync(client, flowRunId, "person");
        Assert.Equal(["reviews", Adversarial, Conformance, "person"], waiting.Steps.Select(s => s.Step));
        Assert.Equal("mixed", waiting.Steps[0].Result?.GetProperty("settled").GetString());
        Assert.DoesNotContain(executor.Spawns, s => s.Agent == "fix");

        await FlowRunDriver.ResumeAsync(client, Project, flowRunId, null, "fix");
        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");

        Assert.Equal("fixed", ended.Outcome);
        Assert.Equal(["reviews", Adversarial, Conformance, "person", "fix"], ended.Steps.Select(s => s.Step));
        Assert.Equal("fix", ended.Steps[3].Result?.GetProperty(WaitForHumanAnswer.Field).GetString());

        string fix = Assert.Single(executor.Spawns, s => s.Agent == "fix").Context;
        string[] lines = fix.Split('\n');
        AssertSourceLine(lines, Adversarial, "\"verdict\":\"clean\"", "\"summary\":\"answer 1\"");
        AssertSourceLine(lines, Conformance, "\"verdict\":\"not-clean\"", "\"summary\":\"answer 2\"");
        AssertSourceLine(lines, "person", $"\"{WaitForHumanAnswer.Field}\":\"fix\"");

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_teammates_review_derived_before_the_group_and_waited_on_after_it_reaches_the_fix_beside_the_groups_joined_result()
    {
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["build"] = [new ScriptEntry(Plan("A teammate's review", "A second teammate's review"), "/transcripts/1.jsonl", Scripts.Usage(1))],
            ["reviewer-adversarial"] = [Scripts.Answer("clean", 2)],
            ["reviewer-conformance"] = [Scripts.Answer("clean", 3)],
            ["fix"] = [Scripts.Answer("done", 4)],
        });
        await using RunningDaemon daemon = await StartAsync(temp, executor);
        using var client = new DaemonClient(temp.Home);
        Guid flowRunId = await StartedAsync(daemon, client, TeammateAround);

        FlowRunView waiting = await PausedIdleAtAsync(client, flowRunId, "wait");
        Assert.Equal(["plan", "derive", "reviews", Adversarial, Conformance, "wait"], waiting.Steps.Select(s => s.Step));
        // the group's join is recorded before the wait pauses, and the wait holds the flow run while both reviews are open
        JsonElement joined = waiting.Steps[2].Result ?? throw new InvalidOperationException("The group recorded no result.");
        Assert.Equal("alike", joined.GetProperty("settled").GetString());
        Assert.Contains("2 are still open", waiting.PauseReason, StringComparison.Ordinal);
        Assert.DoesNotContain(executor.Spawns, s => s.Agent == "fix");
        IReadOnlyList<Guid> reviews = ParcelIdsOf(waiting.Steps[1].Result);
        Assert.Equal(2, reviews.Count);

        ParcelService parcels = daemon.Services.GetRequiredService<ParcelService>();
        await parcels.CloseAsync(Principal.LocalOwner, Project, reviews[0], "completed", "Looks right.", None);
        FlowRunView stillWaiting = await PausedIdleAtAsync(client, flowRunId, "wait");
        Assert.Equal(waiting.Steps.Count, stillWaiting.Steps.Count);
        Assert.DoesNotContain(executor.Spawns, s => s.Agent == "fix");

        await parcels.CloseAsync(Principal.LocalOwner, Project, reviews[1], "abandoned", "Not needed.", None);
        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");

        Assert.Equal("fixed", ended.Outcome);
        Assert.Equal(["plan", "derive", "reviews", Adversarial, Conformance, "wait", "fix"], ended.Steps.Select(s => s.Step));

        string fix = Assert.Single(executor.Spawns, s => s.Agent == "fix").Context;
        string[] lines = fix.Split('\n');
        AssertSourceLine(lines, "reviews", "\"settled\":\"alike\"", "\"verdict\":\"clean\"");
        AssertSourceLine(
            lines,
            "wait",
            $"\"id\":\"{reviews[0]}\"",
            "\"resolution\":\"completed\"",
            $"\"id\":\"{reviews[1]}\"",
            "\"resolution\":\"abandoned\"");

        await daemon.StopAsync(None);
    }

    /// <summary>An answer of the shipped build schema that lists one derived review per title.</summary>
    private static string Plan(params string[] titles) =>
        $$"""{"verdict":"done","summary":"plan","parcels":[{{string.Join(",", titles.Select(t => $$"""{"type":"review","title":"{{t}}"}"""))}}]}""";

    /// <summary>Asserts the context holds one source line for <paramref name="step"/> and that it carries every one of <paramref name="fragments"/>.</summary>
    private static void AssertSourceLine(string[] lines, string step, params string[] fragments)
    {
        string line = Assert.Single(lines, l => l.StartsWith($"{ContextAssembler.SourceLabel} `{step}`:", StringComparison.Ordinal));
        Assert.DoesNotContain(ContextAssembler.NotRun, line, StringComparison.Ordinal);
        Assert.All(fragments, fragment => Assert.Contains(fragment, line, StringComparison.Ordinal));
    }

    private static IReadOnlyList<Guid> ParcelIdsOf(JsonElement? result) =>
        [.. (result ?? throw new InvalidOperationException("The derive step recorded no result."))
            .GetProperty(DeriveParcelsSystemStep.ParcelIdsMember).EnumerateArray().Select(id => Guid.Parse(id.GetString() ?? string.Empty))];

    /// <summary>
    /// Waits until the flow run is paused at <paramref name="step"/> and no worker is still advancing it, so a resume or
    /// a close that follows cannot meet a pass still in flight.
    /// </summary>
    private static async Task<FlowRunView> PausedIdleAtAsync(DaemonClient client, Guid flowRunId, string step)
    {
        FlowRunView? read = null;
        await FlowRunDriver.UntilAsync(
            async () => (read = await FlowRunDriver.ShowAsync(client, Project, flowRunId)) is { Status: "paused", Working: false } shown
                && shown.CurrentStep == step,
            $"the flow run is paused at '{step}' and its worker has finished");
        return read ?? throw new InvalidOperationException("No flow run.");
    }

    private static async Task<RunningDaemon> StartAsync(TemporaryHome temp, IAgentExecutor executor)
    {
        RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await Publishing.TypeAsync(daemon, Project, Review);
        await Publishing.TypeAsync(daemon, Project, Source);
        return daemon;
    }

    private static async Task<Guid> StartedAsync(RunningDaemon daemon, DaemonClient client, Flow flow)
    {
        await Publishing.FlowAsync(daemon, Project, flow);
        ParcelView source = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, Source.Name, "Review a change", null), None);
        return (await FlowRunDriver.StartAsync(client, Project, source.Id, flow.Name)).Id;
    }
}
