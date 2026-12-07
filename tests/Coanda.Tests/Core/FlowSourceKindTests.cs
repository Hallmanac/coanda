using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Coanda.Core;
using Coanda.Core.Definitions;
using Coanda.Core.Definitions.Events;
using Coanda.Core.Flows;

namespace Coanda.Tests.Core;

/// <summary>
/// Besides a step of its own flow, an agent step's source can name a step of a named flow, the open
/// parcels of a named type, or the parcel's origin; a flow whose sources name only steps keeps its
/// content and hash.
/// </summary>
public sealed class FlowSourceKindTests
{
    private static readonly IReadOnlySet<string> Known = new HashSet<string> { "do-thing" };

    private static FlowTransition On(string verdict, string target) =>
        new() { Field = "verdict", Value = FlowValue.Of(verdict), VisitCap = 2, Target = target };

    private static FlowSource From(string step) => new() { Step = step };

    private static FlowSource FromFlow(string flow, string step) => new() { Flow = flow, Step = step };

    private static FlowSource OfType(string type) => new() { Type = type };

    private static readonly FlowSource TheOrigin = new() { Origin = true };

    private static Flow With(IReadOnlyList<FlowSource> judgeSources) => new()
    {
        Name = "sample",
        Accepts = ["task"],
        Outcome = "thing-done",
        Budget = 1m,
        SpawnCap = 2,
        Steps =
        [
            new FlowStep { Name = "act", SystemStep = "do-thing", Transitions = [On("done", "judge")] },
            new FlowStep { Name = "judge", Agent = "an-agent", AnswerSchema = "a-schema", Sources = judgeSources, Transitions = [On("done", Flow.End)] },
        ],
    };

    private static readonly FlowSource[] EveryKind = [From("act"), FromFlow("review", "verdict-step"), OfType("decision"), TheOrigin];

    private static DefinitionDrafted Drafted(Flow flow) => DefinitionDecider.Draft(
        DefinitionKind.Flow, flow.Name, DefinitionScope.Project, "alpha", 0,
        Flow.CanonicalJson(flow), flow.Hash, null, "brian", DateTimeOffset.UnixEpoch, knownSystemSteps: Known);

    /// <summary>The flow's content with the judge step's sources replaced by the given JSON array.</summary>
    private static string WithSourcesJson(string sources)
    {
        JsonNode node = JsonNode.Parse(Flow.CanonicalJson(With([From("act")]))) ?? throw new InvalidOperationException("The flow wrote nothing.");
        JsonNode judge = node["Steps"]?[1] ?? throw new InvalidOperationException("The flow has no judge step.");
        judge["Sources"] = JsonNode.Parse(sources);
        return node.ToJsonString();
    }

    private static string Refusal(string sources) =>
        Assert.Throws<DomainException>(() => Flow.FromJson(WithSourcesJson(sources)).Validate(Known)).Message;

    [Fact]
    public void A_step_declaring_one_source_of_each_kind_validates_drafts_and_reads_back_with_the_same_sources_order_and_hash()
    {
        Flow declared = With(EveryKind);

        declared.Validate(Known);
        Assert.Equal(declared.Hash, Drafted(declared).ContentHash);

        string content = Flow.CanonicalJson(declared);
        Flow read = Flow.FromJson(content);
        Assert.Equal(EveryKind, read.Steps[1].Sources);
        Assert.Equal(declared.Hash, read.Hash);
        Assert.Equal(content, Flow.CanonicalJson(read));

        JsonArray sources = JsonNode.Parse(content)?["Steps"]?[1]?["Sources"]?.AsArray() ?? throw new InvalidOperationException("No sources were written.");
        Assert.Equal(
            ["""{"Step":"act"}""", """{"Flow":"review","Step":"verdict-step"}""", """{"Type":"decision"}""", """{"Origin":true}"""],
            sources.Select(source => source?.ToJsonString()));
    }

