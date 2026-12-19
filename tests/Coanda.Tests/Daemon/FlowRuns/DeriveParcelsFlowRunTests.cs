using System.Text.Json;
using Coanda.Cli;
using Coanda.Cli.Commands;
using Coanda.Core.FlowRuns;
using Coanda.Core.Flows;
using Coanda.Core;
using Coanda.Core.Parcels;
using Coanda.Core.Parcels.Events;
using Coanda.Core.Registry;
using Coanda.Core.Types;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Executors;
using Coanda.Daemon.FlowRuns;
using Coanda.Daemon.Parcels;
using Coanda.Daemon.Projects;
using Coanda.Daemon.SystemSteps;
using Coanda.Daemon.Triggers;
using Fisher;
using JasperFx.Events;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Daemon.FlowRuns;

/// <summary>
/// The core's derive-parcels step in a flow run on the scripted executor: an agent step answers the parcels to
/// derive, the step creates them with a derived-from relation to the flow run's parcel and a blocked-by relation to
/// the parcel of each earlier entry its entry names, and performing the step again, for the same visit or as a new visit on a resume, creates none of them twice.
/// </summary>
public sealed class DeriveParcelsFlowRunTests
{
    private const string Project = "alpha";
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>The type the flow runs on, which may derive <see cref="Piece"/>.</summary>
    private static readonly ParcelType Source = SoftwareTypes.UnownedTask with { Name = "source", FlowBindings = [], Derives = ["piece"] };

    /// <summary>The type derived, bound to no flow, so nothing starts on a derived parcel.</summary>
    private static readonly ParcelType Piece = SoftwareTypes.UnownedTask with { Name = "piece", FlowBindings = [] };

    /// <summary>A type that may derive a type the project does not resolve as well as <see cref="Piece"/>.</summary>
    private static readonly ParcelType Haunted = Source with { Name = "haunted", Derives = ["piece", "ghost"] };

    /// <summary>A type that declares no type it may derive.</summary>
    private static readonly ParcelType Barren = Source with { Name = "barren", Derives = [] };

    private static readonly string PlanAnswer =
        """{"verdict":"done","summary":"two pieces","parcels":[{"type":"piece","title":"First piece","note":"ignored"},{"type":"Piece","title":"Second piece"}]}""";

    /// <summary>A flow whose agent step answers the parcels and whose derive step goes to <paramref name="afterDerive"/>.</summary>
    private static Flow Split(string afterDerive, string from = "plan") => new()
    {
        Name = "split",
        Accepts = [Source.Name, Haunted.Name, Barren.Name],
        Outcome = "split",
        Budget = 10m,
        SpawnCap = 1,
        Steps =
        [
            new FlowStep
            {
                Name = "plan",
                Agent = "build",
                AnswerSchema = "build",
                Transitions = [new FlowTransition { Field = "verdict", Value = FlowValue.Of("done"), VisitCap = 1, Target = "derive" }],
            },
            new FlowStep
            {
                Name = "derive",
                SystemStep = CoreSystemSteps.DeriveParcels,
                Arguments = new Dictionary<string, JsonElement> { [DeriveParcelsSystemStep.FromArgument] = FlowValue.Of(from) },
                Transitions = [new FlowTransition { Field = "verdict", Value = FlowValue.Of("done"), VisitCap = 2, Target = afterDerive }],
            },
        ],
    };