    [Fact]
    public void A_flow_whose_sources_name_a_step_a_named_flow_a_type_and_the_origin_keeps_the_hash_it_had_before_session_sources()
    {
        Assert.Equal("8fa3c0c6fbb615b6", With(EveryKind).Hash);
        Assert.Equal("9bc3cf903cac85dc", With([From("act"), OfType("decision", 7)]).Hash);
    }

    [Fact]
    public void A_flow_whose_sources_name_no_derived_source_keeps_the_content_and_hash_it_had_before_derived_sources()
    {
        Flow flow = With([From("act"), FromFlow("review", "verdict-step"), OfType("decision"), OfType("lesson", 7), TheOrigin]);
        string content = Flow.CanonicalJson(flow);

        Assert.Equal("e31824ecce955cb2", flow.Hash);
        Assert.Equal("D18866222B06DEACC050219358697990EB3F5216DE7B6A4FAF3C955FF9C4D61A", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content.ReplaceLineEndings("\n")))));
        Assert.Equal(
            """[{"Step":"act"},{"Flow":"review","Step":"verdict-step"},{"Type":"decision"},{"Type":"lesson","Limit":7},{"Origin":true}]""",
            JsonNode.Parse(content)?["Steps"]?[1]?["Sources"]?.ToJsonString());
    }

    private static FlowSource OfSession(string flowRunField, string stepField) =>
        new() { Session = new SessionSource { FlowRunField = flowRunField, StepField = stepField } };

    [Fact]
    public void A_session_source_validates_drafts_and_reads_back_with_the_same_fields_and_hash()
    {
        Flow declared = With([.. EveryKind, OfSession("flow-run", "step")]);

        declared.Validate(Known);
        Assert.Equal(declared.Hash, Drafted(declared).ContentHash);

        string content = Flow.CanonicalJson(declared);
        Flow read = Flow.FromJson(content);
        Assert.Equal(declared.Steps[1].Sources, read.Steps[1].Sources);
        Assert.Equal(declared.Hash, read.Hash);
        Assert.Equal(content, Flow.CanonicalJson(read));
        Assert.Equal(
            """{"Session":{"FlowRunField":"flow-run","StepField":"step"}}""",
            JsonNode.Parse(content)?["Steps"]?[1]?["Sources"]?[4]?.ToJsonString());
    }

    [Fact]
    public void Session_sources_hash_apart_from_none_and_from_each_other_by_either_field()
    {
        string[] hashes =
        [
            With(EveryKind).Hash,
            With([.. EveryKind, OfSession("flow-run", "step")]).Hash,
            With([.. EveryKind, OfSession("run", "step")]).Hash,
            With([.. EveryKind, OfSession("flow-run", "named-step")]).Hash,
            With([.. EveryKind, OfSession("step", "flow-run")]).Hash,
        ];

        Assert.Equal(hashes.Length, hashes.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void A_session_source_member_the_shape_does_not_define_is_refused_by_the_reader()
    {
        Assert.Contains("Flow", Assert.Throws<DomainException>(() => Flow.FromJson(WithSourcesJson("""[{"Session":{"FlowRunField":"run","StepField":"step","Flow":"f"}}]"""))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_step_source_of_the_shipped_build_flow_holds_the_one_member_step_and_every_type_source_its_type_and_any_limit()
    {
        JsonNode node = JsonNode.Parse(Flow.CanonicalJson(SoftwareFlows.Build)) ?? throw new InvalidOperationException("The flow wrote nothing.");
        JsonObject[] sources = [.. (node["Steps"]?.AsArray() ?? []).SelectMany(step => step?["Sources"]?.AsArray() ?? []).Select(source => source?.AsObject() ?? throw new InvalidOperationException("A null source."))];
        JsonObject[] steps = [.. sources.Where(source => source.ContainsKey("Step"))];
        JsonObject[] types = [.. sources.Where(source => !source.ContainsKey("Step"))];

        Assert.NotEmpty(steps);
        Assert.All(steps, source => Assert.Equal(["Step"], source.Select(member => member.Key)));
        // the decision sources declare their limit and the lesson sources none, so each writes only what it sets
        Assert.NotEmpty(types);
        Assert.All(types, source => Assert.Equal(
            source["Type"]?.GetValue<string>() == "decision" ? ["Type", "Limit"] : ["Type"],
            source.Select(member => member.Key)));
    }

    [Fact]
    public void Sources_that_differ_only_in_kind_or_name_hash_differently()
    {
        (Flow, Flow)[] pairs =
        [
            (With([From("act")]), With([FromFlow("sample", "act")])),
            (With([FromFlow("review", "act")]), With([FromFlow("audit", "act")])),
            (With([FromFlow("review", "act")]), With([FromFlow("review", "judge")])),
            (With([OfType("decision")]), With([OfType("lesson")])),
            (With([TheOrigin]), With([])),
        ];

        Assert.All(pairs, pair => Assert.NotEqual(pair.Item1.Hash, pair.Item2.Hash));
    }

    [Fact]
    public void A_named_flows_source_may_name_its_own_flow_and_the_declaring_step_beside_a_step_source_of_the_same_step()
    {
        Flow flow = With([From("act"), FromFlow("sample", "act"), FromFlow("sample", "judge"), FromFlow("sample", "nowhere")]);

        flow.Validate(Known);
        Assert.Equal(flow.Hash, Drafted(flow).ContentHash);
    }

    [Fact]
    public void A_flow_or_type_no_definition_defines_is_still_accepted_when_drafted()
    {
        Flow flow = With([FromFlow("no-such-flow", "no-such-step"), OfType("no-such-type")]);

        Assert.Equal(flow.Hash, Drafted(flow).ContentHash);
    }

    private const string NoKind =
        "which names no kind; a source names a step of the flow (Step), a step of a named flow (Flow and Step), the open parcels of a type (Type), the parcel's origin (Origin true), the parcels this flow run derived (Derived true), or the kept session of an agent step two of the parcel's fields name (Session with FlowRunField and StepField).";

    private const string MoreThanOne = "which names more than one kind; a source names one of a step, a flow and its step, a type, the origin, the derived parcels, or a session.";

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"Step":null}""")]
    [InlineData("""{"Step":""}""")]
    [InlineData("""{"Step":" "}""")]
    [InlineData("""{"Origin":false}""")]
    [InlineData("""{"Type":null}""")]
    [InlineData("""{"Derived":false}""")]
    [InlineData("""{"Derived":null}""")]
    [InlineData("""{"Derived":false,"Limit":5}""")]
    public void A_source_naming_no_kind_is_refused_naming_the_flow_the_step_and_its_position(string source)
    {
        Assert.Equal($"Agent step 'judge' of flow 'sample' declares source 2, {NoKind}", Refusal($"[{{\"Step\":\"act\"}},{source}]"));
    }

    [Theory]
    [InlineData("""{"Type":"t","Flow":"f"}""")]
    [InlineData("""{"Type":"t","Step":"act"}""")]
    [InlineData("""{"Type":"t","Origin":true}""")]
    [InlineData("""{"Type":"t","Flow":"f","Step":"s"}""")]
    [InlineData("""{"Origin":true,"Flow":"f"}""")]
    [InlineData("""{"Origin":true,"Step":"act"}""")]
    [InlineData("""{"Origin":true,"Flow":"f","Step":"s"}""")]
    [InlineData("""{"Session":{"FlowRunField":"run","StepField":"step"},"Step":"act"}""")]
    [InlineData("""{"Session":{"FlowRunField":"run","StepField":"step"},"Flow":"f","Step":"s"}""")]
    [InlineData("""{"Session":{"FlowRunField":"run","StepField":"step"},"Flow":"f"}""")]
    [InlineData("""{"Session":{"FlowRunField":"run","StepField":"step"},"Type":"t"}""")]
    [InlineData("""{"Session":{"FlowRunField":"run","StepField":"step"},"Origin":true}""")]
    [InlineData("""{"Derived":true,"Step":"act"}""")]
    [InlineData("""{"Derived":true,"Flow":"f","Step":"s"}""")]
    [InlineData("""{"Derived":true,"Flow":"f"}""")]
    [InlineData("""{"Derived":true,"Type":"t"}""")]
    [InlineData("""{"Derived":true,"Type":"t","Limit":5}""")]
    [InlineData("""{"Derived":true,"Origin":true}""")]
    [InlineData("""{"Derived":false,"Origin":true}""")]
    [InlineData("""{"Derived":true,"Session":{"FlowRunField":"run","StepField":"step"}}""")]
    public void A_source_naming_more_than_one_kind_is_refused_naming_the_flow_the_step_and_its_position(string source)
    {
        Assert.Equal($"Agent step 'judge' of flow 'sample' declares source 2, {MoreThanOne}", Refusal($"[{{\"Step\":\"act\"}},{source}]"));
    }

    [Theory]
    [InlineData("""{"Flow":"review"}""")]
    [InlineData("""{"Flow":"review","Step":null}""")]
    public void A_source_naming_a_flow_and_no_step_is_refused_naming_the_flow_the_step_and_its_position(string source)
    {
        Assert.Equal(
            "Agent step 'judge' of flow 'sample' declares source 1, which names the flow 'review' and no step; a source naming a flow names the step of it whose latest recording on the parcel its context carries.",
            Refusal($"[{source}]"));
    }

    [Theory]
    [InlineData("""{"Flow":"","Step":"act"}""", "flow", "")]
    [InlineData("""{"Flow":"re view","Step":"act"}""", "flow", "re view")]
    [InlineData("""{"Flow":"review","Step":""}""", "step", "")]
    [InlineData("""{"Flow":"review","Step":"a.b"}""", "step", "a.b")]
    [InlineData("""{"Type":""}""", "type", "")]
    [InlineData("""{"Type":"de/cision"}""", "type", "de/cision")]
    [InlineData("""{"Session":{"FlowRunField":"","StepField":"step"}}""", "flow run field", "")]
    [InlineData("""{"Session":{"FlowRunField":null,"StepField":"step"}}""", "flow run field", "")]
    [InlineData("""{"Session":{"StepField":"step"}}""", "flow run field", "")]
    [InlineData("""{"Session":{"FlowRunField":"flow run","StepField":"step"}}""", "flow run field", "flow run")]
    [InlineData("""{"Session":{"FlowRunField":"run","StepField":""}}""", "step field", "")]
    [InlineData("""{"Session":{"FlowRunField":"run"}}""", "step field", "")]
    [InlineData("""{"Session":{"FlowRunField":"run","StepField":"a.b"}}""", "step field", "a.b")]
    public void A_name_that_is_not_plain_is_refused_naming_the_flow_the_step_and_its_position(string source, string what, string name)
    {
        Assert.Equal(
            $"Agent step 'judge' of flow 'sample' declares source 2 naming the {what} '{name}'; a {what}'s name in a source is plain: letters, digits, hyphens, and underscores, and not empty.",
            Refusal($"[{{\"Step\":\"act\"}},{source}]"));
    }

    [Theory]
    [InlineData("""{"Flow":"review","Step":"act"}""")]
    [InlineData("""{"Type":"decision"}""")]
    [InlineData("""{"Origin":true}""")]
    [InlineData("""{"Session":{"FlowRunField":"run","StepField":"step"}}""")]
    public void A_source_of_a_new_kind_declared_twice_is_refused_naming_the_flow_the_step_and_the_second_position(string source)
    {
        Assert.Equal(
            "Agent step 'judge' of flow 'sample' declares source 3, which is the same as an earlier source; a step declares each source once.",
            Refusal($"[{source},{{\"Step\":\"act\"}},{source}]"));
    }

    [Fact]
    public void New_kind_sources_are_the_same_only_when_their_names_match_ordinally()
    {
        With([FromFlow("review", "act"), FromFlow("Review", "act"), FromFlow("review", "Act"), OfType("decision"), OfType("Decision")]).Validate(Known);
    }

    [Theory]
    [InlineData("""{"Flow":"review","Step":"act"}""")]
    [InlineData("""{"Type":"decision"}""")]
    [InlineData("""{"Origin":true}""")]
    [InlineData("""{"Session":{"FlowRunField":"run","StepField":"step"}}""")]
    [InlineData("""{"Derived":true}""")]
    public void A_system_step_declaring_a_source_of_a_new_kind_is_refused_as_before(string source)
    {
        JsonNode node = JsonNode.Parse(Flow.CanonicalJson(With([]))) ?? throw new InvalidOperationException("The flow wrote nothing.");
        JsonNode act = node["Steps"]?[0] ?? throw new InvalidOperationException("The flow has no act step.");
        act["Sources"] = JsonNode.Parse($"[{source}]");

        DomainException exception = Assert.Throws<DomainException>(() => Flow.FromJson(node.ToJsonString()).Validate(Known));
        Assert.Equal("System step 'act' of flow 'sample' declares sources; only an agent step declares the sources its context carries.", exception.Message);
    }

    private static FlowSource OfType(string type, int limit) => new() { Type = type, Limit = limit };

    /// <summary>The refusal drafting the flow with the judge step's sources replaced by the given JSON array meets.</summary>
    private static string DraftRefusal(string sources) => Assert.Throws<DomainException>(() => DefinitionDecider.Draft(
        DefinitionKind.Flow, "sample", DefinitionScope.Project, "alpha", 0,
        WithSourcesJson(sources), "hash", null, "brian", DateTimeOffset.UnixEpoch, knownSystemSteps: Known)).Message;

    [Theory]
    [InlineData(1)]
    [InlineData(FlowSource.LimitCeiling)]
    public void A_type_source_declaring_a_limit_drafts_and_reads_back_with_the_same_limit_and_hash(int limit)
    {
        Flow declared = With([From("act"), OfType("decision", limit)]);

        declared.Validate(Known);
        Assert.Equal(declared.Hash, Drafted(declared).ContentHash);

        string content = Flow.CanonicalJson(declared);
        Flow read = Flow.FromJson(content);
        Assert.Equal(limit, read.Steps[1].Sources[1].Limit);
        Assert.Equal(declared.Hash, read.Hash);
        Assert.Equal(content, Flow.CanonicalJson(read));
        Assert.Equal(
            $$"""{"Type":"decision","Limit":{{limit}}}""",
            JsonNode.Parse(content)?["Steps"]?[1]?["Sources"]?[1]?.ToJsonString());
    }

    [Fact]
    public void A_type_source_declaring_a_limit_hashes_differently_from_the_same_source_without_one_and_from_another_limit()
    {
        Assert.NotEqual(With([OfType("decision")]).Hash, With([OfType("decision", 50)]).Hash);
        Assert.NotEqual(With([OfType("decision", 50)]).Hash, With([OfType("decision", 100)]).Hash);
    }

    [Fact]
    public void A_type_source_declaring_no_limit_writes_no_limit_member()
    {
        Assert.Equal(
            """{"Type":"decision"}""",
            JsonNode.Parse(Flow.CanonicalJson(With([OfType("decision")])))?["Steps"]?[1]?["Sources"]?[0]?.ToJsonString());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(FlowSource.LimitCeiling + 1)]
    [InlineData(200)]
    public void Drafting_a_type_source_with_a_limit_outside_one_to_the_ceiling_is_refused_naming_the_step_the_position_and_the_rule(int limit)
    {
        Assert.Equal(
            $"Agent step 'judge' of flow 'sample' declares source 2, which declares the limit {limit}; a type source's limit is a whole number from 1 to 100.",
            DraftRefusal($$"""[{"Step":"act"},{"Type":"decision","Limit":{{limit}}}]"""));
    }

    [Theory]
    [InlineData("""{"Step":"act","Limit":5}""")]
    [InlineData("""{"Flow":"review","Step":"act","Limit":5}""")]
    [InlineData("""{"Origin":true,"Limit":5}""")]
    [InlineData("""{"Session":{"FlowRunField":"run","StepField":"step"},"Limit":5}""")]
    public void Drafting_a_source_of_another_kind_declaring_a_limit_is_refused_naming_the_step_the_position_and_the_rule(string source)
    {
        Assert.Equal(
            "Agent step 'judge' of flow 'sample' declares source 2, which declares the limit 5 on a source that is neither a type source nor a derived source; only a type source or a derived source declares how many parcels it lists.",
            DraftRefusal($"[{{\"Type\":\"lesson\"}},{source}]"));
    }

    private static readonly FlowSource TheDerived = new() { Derived = true };

    private static FlowSource DerivedWithin(int limit) => new() { Derived = true, Limit = limit };

    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(FlowSource.LimitCeiling)]
    public void A_derived_source_alone_or_with_a_limit_drafts_and_reads_back_with_the_same_sources_and_hash(int? limit)
    {
        FlowSource derived = limit is { } declared ? DerivedWithin(declared) : TheDerived;
        Flow flow = With([.. EveryKind, derived]);

        flow.Validate(Known);
        Assert.Equal(flow.Hash, Drafted(flow).ContentHash);

        string content = Flow.CanonicalJson(flow);
        Flow read = Flow.FromJson(content);
        Assert.Equal(flow.Steps[1].Sources, read.Steps[1].Sources);
        Assert.Equal(flow.Hash, read.Hash);
        Assert.Equal(content, Flow.CanonicalJson(read));
        Assert.Equal(
            limit is { } written ? $$"""{"Derived":true,"Limit":{{written}}}""" : """{"Derived":true}""",
            JsonNode.Parse(content)?["Steps"]?[1]?["Sources"]?[4]?.ToJsonString());
    }

    [Fact]
    public void A_derived_source_hashes_apart_from_none_and_from_the_same_source_with_another_limit_or_none()
    {
        string[] hashes =
        [
            With(EveryKind).Hash,
            With([.. EveryKind, TheDerived]).Hash,
            With([.. EveryKind, DerivedWithin(5)]).Hash,
            With([.. EveryKind, DerivedWithin(6)]).Hash,
            With([.. EveryKind, DerivedWithin(FlowSource.DefaultLimit)]).Hash,
        ];

        Assert.Equal(hashes.Length, hashes.Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [InlineData("""{"Derived":true}""", """{"Derived":true}""")]
    [InlineData("""{"Derived":true}""", """{"Derived":true,"Limit":5}""")]
    [InlineData("""{"Derived":true,"Limit":5}""", """{"Derived":true,"Limit":5}""")]
    public void A_second_derived_source_on_one_step_is_refused_naming_its_position(string first, string second)
    {
        Assert.Equal(
            "Agent step 'judge' of flow 'sample' declares source 3, which is a second derived source; a step declares the derived source once.",
            DraftRefusal($"[{first},{{\"Step\":\"act\"}},{second}]"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(FlowSource.LimitCeiling + 1)]
    public void Drafting_a_derived_source_with_a_limit_outside_one_to_the_ceiling_is_refused_naming_the_step_the_position_and_the_rule(int limit)
    {
        Assert.Equal(
            $"Agent step 'judge' of flow 'sample' declares source 2, which declares the limit {limit}; a derived source's limit is a whole number from 1 to 100.",
            DraftRefusal($$"""[{"Step":"act"},{"Derived":true,"Limit":{{limit}}}]"""));
    }
}