    [Fact]
    public async Task A_flow_run_derives_the_two_parcels_its_agent_answered_and_a_second_dispatch_of_the_same_visit_finds_them_unchanged()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp);
        using var client = new DaemonClient(temp.Home);
        (ParcelView source, Guid flowRunId) = await StartedAsync(daemon, client, Split(Flow.End));

        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");

        IReadOnlyList<Guid> ids = ParcelIdsOf(ended.Steps[^1].Result);
        Assert.Equal(2, ids.Count);
        ParcelService parcels = daemon.Services.GetRequiredService<ParcelService>();
        IReadOnlyList<Parcel> derived = await ShowAllAsync(parcels, ids);
        Assert.Equal(["First piece", "Second piece"], derived.Select(p => p.Title));
        for (int i = 0; i < derived.Count; i++)
        {
            Parcel parcel = derived[i];
            Assert.Equal(Piece.Name, parcel.TypeName);
            Assert.Equal(Piece.EntryStages[0], parcel.Stage);
            Assert.Equal(DeriveParcelsSystemStep.PrincipalFor(flowRunId).Id, parcel.CreatedBy);
            Assert.Equal(DeriveParcelsSystemStep.OriginOf(flowRunId, "plan", 1, i + 1), parcel.Origin);
            ParcelRelation relation = Assert.Single(parcel.Relations);
            Assert.Equal(RelationKinds.DerivedFrom, relation.Kind);
            Assert.Equal(source.Id, relation.RelatedParcelId);
            Assert.Equal(flowRunId, relation.FlowRunId);
        }

        IReadOnlyList<long> versions = await StreamVersionsAsync(daemon, ids);

        // The same dispatch sent again, as a daemon restart sends it, creates nothing and lists the same parcels.
        FlowRun flowRun = await FlowRunsOf(daemon).ShowAsync(Principal.LocalOwner, Project, flowRunId, None) ?? throw new InvalidOperationException("No flow run.");
        FlowRunStepEntry visit = flowRun.Steps[^1];
        Flow flow = Split(Flow.End);
        var again = new SystemStepDispatch(
            FlowRunAdvancer.PrincipalFor(flowRunId), Project, flowRunId, source.Id, flow, flow.Step("derive") ?? throw new InvalidOperationException("No derive step."),
            Resumed: false, Visit: 1, visit.DispatchId ?? throw new InvalidOperationException("No dispatch id."), WorkPath: temp.Home.Path);
        SystemStepAnswer answer = await daemon.Services.GetRequiredService<FlowSystemSteps>().DispatchAsync(again, None);

        Assert.Equal(ids, ParcelIdsOf(Assert.IsType<SystemStepAnswer.Done>(answer).Result));
        Assert.Equal(versions, await StreamVersionsAsync(daemon, ids));
        Assert.Equal(3, CourierParcels.Without(await parcels.ListAsync(Principal.LocalOwner, Project, None)).Count);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_resume_that_performs_a_recorded_derive_step_again_as_a_new_visit_creates_no_parcel_beyond_the_first_visits()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp);
        using var client = new DaemonClient(temp.Home);
        (_, Guid flowRunId) = await StartedAsync(daemon, client, Split(Flow.Pause));

        FlowRunView first = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "paused");
        Assert.Equal(["plan", "derive"], first.Steps.Select(s => s.Step));
        IReadOnlyList<Guid> ids = ParcelIdsOf(first.Steps[^1].Result);
        Assert.Equal(2, ids.Count);

        await FlowRunDriver.ResumeAsync(client, Project, flowRunId, "Derive again.");
        FlowRunView? second = null;
        await FlowRunDriver.UntilAsync(
            async () =>
            {
                second = await FlowRunDriver.ShowAsync(client, Project, flowRunId);
                return second is { Status: "paused", Steps.Count: 3 } && second.Steps[^1].RecordedAt is not null;
            },
            "the resumed derive step records a second visit and pauses");
        Assert.NotNull(second);

        Assert.Equal(["plan", "derive", "derive"], second.Steps.Select(s => s.Step));
        Assert.Equal(ids, ParcelIdsOf(second.Steps[^1].Result));
        ParcelService parcels = daemon.Services.GetRequiredService<ParcelService>();
        Assert.Equal(3, CourierParcels.Without(await parcels.ListAsync(Principal.LocalOwner, Project, None)).Count);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_new_answer_the_from_step_records_on_a_later_visit_derives_a_new_set()
    {
        static ScriptEntry Plan(string summary, string title, int ordinal) => new(
            $$"""{"verdict":"done","summary":"{{summary}}","parcels":[{"type":"piece","title":"{{title}}"}]}""", $"/transcripts/{ordinal}.jsonl", Scripts.Usage(ordinal));
        static FlowTransition On(string field, string value, string target) =>
            new() { Field = field, Value = FlowValue.Of(value), VisitCap = 3, Target = target };

        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["build"] = [Plan("more", "First round", 1), Plan("more", "Second round", 2), Plan("last", "Never derived", 3)],
        });
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await Publishing.TypeAsync(daemon, Project, Piece);
        await Publishing.TypeAsync(daemon, Project, Source);
        using var client = new DaemonClient(temp.Home);
        Flow rounds = Split(Flow.End) with
        {
            Name = "rounds",
            Accepts = [Source.Name],
            SpawnCap = 3,
            Steps =
            [
                new FlowStep { Name = "plan", Agent = "build", AnswerSchema = "build", Transitions = [On("summary", "more", "derive"), On("summary", "last", Flow.End)] },
                Split(Flow.End).Steps[1] with { Transitions = [On("verdict", "done", "plan")] },
            ],
        };
        (_, Guid flowRunId) = await StartedAsync(daemon, client, rounds);

        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");

        Assert.Equal(["plan", "derive", "plan", "derive", "plan"], ended.Steps.Select(s => s.Step));
        Guid first = Assert.Single(ParcelIdsOf(ended.Steps[1].Result));
        Guid second = Assert.Single(ParcelIdsOf(ended.Steps[3].Result));
        IReadOnlyList<Parcel> derived = await ShowAllAsync(daemon.Services.GetRequiredService<ParcelService>(), [first, second]);
        Assert.Equal(["First round", "Second round"], derived.Select(p => p.Title));
        Assert.Equal(
            [DeriveParcelsSystemStep.OriginOf(flowRunId, "plan", 1, 1), DeriveParcelsSystemStep.OriginOf(flowRunId, "plan", 2, 1)],
            derived.Select(p => p.Origin));

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task An_empty_list_derives_nothing_and_answers_done_with_no_parcel_ids()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp, """{"verdict":"done","parcels":[]}""");
        using var client = new DaemonClient(temp.Home);
        (_, Guid flowRunId) = await StartedAsync(daemon, client, Split(Flow.End));

        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");

        Assert.Empty(ParcelIdsOf(ended.Steps[^1].Result));
        Assert.Single(CourierParcels.Without(await daemon.Services.GetRequiredService<ParcelService>().ListAsync(Principal.LocalOwner, Project, None)));

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_derived_parcel_holds_the_field_values_its_entry_carries_and_leaves_refine_through_the_required_fields_gate()
    {
        const string answer = """
            {"verdict":"done","parcels":[
              {"type":"piece","title":"Specified","fields":{
                "objective":{"text":"Ship the derived fields."},
                "criteria":{"items":["One.","Two."]},
                "pull-request":{"reference":{"id":"42","url":"https://example.com/pull/42"}},
                "non-goals":{"items":["None."]}}},
              {"type":"piece","title":"Bare"},
              {"type":"piece","title":"Empty fields","fields":{}},
              {"type":"piece","title":"Reference alone","fields":{"pull-request":{"reference":{"id":"7","url":null}}}}
            ]}
            """;
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp, answer);
        using var client = new DaemonClient(temp.Home);
        (ParcelView source, Guid flowRunId) = await StartedAsync(daemon, client, Split(Flow.End));

        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");

        IReadOnlyList<Guid> ids = ParcelIdsOf(ended.Steps[^1].Result);
        ParcelService parcels = daemon.Services.GetRequiredService<ParcelService>();
        IReadOnlyList<Parcel> derived = await ShowAllAsync(parcels, ids);
        Parcel specified = derived[0];
        Assert.Equal("Ship the derived fields.", specified.Fields["objective"].Text);
        Assert.Equal(["One.", "Two."], specified.Fields["criteria"].Items);
        Assert.Equal(new FieldReference("42", "https://example.com/pull/42"), specified.Fields["pull-request"].Reference);
        Assert.Equal(["None."], specified.Fields["non-goals"].Items);
        Assert.Empty(derived[1].Fields);
        Assert.Empty(derived[2].Fields);
        Assert.Equal(new FieldReference("7"), Assert.Single(derived[3].Fields).Value.Reference);
        Assert.All(derived, parcel => Assert.Equal(source.Id, Assert.Single(parcel.Relations).RelatedParcelId));

        // The creation, the derived-from relation, and one field-set per value start each stream.
        IReadOnlyList<long> versions = await StreamVersionsAsync(daemon, ids);
        Assert.Equal([6L, 2L, 2L, 3L], versions);
        await using (IQuerySession session = daemon.Services.GetRequiredService<IDocumentStore>().QuerySession(Project))
        {
            IReadOnlyList<IEvent> events = await session.Events.FetchStreamAsync(specified.Id, token: None);
            Assert.Equal(
                [typeof(ParcelCreated), typeof(ParcelRelationRecorded), typeof(ParcelFieldSet), typeof(ParcelFieldSet), typeof(ParcelFieldSet), typeof(ParcelFieldSet)],
                events.Select(e => e.EventType));
            Assert.All(events.Skip(2), e => Assert.Equal(DeriveParcelsSystemStep.PrincipalFor(flowRunId).Id, ((ParcelFieldSet)e.Data).SetBy));
        }

        // The same dispatch sent again, as a daemon restart sends it, reuses the parcels and sets no field again.
        FlowRun flowRun = await FlowRunsOf(daemon).ShowAsync(Principal.LocalOwner, Project, flowRunId, None) ?? throw new InvalidOperationException("No flow run.");
        Flow flow = Split(Flow.End);
        var again = new SystemStepDispatch(
            FlowRunAdvancer.PrincipalFor(flowRunId), Project, flowRunId, source.Id, flow, flow.Step("derive") ?? throw new InvalidOperationException("No derive step."),
            Resumed: false, Visit: 1, flowRun.Steps[^1].DispatchId ?? throw new InvalidOperationException("No dispatch id."), WorkPath: temp.Home.Path);
        SystemStepAnswer redone = await daemon.Services.GetRequiredService<FlowSystemSteps>().DispatchAsync(again, None);
        Assert.Equal(ids, ParcelIdsOf(Assert.IsType<SystemStepAnswer.Done>(redone).Result));
        Assert.Equal(versions, await StreamVersionsAsync(daemon, ids));

        Parcel built = await parcels.MoveAsync(Principal.LocalOwner, Project, specified.Id, "build", None);
        Assert.Equal("build", built.Stage);
        DomainException refused = await Assert.ThrowsAsync<DomainException>(() => parcels.MoveAsync(Principal.LocalOwner, Project, derived[1].Id, "build", None));
        Assert.Contains("required-fields", refused.Message, StringComparison.Ordinal);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task An_entry_setting_a_field_a_module_owns_pauses_and_creates_no_parcel()
    {
        ParcelType carrier = Source with { Name = "carrier", Derives = ["task"] };
        Flow flow = Split(Flow.End) with { Accepts = [carrier.Name] };
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(
            temp, Listing("""{"type":"task","title":"Owned","fields":{"objective":{"text":"Fine."},"repos":{"items":["repo"]}}}"""));
        using var client = new DaemonClient(temp.Home);
        await Publishing.TypeAsync(daemon, Project, carrier);
        (_, Guid flowRunId) = await StartedAsync(daemon, client, flow, carrier);

        FlowRunView paused = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "paused");

        Assert.Equal(
            "Step 'derive' could not derive parcels: entry 1 of the answer of step 'plan' has a value for the field 'repos' that the parcel decider refuses: "
            + $"Field 'repos' of a 'task' is owned by module 'software'; it is set by that module and by an Owner-role principal, and the Member principal '{DeriveParcelsSystemStep.PrincipalFor(flowRunId).Id}' is neither.",
            paused.PauseReason);
        Assert.Equal(FlowRunLevers.AnswerReadAgain("derive", "plan"), paused.Lever);
        Assert.Single(CourierParcels.Without(await daemon.Services.GetRequiredService<ParcelService>().ListAsync(Principal.LocalOwner, Project, None)));

        await daemon.StopAsync(None);
    }

    /// <summary>The remotes of a project holding two repositories, named <c>api</c> and <c>web</c>.</summary>
    private static readonly string[] TwoRepos = ["https://github.com/example/api.git", "https://github.com/example/web.git"];

    /// <summary>A type the flow runs on that may derive the software module's task, whose tag field is <c>repos</c>.</summary>
    private static readonly ParcelType Carrier = Source with { Name = "carrier", Derives = ["task"] };

    [Fact]
    public async Task A_derived_task_holds_the_repository_its_entry_names_set_by_the_derive_principal_in_the_save_that_creates_it()
    {
        const string brief = """ "fields":{"objective":{"text":"Do the work."}}""";
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(
            temp,
            Listing(
                $$"""{"type":"task","title":"Api",{{brief}},"repos":["api"]}""",
                $$"""{"type":"task","title":"Web","repos":["web"],"blockedBy":[1]}""",
                $$"""{"type":"task","title":"Unnamed",{{brief}}}""",
                $$"""{"type":"task","title":"Empty","repos":[]}"""),
            remotes: TwoRepos);
        using var client = new DaemonClient(temp.Home);
        await Publishing.TypeAsync(daemon, Project, Carrier);
        Flow flow = Split(Flow.End) with { Accepts = [Carrier.Name] };
        (ParcelView source, Guid flowRunId) = await StartedAsync(daemon, client, flow, Carrier);

        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");

        IReadOnlyList<Guid> ids = ParcelIdsOf(ended.Steps[^1].Result);
        ParcelService parcels = daemon.Services.GetRequiredService<ParcelService>();
        IReadOnlyList<Parcel> derived = await ShowAllAsync(parcels, ids);
        Assert.Equal(["api"], derived[0].Fields["repos"].Items);
        Assert.Equal(["web"], derived[1].Fields["repos"].Items);
        // an entry naming no repository derives a task naming none, in a project with several repositories too
        Assert.False(derived[2].Fields.ContainsKey("repos"));
        Assert.False(derived[3].Fields.ContainsKey("repos"));
        Assert.Empty(derived[3].Fields);

        // The creation, the derived-from relation, any blocked-by, any other value, and then the repository start each stream, in one save.
        IReadOnlyList<long> versions = await StreamVersionsAsync(daemon, ids);
        Assert.Equal([4L, 4L, 3L, 2L], versions);
        string deriver = DeriveParcelsSystemStep.PrincipalFor(flowRunId).Id;
        await using (IQuerySession session = daemon.Services.GetRequiredService<IDocumentStore>().QuerySession(Project))
        {
            IReadOnlyList<IEvent> api = await session.Events.FetchStreamAsync(ids[0], token: None);
            Assert.Equal(
                [typeof(ParcelCreated), typeof(ParcelRelationRecorded), typeof(ParcelFieldSet), typeof(ParcelFieldSet)],
                api.Select(e => e.EventType));
            Assert.Single(api.Select(e => e.Timestamp).Distinct());
            var tagged = (ParcelFieldSet)api[3].Data;
            Assert.Equal("repos", tagged.Field);
            Assert.Equal(["api"], tagged.Value.Items);
            Assert.Equal(deriver, tagged.SetBy);
            Assert.Equal("objective", ((ParcelFieldSet)api[2].Data).Field);

            IReadOnlyList<IEvent> web = await session.Events.FetchStreamAsync(ids[1], token: None);
            Assert.Equal(
                [typeof(ParcelCreated), typeof(ParcelRelationRecorded), typeof(ParcelRelationRecorded), typeof(ParcelFieldSet)],
                web.Select(e => e.EventType));
            Assert.Equal(deriver, ((ParcelFieldSet)web[3].Data).SetBy);
        }

        // Nothing of the answer enters the principal's id or an origin, the repository names included.
        Assert.All(derived, parcel => Assert.Equal(deriver, parcel.CreatedBy));
        Assert.Equal([.. Enumerable.Range(1, 4).Select(n => DeriveParcelsSystemStep.OriginOf(flowRunId, "plan", 1, n))], derived.Select(p => p.Origin));

        // The same dispatch sent again, as a daemon restart sends it, reuses the parcels and sets no repository again.
        FlowRun flowRun = await FlowRunsOf(daemon).ShowAsync(Principal.LocalOwner, Project, flowRunId, None) ?? throw new InvalidOperationException("No flow run.");
        SystemStepAnswer redone = await DeriveAgainAsync(daemon, temp, flow, source.Id, flowRunId, flowRun.Steps[^1].DispatchId ?? throw new InvalidOperationException("No dispatch id."));
        Assert.Equal(ids, ParcelIdsOf(Assert.IsType<SystemStepAnswer.Done>(redone).Result));
        Assert.Equal(versions, await StreamVersionsAsync(daemon, ids));

        await daemon.StopAsync(None);
    }

    /// <summary>The reason's closing words naming the two-repository project's repositories.</summary>
    private const string HoldsTwo = "project 'alpha' holds the repositories 'api', 'web'.";

    /// <summary>Every <c>repos</c> member the derive step refuses in the two-repository project, on the second entry, and why.</summary>
    public static TheoryData<string, string> RefusedRepos() => new()
    {
        { "null", $"has a 'repos' member that is not an array of repository names; {HoldsTwo}" },
        { "\"api\"", $"has a 'repos' member that is not an array of repository names; {HoldsTwo}" },
        { "{\"items\":[\"api\"]}", $"has a 'repos' member that is not an array of repository names; {HoldsTwo}" },
        { "[1]", $"has a 'repos' member that is not an array of repository names; {HoldsTwo}" },
        { "[\"api\",null]", $"has a 'repos' member that is not an array of repository names; {HoldsTwo}" },
        { "[\"API\"]", $"names 'API' in its 'repos', which is not exactly the name of one of the project's repositories; {HoldsTwo}" },
        { "[\" api\"]", $"names ' api' in its 'repos', which is not exactly the name of one of the project's repositories; {HoldsTwo}" },
        { "[\"api \"]", $"names 'api ' in its 'repos', which is not exactly the name of one of the project's repositories; {HoldsTwo}" },
        { "[\"example/api\"]", $"names 'example/api' in its 'repos', which is not exactly the name of one of the project's repositories; {HoldsTwo}" },
        { "[\"../api\"]", $"names '../api' in its 'repos', which is not exactly the name of one of the project's repositories; {HoldsTwo}" },
        { "[\"\"]", $"names '' in its 'repos', which is not exactly the name of one of the project's repositories; {HoldsTwo}" },
        { "[\"mobile\"]", $"names 'mobile' in its 'repos', which is not exactly the name of one of the project's repositories; {HoldsTwo}" },
        { "[\"web\",\"web\"]", $"names the repository 'web' more than once in its 'repos'; {HoldsTwo}" },
    };

    [Theory]
    [MemberData(nameof(RefusedRepos))]
    public async Task A_list_whose_entry_names_its_repositories_wrongly_answers_failed_naming_the_entry_and_the_projects_repositories_and_creates_nothing(
        string repos, string refusal)
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(
            temp,
            Listing("""{"type":"task","title":"Fine","repos":["api"]}""", $$"""{"type":"task","title":"Wrong","repos":{{repos}}}"""),
            remotes: TwoRepos);
        using var client = new DaemonClient(temp.Home);
        await Publishing.TypeAsync(daemon, Project, Carrier);

        await AssertFailsAsync(daemon, client, Carrier, $"entry 2 of the answer of step 'plan' {refusal}");

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task An_entry_naming_a_repository_in_a_project_that_holds_none_answers_failed_saying_it_holds_none_and_creates_nothing()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp, Listing("""{"type":"task","title":"Nowhere","repos":["repo"]}"""), remotes: []);
        using var client = new DaemonClient(temp.Home);
        await Publishing.TypeAsync(daemon, Project, Carrier);

        await AssertFailsAsync(
            daemon, client, Carrier,
            "entry 1 of the answer of step 'plan' names 'repo' in its 'repos', which is not exactly the name of one of the project's repositories; project 'alpha' holds no repository.");

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task An_entry_naming_a_repository_for_a_type_that_marks_no_tag_field_answers_failed_and_creates_nothing()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp, Listing("""{"type":"piece","title":"Untagged","repos":["repo"]}"""));
        using var client = new DaemonClient(temp.Home);

        await AssertFailsAsync(
            daemon, client, Source,
            "entry 1 of the answer of step 'plan' names a repository in its 'repos', and its type 'piece' marks no tag field to hold one; project 'alpha' holds the repositories 'repo'.");

        await daemon.StopAsync(None);
    }

    /// <summary>
    /// Starts a flow routing <c>failed</c> on a parcel of <paramref name="type"/> and asserts the derive step answered failed with
    /// <paramref name="refusal"/> as its reason, leaving the flow run's parcel the only one in the project.
    /// </summary>
    private static async Task AssertFailsAsync(RunningDaemon daemon, DaemonClient client, ParcelType type, string refusal)
    {
        (_, Guid flowRunId) = await StartedAsync(daemon, client, RoutingFailed(Split(Flow.End)) with { Accepts = [type.Name] }, type);

        FlowRunView paused = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "paused");

        Assert.Equal(["plan", "derive"], paused.Steps.Select(s => s.Step));
        JsonElement result = paused.Steps[^1].Result ?? throw new InvalidOperationException("The derive step recorded no result.");
        Assert.Equal(SystemStepAnswer.FailedVerdict, result.GetProperty(SystemStepAnswer.Verdict).GetString());
        Assert.Equal($"Step 'derive' could not derive parcels: {refusal}", result.GetProperty("reason").GetString());
        Assert.Single(CourierParcels.Without(await daemon.Services.GetRequiredService<ParcelService>().ListAsync(Principal.LocalOwner, Project, None)));
    }

    [Fact]
    public async Task A_derived_parcel_is_created_blocked_by_the_parcels_of_the_earlier_entries_it_names_in_the_save_that_creates_it()
    {
        const string answer = """
            {"verdict":"done","parcels":[
              {"type":"piece","title":"Foundation"},
              {"type":"piece","title":"Walls","blockedBy":[1]},
              {"type":"piece","title":"Unordered","blockedBy":[]},
              {"type":"piece","title":"Roof","blockedBy":[2,1],"fields":{"objective":{"text":"Cover it."}}}
            ]}
            """;
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp, answer);
        using var client = new DaemonClient(temp.Home);
        (ParcelView source, Guid flowRunId) = await StartedAsync(daemon, client, Split(Flow.End));

        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");

        IReadOnlyList<Guid> ids = ParcelIdsOf(ended.Steps[^1].Result);
        ParcelService parcels = daemon.Services.GetRequiredService<ParcelService>();
        IReadOnlyList<Parcel> derived = await ShowAllAsync(parcels, ids);
        Assert.Equal([[], [ids[0]], [], [ids[1], ids[0]]], derived.Select(BlockersOf));
        Assert.All(derived, parcel => Assert.Equal(source.Id, Assert.Single(parcel.Relations, r => r.Kind == RelationKinds.DerivedFrom).RelatedParcelId));
        Assert.All(
            derived.SelectMany(p => p.Relations).Where(r => r.Kind == RelationKinds.BlockedBy),
            relation => Assert.Null(relation.FlowRunId));

        // The creation, the derived-from relation, each blocked-by, and then each field value start each stream, in one save.
        IReadOnlyList<long> versions = await StreamVersionsAsync(daemon, ids);
        Assert.Equal([2L, 3L, 2L, 5L], versions);
        await using (IQuerySession session = daemon.Services.GetRequiredService<IDocumentStore>().QuerySession(Project))
        {
            IReadOnlyList<IEvent> events = await session.Events.FetchStreamAsync(ids[3], token: None);
            Assert.Equal(
                [typeof(ParcelCreated), typeof(ParcelRelationRecorded), typeof(ParcelRelationRecorded), typeof(ParcelRelationRecorded), typeof(ParcelFieldSet)],
                events.Select(e => e.EventType));
            Assert.Single(events.Select(e => e.Timestamp).Distinct());
            Assert.Equal(DeriveParcelsSystemStep.PrincipalFor(flowRunId).Id, ((ParcelRelationRecorded)events[2].Data).RecordedBy);
        }

        // The same dispatch sent again, as a daemon restart sends it, reuses the parcels and records no relation again.
        FlowRun flowRun = await FlowRunsOf(daemon).ShowAsync(Principal.LocalOwner, Project, flowRunId, None) ?? throw new InvalidOperationException("No flow run.");
        SystemStepAnswer redone = await DeriveAgainAsync(daemon, temp, Split(Flow.End), source.Id, flowRunId, flowRun.Steps[^1].DispatchId ?? throw new InvalidOperationException("No dispatch id."));
        Assert.Equal(ids, ParcelIdsOf(Assert.IsType<SystemStepAnswer.Done>(redone).Result));
        Assert.Equal(versions, await StreamVersionsAsync(daemon, ids));

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_performance_that_creates_an_entry_an_earlier_one_did_not_reach_blocks_it_by_the_parcels_found_by_origin_and_relates_nothing_to_those()
    {
        const string answer = """
            {"verdict":"done","parcels":[
              {"type":"piece","title":"Reached"},
              {"type":"piece","title":"Not reached","blockedBy":[1]}
            ]}
            """;
        // The plan step pauses the flow run before the derive step, so the test performs the derive step itself.
        Flow flow = Split(Flow.End);
        flow = flow with
        {
            Steps =
            [
                flow.Steps[0] with { Transitions = [new FlowTransition { Field = "verdict", Value = FlowValue.Of("done"), VisitCap = 1, Target = Flow.Pause }] },
                flow.Steps[1],
            ],
        };
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp, answer);
        using var client = new DaemonClient(temp.Home);
        (ParcelView source, Guid flowRunId) = await StartedAsync(daemon, client, flow);
        await FlowRunDriver.UntilAsync(client, Project, flowRunId, "paused");

        // An earlier performance that created the first entry's parcel and stopped before the second.
        ParcelService parcels = daemon.Services.GetRequiredService<ParcelService>();
        Parcel reached = await parcels.AddAsync(
            Principal.LocalOwner, Project, Piece.Name, "Reached", null, DeriveParcelsSystemStep.OriginOf(flowRunId, "plan", 1, 1), None);
        IReadOnlyList<long> before = await StreamVersionsAsync(daemon, [reached.Id]);

        SystemStepAnswer answered = await DeriveAgainAsync(daemon, temp, flow, source.Id, flowRunId, Ids.New());

        IReadOnlyList<Guid> ids = ParcelIdsOf(Assert.IsType<SystemStepAnswer.Done>(answered).Result);
        Assert.Equal(reached.Id, ids[0]);
        Assert.Equal(before, await StreamVersionsAsync(daemon, [reached.Id]));
        IReadOnlyList<Parcel> derived = await ShowAllAsync(parcels, ids);
        Assert.Empty(derived[0].Relations);
        Assert.Equal([reached.Id], BlockersOf(derived[1]));

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_task_derived_blocked_by_an_earlier_open_task_starts_its_build_flow_only_once_that_task_closes()
    {
        ParcelType carrier = Source with { Name = "carrier", Derives = ["task"] };
        Flow flow = Split(Flow.End) with { Accepts = [carrier.Name] };
        const string brief = """ "fields":{"objective":{"text":"Do the work."},"criteria":{"items":["It works."]}}""";
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(
            temp, Listing($$"""{"type":"task","title":"First",{{brief}}}""", $$"""{"type":"task","title":"Second","blockedBy":[1],{{brief}}}"""));
        using var client = new DaemonClient(temp.Home);
        await Publishing.TypeAsync(daemon, Project, carrier);
        (_, Guid flowRunId) = await StartedAsync(daemon, client, flow, carrier);
        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");
        IReadOnlyList<Guid> ids = ParcelIdsOf(ended.Steps[^1].Result);
        ParcelService parcels = daemon.Services.GetRequiredService<ParcelService>();
        IDocumentStore store = daemon.Services.GetRequiredService<IDocumentStore>();

        await parcels.MoveAsync(Principal.LocalOwner, Project, ids[1], "build", None);
        await FlowRunDriver.UntilAsync(async () => await WaitingAsync(store, ids[1]) is not null, "the derived task's entry into build waits");
        Assert.Empty(await FlowRunDriver.OfParcelAsync(client, Project, ids[1]));

        await parcels.CloseAsync(Principal.LocalOwner, Project, ids[0], "completed", "Done first", None);
        Assert.Equal("build", (await FlowRunDriver.BoundAsync(client, Project, ids[1])).FlowName);
        Assert.Empty(await FlowRunDriver.OfParcelAsync(client, Project, ids[0]));

        await daemon.StopAsync(None);
    }

    /// <summary>An answer listing a valid entry, then a piece whose <c>blockedBy</c> member is <paramref name="blockedBy"/>.</summary>
    private static string WithBlockedBy(string blockedBy) =>
        Listing("""{"type":"piece","title":"Fine"}""", $$"""{"type":"piece","title":"Second","blockedBy":{{blockedBy}}}""");

    public static TheoryData<string, string> RefusedBlockers()
    {
        const string entry2 = "entry 2 of the answer of step 'plan' ";
        const string notArray = "has a 'blockedBy' member that is not an array of the positions of earlier entries, counting from 1.";
        const string notEarlier = "in its 'blockedBy', which is not the position of an earlier entry; an entry is blocked only by entries listed before it, here 1 to 1.";
        return new TheoryData<string, string>
        {
            { WithBlockedBy("null"), $"{entry2}{notArray}" },
            { WithBlockedBy("1"), $"{entry2}{notArray}" },
            { WithBlockedBy("\"1\""), $"{entry2}{notArray}" },
            { WithBlockedBy("{\"1\":1}"), $"{entry2}{notArray}" },
            { WithBlockedBy("[\"1\"]"), $"{entry2}{notArray}" },
            { WithBlockedBy("[null]"), $"{entry2}{notArray}" },
            { WithBlockedBy("[1.5]"), $"{entry2}{notArray}" },
            { WithBlockedBy("[1, 99999999999]"), $"{entry2}{notArray}" },
            { WithBlockedBy("[2]"), $"{entry2}names 2 {notEarlier}" },
            { WithBlockedBy("[3]"), $"{entry2}names 3 {notEarlier}" },
            { WithBlockedBy("[0]"), $"{entry2}names 0 {notEarlier}" },
            { WithBlockedBy("[-1]"), $"{entry2}names -1 {notEarlier}" },
            { WithBlockedBy("[1,1]"), $"{entry2}names 1 more than once in its 'blockedBy'." },
            {
                Listing("""{"type":"piece","title":"First","blockedBy":[1]}""", """{"type":"piece","title":"Second"}"""),
                "entry 1 of the answer of step 'plan' names 1 in its 'blockedBy', which is not the position of an earlier entry; the first entry is blocked by no entry of the list."
            },
        };
    }

    [Theory]
    [MemberData(nameof(RefusedBlockers))]
    public async Task An_entry_whose_blockers_the_step_refuses_pauses_naming_the_entry_and_the_reason_and_creates_no_parcel(string answer, string refusal)
    {
        await AssertPausesAsync(answer, Source, Split(Flow.End), refusal);
    }

    private static IReadOnlyList<Guid> BlockersOf(Parcel parcel) =>
        [.. parcel.Relations.Where(r => r.Kind == RelationKinds.BlockedBy).Select(r => r.RelatedParcelId)];

    /// <summary>Performs the flow's derive step on the flow run, as a restart or a resume performs it again.</summary>
    private static async Task<SystemStepAnswer> DeriveAgainAsync(
        RunningDaemon daemon, TemporaryHome temp, Flow flow, Guid parcelId, Guid flowRunId, Guid dispatchId)
    {
        var dispatch = new SystemStepDispatch(
            FlowRunAdvancer.PrincipalFor(flowRunId), Project, flowRunId, parcelId, flow, flow.Step("derive") ?? throw new InvalidOperationException("No derive step."),
            Resumed: false, Visit: 1, dispatchId, WorkPath: temp.Home.Path);
        return await daemon.Services.GetRequiredService<FlowSystemSteps>().DispatchAsync(dispatch, None);
    }

    private static async Task<WaitingEntries?> WaitingAsync(IDocumentStore store, Guid parcel)
    {
        await using IQuerySession session = store.QuerySession(Project);
        return await session.LoadAsync<WaitingEntries>(parcel, None);
    }

    /// <summary>An answer listing a valid entry, then a piece whose <c>fields</c> member is <paramref name="fields"/>.</summary>
    private static string WithFields(string fields) =>
        Listing("""{"type":"piece","title":"Fine","fields":{"objective":{"text":"Fine."}}}""", $$"""{"type":"piece","title":"Second","fields":{{fields}}}""");

    public static TheoryData<string, string> RefusedFields()
    {
        const string entry2 = "entry 2 of the answer of step 'plan' ";
        const string form = "that is not in the form a field value takes: "
            + """{"text": "..."}, {"items": ["...", "..."]}, or {"reference": {"id": "...", "url": "..."}}.""";
        const string decider = "that the parcel decider refuses: ";
        const string declared = "Parcel type 'piece' declares no field '{0}'; a parcel holds values only in the fields its type declares: objective, criteria, non-goals, pull-request.";
        const string empty = "The value given for field '{0}' is empty; a field takes no empty value: no text that is empty or only white space, no list without items or with an empty item, and no reference without an identifier.";
        string tooMany = string.Join(",", Enumerable.Repeat("\"x\"", ParcelCaps.ItemCount + 1));
        return new TheoryData<string, string>
        {
            { WithFields("\"objective\""), $"{entry2}has a 'fields' member that is not an object." },
            { WithFields("null"), $"{entry2}has a 'fields' member that is not an object." },
            { WithFields("[]"), $"{entry2}has a 'fields' member that is not an object." },
            { WithFields("""{"objective":"bare"}"""), $"{entry2}has a value for the field 'objective' {form}" },
            { WithFields("""{"objective":null}"""), $"{entry2}has a value for the field 'objective' {form}" },
            { WithFields("""{"objective":{"text":3}}"""), $"{entry2}has a value for the field 'objective' {form}" },
            { WithFields("""{"objective":{"text":"a","items":["b"]}}"""), $"{entry2}has a value for the field 'objective' {form}" },
            { WithFields("""{"objective":{"Text":"a"}}"""), $"{entry2}has a value for the field 'objective' {form}" },
            { WithFields("""{"criteria":{"items":"one"}}"""), $"{entry2}has a value for the field 'criteria' {form}" },
            { WithFields("""{"criteria":{"items":["one",2]}}"""), $"{entry2}has a value for the field 'criteria' {form}" },
            { WithFields("""{"criteria":{"items":[null]}}"""), $"{entry2}has a value for the field 'criteria' {form}" },
            { WithFields("""{"pull-request":{"reference":"42"}}"""), $"{entry2}has a value for the field 'pull-request' {form}" },
            { WithFields("""{"pull-request":{"reference":{"url":"https://example.com"}}}"""), $"{entry2}has a value for the field 'pull-request' {form}" },
            { WithFields("""{"pull-request":{"reference":{"id":"1","title":"x"}}}"""), $"{entry2}has a value for the field 'pull-request' {form}" },
            { WithFields("""{"branch":{"text":"main"}}"""), $"{entry2}has a value for the field 'branch' {decider}{string.Format(declared, "branch")}" },
            { WithFields("""{"Objective":{"text":"a"}}"""), $"{entry2}has a value for the field 'Objective' {decider}{string.Format(declared, "Objective")}" },
            {
                WithFields("""{"objective":{"items":["a"]}}"""),
                $"{entry2}has a value for the field 'objective' {decider}Field 'objective' of a 'piece' holds a text, and the value given is a list of text; a field takes only a value of its own kind."
            },
            { WithFields("""{"objective":{"text":"  "}}"""), $"{entry2}has a value for the field 'objective' {decider}{string.Format(empty, "objective")}" },
            { WithFields("""{"criteria":{"items":[]}}"""), $"{entry2}has a value for the field 'criteria' {decider}{string.Format(empty, "criteria")}" },
            { WithFields("""{"pull-request":{"reference":{"id":" "}}}"""), $"{entry2}has a value for the field 'pull-request' {decider}{string.Format(empty, "pull-request")}" },
            {
                WithFields($$$"""{"objective":{"text":"{{{new string('x', ParcelCaps.TextLength + 1)}}}"}}"""),
                $"{entry2}has a value for the field 'objective' {decider}Field 'objective' takes a text value of at most {ParcelCaps.TextLength} characters, and the one given is {ParcelCaps.TextLength + 1} characters long."
            },
            {
                WithFields($$$"""{"criteria":{"items":[{{{tooMany}}}]}}"""),
                $"{entry2}has a value for the field 'criteria' {decider}Field 'criteria' holds a list of at most {ParcelCaps.ItemCount} items, and the list given holds {ParcelCaps.ItemCount + 1}."
            },
        };
    }

    [Theory]
    [MemberData(nameof(RefusedFields))]
    public async Task An_entry_whose_field_values_the_step_refuses_pauses_naming_the_entry_and_the_reason_and_creates_no_parcel(string answer, string refusal)
    {
        await AssertPausesAsync(answer, Source, Split(Flow.End), refusal);
    }

    [Fact]
    public async Task An_entry_naming_a_field_twice_is_refused_as_the_plan_steps_answer_and_never_reaches_derive()
    {
        // the answer validator refuses a repeated member name at any depth, so the derive step's own
        // check of a field named twice is never reached by an agent's answer
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp, WithFields("""{"objective":{"text":"a"},"objective":{"text":"b"}}"""), spawns: 2);
        using var client = new DaemonClient(temp.Home);
        (_, Guid flowRunId) = await StartedAsync(daemon, client, Split(Flow.End), Source);

        FlowRunView paused = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "paused");

        Assert.Equal("plan", paused.CurrentStep);
        Assert.Contains("The answer repeats a member name: Duplicate property 'objective'", paused.PauseReason, StringComparison.Ordinal);
        Assert.DoesNotContain(paused.Steps, s => s.Step == "derive");
        Assert.Single(CourierParcels.Without(await daemon.Services.GetRequiredService<ParcelService>().ListAsync(Principal.LocalOwner, Project, None)));

        await daemon.StopAsync(None);
    }

    /// <summary>An answer whose <c>parcels</c> array lists <paramref name="entries"/>, each a JSON value.</summary>
    private static string Listing(params string[] entries) => $$"""{"verdict":"done","parcels":[{{string.Join(",", entries)}}]}""";

    public static TheoryData<string, string> RefusedAnswers()
    {
        const string first = """{"type":"piece","title":"Fine"}""";
        return new TheoryData<string, string>
        {
            { """{"verdict":"done"}""", "the answer of step 'plan' has no 'parcels' array." },
            { """{"verdict":"done","parcels":{"type":"piece"}}""", "the answer of step 'plan' has no 'parcels' array." },
            {
                Listing([.. Enumerable.Repeat(first, DeriveParcelsSystemStep.MaxEntries + 1)]),
                $"the answer of step 'plan' lists {DeriveParcelsSystemStep.MaxEntries + 1} parcels, and at most {DeriveParcelsSystemStep.MaxEntries} are derived from one answer."
            },
            { Listing(first, "\"piece\""), "entry 2 of the answer of step 'plan' is not an object." },
            { Listing(first, """{"title":"No type"}"""), "entry 2 of the answer of step 'plan' has no string 'type'." },
            { Listing(first, """{"type":"piece","title":3}"""), "entry 2 of the answer of step 'plan' has no string 'title'." },
            {
                Listing(first, """{"type":"task","title":"Not derivable"}"""),
                "entry 2 of the answer of step 'plan' names the type 'task', which the flow run's parcel's type 'source' does not list as one it may derive; it may derive only piece."
            },
            {
                Listing(first, """{"type":"piece","title":"  "}"""),
                "entry 2 of the answer of step 'plan' has a title the parcel decider refuses: A parcel needs a title."
            },
            {
                Listing(first, $$"""{"type":"piece","title":"{{new string('x', ParcelCaps.TitleLength + 1)}}"}"""),
                $"entry 2 of the answer of step 'plan' has a title the parcel decider refuses: A parcel's title holds at most {ParcelCaps.TitleLength} characters"
            },
        };
    }

    [Theory]
    [MemberData(nameof(RefusedAnswers))]
    public async Task An_answer_the_step_refuses_pauses_naming_the_step_and_what_was_refused_and_creates_no_parcel(string answer, string refusal)
    {
        await AssertPausesAsync(answer, Source, Split(Flow.End), refusal);
    }

    [Fact]
    public async Task An_entry_naming_a_derivable_type_the_project_does_not_resolve_pauses_and_creates_no_parcel()
    {
        await AssertPausesAsync(
            """{"verdict":"done","parcels":[{"type":"piece","title":"Fine"},{"type":"ghost","title":"Boo"}]}""",
            Haunted,
            Split(Flow.End),
            "entry 2 of the answer of step 'plan' names the type 'ghost', which project 'alpha' resolves no parcel type of.");
    }

    [Fact]
    public async Task A_parcel_whose_type_declares_no_derive_list_derives_nothing()
    {
        await AssertPausesAsync(
            PlanAnswer,
            Barren,
            Split(Flow.End),
            "entry 1 of the answer of step 'plan' names the type 'piece', which the flow run's parcel's type 'barren' does not list as one it may derive; it declares no type it may derive.");
    }

    [Fact]
    public async Task A_parcel_created_before_its_type_could_derive_pauses_saying_it_keeps_the_earlier_version_and_derives_once_migrated()
    {
        ParcelType before = Source with { Name = "elder", Derives = [] };
        ParcelType after = before with { Derives = ["piece"] };
        Flow flow = Split(Flow.End) with { Accepts = [before.Name] };
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp, spawns: 2);
        using var client = new DaemonClient(temp.Home);
        await Publishing.TypeAsync(daemon, Project, before);
        await Publishing.FlowAsync(daemon, Project, flow);
        ParcelView elder = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, before.Name, "Split me", null), None);
        await Publishing.TypeAsync(daemon, Project, after);
        FlowRunView started = await FlowRunDriver.StartAsync(client, Project, elder.Id, flow.Name);

        FlowRunView paused = await FlowRunDriver.UntilAsync(client, Project, started.Id, "paused");

        Assert.Equal("derive", paused.CurrentStep);
        Assert.Equal(
            "Step 'derive' could not derive parcels: entry 1 of the answer of step 'plan' names the type 'piece', which the flow run's parcel's type 'elder' "
            + $"does not list as one it may derive; it declares no type it may derive. The parcel keeps version {before.Hash} of its type, so the version "
            + $"{after.Hash} the project holds now, which may derive 'piece', does not apply to it until the parcel is migrated onto it; resuming cannot derive from this parcel.",
            paused.PauseReason);
        Assert.Equal(FlowRunLevers.TypeVersionKept(before.Name, elder.Id), paused.Lever);
        Assert.Contains($"coa parcel migrate {Ids.Short(elder.Id)}", paused.Lever, StringComparison.Ordinal);
        ParcelService parcels = daemon.Services.GetRequiredService<ParcelService>();
        Assert.Single(CourierParcels.Without(await parcels.ListAsync(Principal.LocalOwner, Project, None)));

        // The way out the lever names: stop the flow run and migrate the parcel, and a flow run on it then derives.
        await FlowRunDriver.StopAsync(client, Project, started.Id, "Migrating the parcel.");
        ParcelMigrateResult migrated = await client.PostAsync<ParcelMigrateResult>("/parcels/migrate", new ParcelMigrateRequest(Project, elder.Id), None);
        Assert.Equal((true, before.Hash, after.Hash), (migrated.Migrated, migrated.FromTypeHash, migrated.ToTypeHash));
        FlowRunView again = await FlowRunDriver.StartAsync(client, Project, elder.Id, flow.Name);

        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, again.Id, "ended");

        IReadOnlyList<Parcel> derived = await ShowAllAsync(parcels, ParcelIdsOf(ended.Steps[^1].Result));
        Assert.Equal([(Piece.Name, "First piece"), (Piece.Name, "Second piece")], derived.Select(p => (p.TypeName, p.Title)));

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_from_step_with_no_recorded_answer_pauses_and_a_system_steps_result_is_not_read()
    {
        Flow flow = Split(Flow.End, from: "wait") with
        {
            Steps =
            [
                new FlowStep
                {
                    Name = "wait",
                    SystemStep = CoreSystemSteps.Timer,
                    Arguments = new Dictionary<string, JsonElement> { [TimerSystemStep.SecondsArgument] = FlowValue.Of(0) },
                    Transitions = [new FlowTransition { Field = "verdict", Value = FlowValue.Of("done"), VisitCap = 1, Target = "derive" }],
                },
                .. Split(Flow.End, from: "wait").Steps.Skip(1),
            ],
        };

        await AssertPausesAsync(PlanAnswer, Source, flow, "step 'wait' has recorded no answer on flow run", lever: FlowRunLevers.AnswerReadAgain("derive", "wait"));
    }

    /// <summary>
    /// <paramref name="flow"/> with its derive step also routing the verdict <c>failed</c> to <paramref name="onFailed"/>,
    /// so a list the step refuses answers failed rather than pausing.
    /// </summary>
    private static Flow RoutingFailed(Flow flow, string onFailed = Flow.Pause) => flow with
    {
        Steps =
        [
            .. flow.Steps.Select(step => step.Name == "derive"
                ? step with
                {
                    Transitions =
                    [
                        .. step.Transitions,
                        new FlowTransition { Field = "verdict", Value = FlowValue.Of(SystemStepAnswer.FailedVerdict), VisitCap = 3, Target = onFailed },
                    ],
                }
                : step),
        ],
    };

    /// <summary>Every refusal a different list could pass, from the answer as a whole to an entry's fields and blockers.</summary>
    public static TheoryData<string, string> RefusedLists()
    {
        TheoryData<string, string> all = [];
        foreach (TheoryData<string, string> refused in new[] { RefusedAnswers(), RefusedFields(), RefusedBlockers() })
        {
            foreach (object[] row in refused)
            {
                all.Add((string)row[0], (string)row[1]);
            }
        }

        return all;
    }

    [Theory]
    [MemberData(nameof(RefusedLists))]
    public async Task A_list_the_step_refuses_in_a_flow_routing_failed_answers_failed_with_the_reason_a_pause_would_carry_and_creates_no_parcel(string answer, string refusal)
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp, answer);
        using var client = new DaemonClient(temp.Home);
        (_, Guid flowRunId) = await StartedAsync(daemon, client, RoutingFailed(Split(Flow.End)));

        FlowRunView paused = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "paused");

        Assert.Equal(["plan", "derive"], paused.Steps.Select(s => s.Step));
        JsonElement result = paused.Steps[^1].Result ?? throw new InvalidOperationException("The derive step recorded no result.");
        Assert.Equal(SystemStepAnswer.FailedVerdict, result.GetProperty(SystemStepAnswer.Verdict).GetString());
        Assert.StartsWith($"Step 'derive' could not derive parcels: {refusal}", result.GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.Single(CourierParcels.Without(await daemon.Services.GetRequiredService<ParcelService>().ListAsync(Principal.LocalOwner, Project, None)));

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_refused_list_routed_back_to_the_step_that_wrote_it_derives_from_the_corrected_answer()
    {
        const string refused = """{"verdict":"done","parcels":[{"type":"piece","title":"Fine"},{"type":"piece"}]}""";
        const string corrected = """{"verdict":"done","parcels":[{"type":"piece","title":"Fine"},{"type":"piece","title":"Fixed"}]}""";
        const string reason = "Step 'derive' could not derive parcels: entry 2 of the answer of step 'plan' has no string 'title'.";
        using var temp = new TemporaryHome();
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["build"] =
            [
                new ScriptEntry(refused, "/transcripts/1.jsonl", Scripts.Usage(1)),
                new ScriptEntry(corrected, "/transcripts/2.jsonl", Scripts.Usage(2)),
            ],
        });
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await Publishing.TypeAsync(daemon, Project, Piece);
        await Publishing.TypeAsync(daemon, Project, Source);
        using var client = new DaemonClient(temp.Home);
        Flow split = RoutingFailed(Split(Flow.End), onFailed: "plan");
        Flow retried = split with
        {
            Accepts = [Source.Name],
            SpawnCap = 2,
            Steps = [split.Steps[0] with { Transitions = [new FlowTransition { Field = "verdict", Value = FlowValue.Of("done"), VisitCap = 2, Target = "derive" }] }, split.Steps[1]],
        };
        (_, Guid flowRunId) = await StartedAsync(daemon, client, retried);

        FlowRunView ended = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "ended");

        Assert.Equal(["plan", "derive", "plan", "derive"], ended.Steps.Select(s => s.Step));
        JsonElement failed = ended.Steps[1].Result ?? throw new InvalidOperationException("The first derive visit recorded no result.");
        Assert.Equal(SystemStepAnswer.FailedVerdict, failed.GetProperty(SystemStepAnswer.Verdict).GetString());
        Assert.Equal(reason, failed.GetProperty("reason").GetString());
        Assert.Contains($"reason={reason}", FlowRunRendering.Step(ended.Steps[1]), StringComparison.Ordinal);
        IReadOnlyList<Guid> ids = ParcelIdsOf(ended.Steps[3].Result);
        ParcelService parcels = daemon.Services.GetRequiredService<ParcelService>();
        IReadOnlyList<Parcel> derived = await ShowAllAsync(parcels, ids);
        Assert.Equal(["Fine", "Fixed"], derived.Select(p => p.Title));
        Assert.Equal(
            [DeriveParcelsSystemStep.OriginOf(flowRunId, "plan", 2, 1), DeriveParcelsSystemStep.OriginOf(flowRunId, "plan", 2, 2)],
            derived.Select(p => p.Origin));
        // the refused answer's valid first entry created nothing: only the flow run's own parcel and the two derived
        Assert.Equal(3, CourierParcels.Without(await parcels.ListAsync(Principal.LocalOwner, Project, None)).Count);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task An_entry_naming_a_derivable_type_the_project_does_not_resolve_pauses_in_a_flow_routing_failed()
    {
        await AssertPausesAsync(
            """{"verdict":"done","parcels":[{"type":"piece","title":"Fine"},{"type":"ghost","title":"Boo"}]}""",
            Haunted,
            RoutingFailed(Split(Flow.End)),
            "entry 2 of the answer of step 'plan' names the type 'ghost', which project 'alpha' resolves no parcel type of.");
    }

    [Fact]
    public async Task A_parcel_whose_type_declares_no_derive_list_pauses_in_a_flow_routing_failed()
    {
        await AssertPausesAsync(
            PlanAnswer,
            Barren,
            RoutingFailed(Split(Flow.End)),
            "entry 1 of the answer of step 'plan' names the type 'piece', which the flow run's parcel's type 'barren' does not list as one it may derive; it declares no type it may derive.");
    }

    [Fact]
    public async Task A_parcel_that_keeps_an_earlier_type_version_pauses_with_its_lever_in_a_flow_routing_failed()
    {
        ParcelType before = Source with { Name = "elder", Derives = [] };
        ParcelType after = before with { Derives = ["piece"] };
        Flow flow = RoutingFailed(Split(Flow.End)) with { Accepts = [before.Name] };
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp);
        using var client = new DaemonClient(temp.Home);
        await Publishing.TypeAsync(daemon, Project, before);
        await Publishing.FlowAsync(daemon, Project, flow);
        ParcelView elder = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, before.Name, "Split me", null), None);
        await Publishing.TypeAsync(daemon, Project, after);
        FlowRunView started = await FlowRunDriver.StartAsync(client, Project, elder.Id, flow.Name);

        FlowRunView paused = await FlowRunDriver.UntilAsync(client, Project, started.Id, "paused");

        Assert.Equal("derive", paused.CurrentStep);
        Assert.Null(paused.Steps[^1].Result);
        Assert.StartsWith(
            "Step 'derive' could not derive parcels: entry 1 of the answer of step 'plan' names the type 'piece', which the flow run's parcel's type 'elder' ",
            paused.PauseReason,
            StringComparison.Ordinal);
        Assert.Equal(FlowRunLevers.TypeVersionKept(before.Name, elder.Id), paused.Lever);
        Assert.Single(CourierParcels.Without(await daemon.Services.GetRequiredService<ParcelService>().ListAsync(Principal.LocalOwner, Project, None)));

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_from_step_with_no_recorded_answer_pauses_in_a_flow_routing_failed()
    {
        Flow flow = Split(Flow.End, from: "wait") with
        {
            Steps =
            [
                new FlowStep
                {
                    Name = "wait",
                    SystemStep = CoreSystemSteps.Timer,
                    Arguments = new Dictionary<string, JsonElement> { [TimerSystemStep.SecondsArgument] = FlowValue.Of(0) },
                    Transitions = [new FlowTransition { Field = "verdict", Value = FlowValue.Of("done"), VisitCap = 1, Target = "derive" }],
                },
                .. Split(Flow.End, from: "wait").Steps.Skip(1),
            ],
        };

        await AssertPausesAsync(
            PlanAnswer, Source, RoutingFailed(flow, onFailed: "wait"), "step 'wait' has recorded no answer on flow run", lever: FlowRunLevers.AnswerReadAgain("derive", "wait"));
    }

    private static async Task AssertPausesAsync(string answer, ParcelType type, Flow flow, string refusal, string? lever = null)
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await StartAsync(temp, answer);
        using var client = new DaemonClient(temp.Home);
        (_, Guid flowRunId) = await StartedAsync(daemon, client, flow, type);

        FlowRunView paused = await FlowRunDriver.UntilAsync(client, Project, flowRunId, "paused");

        Assert.Equal("derive", paused.CurrentStep);
        Assert.StartsWith($"Step 'derive' could not derive parcels: {refusal}", paused.PauseReason, StringComparison.Ordinal);
        string from = flow.Step("derive")?.Arguments[DeriveParcelsSystemStep.FromArgument].GetString() ?? string.Empty;
        Assert.Equal(lever ?? FlowRunLevers.AnswerReadAgain("derive", from), paused.Lever);
        Assert.Null(paused.Steps[^1].Result);
        // only the flow run's own parcel exists
        Assert.Single(CourierParcels.Without(await daemon.Services.GetRequiredService<ParcelService>().ListAsync(Principal.LocalOwner, Project, None)));

        await daemon.StopAsync(None);
    }

    /// <summary>A daemon whose 'build' agent answers <paramref name="answer"/> on each of its first <paramref name="spawns"/> spawns.</summary>
    /// <remarks>
    /// The project is registered with <paramref name="remotes"/> when they are given, and with the one repository
    /// <see cref="RegisteredProjects.Repo"/> otherwise.
    /// </remarks>
    private static async Task<RunningDaemon> StartAsync(TemporaryHome temp, string? answer = null, int spawns = 1, IReadOnlyList<string>? remotes = null)
    {
        var executor = new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>
        {
            ["build"] = [.. Enumerable.Range(1, spawns).Select(n => new ScriptEntry(answer ?? PlanAnswer, $"/transcripts/{n}.jsonl", Scripts.Usage(1)))],
        });
        RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, None);
        if (remotes is null)
        {
            await RegisteredProjects.AddAsync(daemon, Project, None);
        }
        else
        {
            await daemon.Services.GetRequiredService<ProjectService>().AddAsync(Principal.LocalOwner, Project, remotes, [], None);
        }

        await Publishing.TypeAsync(daemon, Project, Piece);
        await Publishing.TypeAsync(daemon, Project, Source);
        await Publishing.TypeAsync(daemon, Project, Haunted);
        await Publishing.TypeAsync(daemon, Project, Barren);
        return daemon;
    }

    private static async Task<(ParcelView Source, Guid FlowRunId)> StartedAsync(RunningDaemon daemon, DaemonClient client, Flow flow, ParcelType? type = null)
    {
        await Publishing.FlowAsync(daemon, Project, flow);
        ParcelView source = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, (type ?? Source).Name, "Split me", null), None);
        FlowRunView started = await FlowRunDriver.StartAsync(client, Project, source.Id, flow.Name);
        return (source, started.Id);
    }

    private static FlowRunService FlowRunsOf(RunningDaemon daemon) => new(daemon.Services.GetRequiredService<IDocumentStore>(), TimeProvider.System);

    private static IReadOnlyList<Guid> ParcelIdsOf(JsonElement? result)
    {
        JsonElement document = result ?? throw new InvalidOperationException("The step recorded no result.");
        Assert.Equal(SystemStepAnswer.DoneVerdict, document.GetProperty(SystemStepAnswer.Verdict).GetString());
        return [.. document.GetProperty(DeriveParcelsSystemStep.ParcelIdsMember).EnumerateArray().Select(id => Guid.Parse(id.GetString() ?? string.Empty))];
    }

    private static async Task<IReadOnlyList<Parcel>> ShowAllAsync(ParcelService parcels, IReadOnlyList<Guid> ids)
    {
        List<Parcel> shown = [];
        foreach (Guid id in ids)
        {
            shown.Add(await parcels.ShowAsync(Principal.LocalOwner, Project, id, None) ?? throw new InvalidOperationException($"No parcel {id}."));
        }

        return shown;
    }

    private static async Task<IReadOnlyList<long>> StreamVersionsAsync(RunningDaemon daemon, IReadOnlyList<Guid> ids)
    {
        await using IQuerySession session = daemon.Services.GetRequiredService<IDocumentStore>().QuerySession(Project);
        List<long> versions = [];
        foreach (Guid id in ids)
        {
            versions.Add((await session.Events.FetchStreamStateAsync(id, None))?.Version ?? 0);
        }

        return versions;
    }
}
