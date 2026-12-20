using System.Text.Json;
using Coanda.Core;
using Coanda.Core.Agents;

namespace Coanda.Tests.Core;

public sealed class AnswerValidatorTests
{
    public static TheoryData<string, string[]> Verdicts => new()
    {
        { "build", ["done", "blocked"] },
        { "review", ["clean", "not-clean"] },
        { "fix", ["done", "blocked"] },
        { "discovery", ["derive", "carry-forward"] },
    };

    [Fact]
    public void The_catalog_holds_exactly_the_four_shipped_schemas()
    {
        Assert.Equal(["build", "review", "fix", "discovery"], NameOnlyAnswerSchemas.Names);
    }

    [Theory]
    [MemberData(nameof(Verdicts))]
    public void Each_schema_requires_a_string_verdict_with_exactly_its_values(string name, string[] verdicts)
    {
        AnswerSchema schema = Named(name);
        Assert.Equal(verdicts, schema.Verdicts);

        using JsonDocument document = JsonDocument.Parse(schema.Document);
        Assert.Contains("verdict", document.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()));
        JsonElement verdict = document.RootElement.GetProperty("properties").GetProperty("verdict");
        Assert.Equal("string", verdict.GetProperty("type").GetString());
        Assert.Equal(verdicts, verdict.GetProperty("enum").EnumerateArray().Select(e => e.GetString()));
    }

    [Theory]
    [MemberData(nameof(Verdicts))]
    public void A_valid_document_passes_for_each_verdict_value(string name, string[] verdicts)
    {
        foreach (string verdict in verdicts)
        {
            Assert.True(AnswerValidator.Validate(Named(name), $$"""{"verdict":"{{verdict}}","summary":"All set."}""").IsValid, verdict);
            Assert.True(AnswerValidator.Validate(Named(name), $$"""{"verdict":"{{verdict}}"}""").IsValid, verdict);
        }
    }

    [Theory]
    [MemberData(nameof(Verdicts))]
    public void A_verdict_outside_the_set_fails(string name, string[] _)
    {
        AnswerValidation outcome = AnswerValidator.Validate(Named(name), """{"verdict":"maybe"}""");

        Assert.False(outcome.IsValid);
        Assert.NotEmpty(outcome.Failures);
        Assert.False(AnswerValidator.Validate(Named(name), """{"verdict":"Done "}""").IsValid);
        Assert.False(AnswerValidator.Validate(Named(name), """{"verdict":3}""").IsValid);
    }

    [Theory]
    [MemberData(nameof(Verdicts))]
    public void A_document_with_no_verdict_fails(string name, string[] _)
    {
        Assert.False(AnswerValidator.Validate(Named(name), """{"summary":"Nothing decided."}""").IsValid);
        Assert.False(AnswerValidator.Validate(Named(name), "{}").IsValid);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("")]
    [InlineData("{'verdict':'done'}")]
    [InlineData("""{"verdict":"done"} trailing""")]
    [InlineData("""{"verdict":"done",}""")]
    public void A_document_that_is_not_json_is_reported_invalid_not_thrown(string document)
    {
        AnswerValidation outcome = AnswerValidator.Validate(Named("build"), document);

        Assert.False(outcome.IsValid);
        Assert.Contains("not a JSON document", Assert.Single(outcome.Failures), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"verdict":"done","summary":"a","summary":"b"}""", "summary")]
    [InlineData("""{"verdict":"done","note":{"deep":[{"inner":1,"inner":2}]}}""", "inner")]
    [InlineData("""{"verdict":"done","summary":"a","summ\u0061ry":"b"}""", "summary")]
    [InlineData("""{"verdict":"done","an-overly-long-member":1,"an-overly-long-member":2}""", "an-overly-long-")]
    public void A_document_repeating_a_member_name_at_any_depth_fails_naming_it_whatever_the_schema_allows(string document, string named)
    {
        AnswerValidation outcome = AnswerValidator.Validate(Named("build"), document);

        Assert.False(outcome.IsValid);
        Assert.Contains(named, Assert.Single(outcome.Failures), StringComparison.Ordinal);
    }

    [Fact]
    public void Names_that_differ_only_in_case_are_not_a_repeat()
    {
        Assert.True(AnswerValidator.Validate(Named("build"), """{"verdict":"done","summary":"a","Summary":"b"}""").IsValid);
    }

    [Fact]
    public void A_document_that_is_not_json_and_repeats_a_name_keeps_the_not_json_refusal()
    {
        AnswerValidation outcome = AnswerValidator.Validate(Named("build"), """{"verdict":"done","verdict":"done",}""");

        Assert.False(outcome.IsValid);
        Assert.StartsWith("The answer is not a JSON document: ", Assert.Single(outcome.Failures), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"verdict":"done","a\ud800":1}""")]
    [InlineData("""{"verdict":"done","a\udc00":1}""")]
    [InlineData("""{"verdict":"done","note":{"deep":[{"a\ud800":1}]}}""")]
    public void A_member_name_holding_an_unpaired_surrogate_escape_is_reported_invalid_not_thrown(string document)
    {
        AnswerValidation outcome = AnswerValidator.Validate(Named("build"), document);

        Assert.False(outcome.IsValid);
        Assert.StartsWith("The answer holds a member name that cannot be read as text: ", Assert.Single(outcome.Failures), StringComparison.Ordinal);
    }

    private const string UnreadableValue = "The answer holds a string value that cannot be read as text: ";

    /// <summary>A schema that accepts any object.</summary>
    private static readonly AnswerSchema Open = new("open", [], """{"type":"object"}""");

    /// <summary>The two schemas each unreadable-value case is checked against: the open one and the shipped security reviewer's.</summary>
    public static TheoryData<string> Schemas => new() { "open", "reviewer-security" };

    public static TheoryData<string, string, string> UnreadableValues
    {
        get
        {
            var data = new TheoryData<string, string, string>();
            foreach (string escape in new[] { @"\ud800", @"\udc00", @"\udc00\ud800" })
            {
                foreach (string schema in new[] { "open", "reviewer-security" })
                {
                    data.Add(schema, $$$"""{"verdict":"clean","summary":"Zebra{{{escape}}}Quokka"}""", "#/summary");
                    data.Add(schema, $$$"""{"verdict":"clean","note":{"detail":"Zebra{{{escape}}}Quokka"}}""", "#/note.detail");
                    data.Add(schema, $$$"""{"verdict":"clean","items":["fine","Zebra{{{escape}}}Quokka"]}""", "#/items[1]");
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(UnreadableValues))]
    public void A_string_value_holding_an_unpaired_surrogate_escape_at_any_depth_is_refused_naming_where_it_is_and_quoting_none_of_it(
        string schema, string document, string path)
    {
        AnswerValidation outcome = AnswerValidator.Validate(Schema(schema), document);

        Assert.False(outcome.IsValid);
        string failure = Assert.Single(outcome.Failures);
        Assert.StartsWith(UnreadableValue, failure, StringComparison.Ordinal);
        Assert.Contains(path, failure, StringComparison.Ordinal);
        Assert.DoesNotContain("Zebra", failure, StringComparison.Ordinal);
        Assert.DoesNotContain("Quokka", failure, StringComparison.Ordinal);
        Assert.DoesNotContain(failure, char.IsSurrogate);
        Assert.DoesNotContain("ud800", failure, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("udc00", failure, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [MemberData(nameof(Schemas))]
    public void Of_two_unreadable_string_values_only_the_first_in_document_order_is_named(string schema)
    {
        AnswerValidation outcome = AnswerValidator.Validate(
            Schema(schema), """{"verdict":"clean","note":{"detail":"a\ud800"},"items":["\udc00"]}""");

        string failure = Assert.Single(outcome.Failures);
        Assert.Equal($"{UnreadableValue}the value at #/note.detail holds an unpaired surrogate escape", failure);
    }

    [Fact]
    public void A_long_name_over_many_items_is_walked_in_proportion_to_the_document()
    {
        _ = AnswerValidator.Validate(Open, """{"a":[1,"\ud800"]}""");
        string name = new('a', 100_000);
        string items = string.Join(',', Enumerable.Repeat("1", 20_000));

        long before = GC.GetAllocatedBytesForCurrentThread();
        AnswerValidation valid = AnswerValidator.Validate(Open, $$"""{"{{name}}":[{{items}}]}""");
        long validBytes = GC.GetAllocatedBytesForCurrentThread() - before;

        before = GC.GetAllocatedBytesForCurrentThread();
        AnswerValidation refused = AnswerValidator.Validate(Open, $$"""{"{{name}}":[{{items}},"\ud800"]}""");
        long refusedBytes = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(valid.IsValid);
        Assert.True(validBytes < 200_000_000, $"{validBytes} bytes");
        string failure = Assert.Single(refused.Failures);
        Assert.StartsWith(UnreadableValue, failure, StringComparison.Ordinal);
        Assert.EndsWith("[20000] holds an unpaired surrogate escape", failure, StringComparison.Ordinal);
        Assert.True(refusedBytes < 200_000_000, $"{refusedBytes} bytes");
    }

    [Theory]
    [InlineData("""
        "\ud800"
        """)]
    [InlineData("""{"":"\ud800"}""")]
    public void A_value_at_the_root_or_under_an_empty_name_is_written_at_the_root(string document)
    {
        AnswerValidation outcome = AnswerValidator.Validate(Open, document);

        Assert.Equal(
            "The answer holds a string value that cannot be read as text: the value at #/ holds an unpaired surrogate escape",
            Assert.Single(outcome.Failures));
    }

    [Theory]
    [InlineData("open", """{"verdict":"clean","summary":"a\ud83d\ude00b"}""")]
    [InlineData("open", "{\"verdict\":\"clean\",\"summary\":\"a\U0001F600b\"}")]
    [InlineData("open", """{"verdict":"clean","summary":"a\\ud800b"}""")]
    [InlineData("reviewer-security", """{"verdict":"clean","summary":"a\ud83d\ude00b"}""")]
    [InlineData("reviewer-security", "{\"verdict\":\"clean\",\"summary\":\"a\U0001F600b\"}")]
    [InlineData("reviewer-security", """{"verdict":"clean","summary":"a\\ud800b"}""")]
    public void A_paired_surrogate_escape_the_raw_character_and_an_escaped_backslash_before_u_are_valid(string schema, string document)
    {
        Assert.True(AnswerValidator.Validate(Schema(schema), document).IsValid, document);
    }

    [Theory]
    [InlineData("""{"verdict":"clean","summary":"\ud800",}""", "The answer is not a JSON document: ")]
    [InlineData("""{"verdict":"clean","summary":"\ud800","summary":"b"}""", "The answer repeats a member name: ")]
    [InlineData("""{"verdict":"clean","summary":"\ud800","a\udc00":1}""", "The answer holds a member name that cannot be read as text: ")]
    [InlineData("""{"verdict":"maybe","summary":"\ud800"}""", UnreadableValue)]
    public void An_earlier_refusal_keeps_its_place_beside_an_unreadable_string_value_and_a_schema_failure_gives_way_to_it(string document, string prefix)
    {
        foreach (AnswerSchema schema in new[] { Open, Schema("reviewer-security") })
        {
            AnswerValidation outcome = AnswerValidator.Validate(schema, document);

            Assert.False(outcome.IsValid);
            Assert.StartsWith(prefix, Assert.Single(outcome.Failures), StringComparison.Ordinal);
        }
    }

    private const string TooDeep = "The answer is nested too deeply: ";

    /// <summary>The two schemas each depth case is checked against: the open one and the shipped build agent's.</summary>
    public static TheoryData<string> DepthSchemas => new() { "open", "build" };

    public static TheoryData<string, int> PastTheBound
    {
        get
        {
            var data = new TheoryData<string, int>();
            foreach (string schema in new[] { "open", "build" })
            {
                foreach (int levels in new[] { AnswerValidator.MaxDepth + 1, 62, 64 })
                {
                    data.Add(schema, levels);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(PastTheBound))]
    public void A_document_nested_past_the_bound_is_refused_with_one_failure_stating_the_bound(string schema, int levels)
    {
        string document = NestedAnswers.Build(levels);
        Assert.True(AnswerValidator.Validate(DepthSchema(schema), NestedAnswers.Build(2)).IsValid);

        AnswerValidation outcome = AnswerValidator.Validate(DepthSchema(schema), document);

        Assert.False(outcome.IsValid);
        string failure = Assert.Single(outcome.Failures);
        Assert.StartsWith(TooDeep, failure, StringComparison.Ordinal);
        Assert.Contains($"at most {AnswerValidator.MaxDepth} levels", failure, StringComparison.Ordinal);
    }

    [Fact]
    public void The_bound_sits_under_the_stores_limit_and_above_the_deepest_shipped_answer_schema()
    {
        Assert.InRange(AnswerValidator.MaxDepth, 6, 32);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_document_nested_exactly_at_the_bound_is_valid_and_one_level_past_it_is_refused(bool arrays)
    {
        AnswerValidation at = AnswerValidator.Validate(Open, NestedAnswers.Build(AnswerValidator.MaxDepth, arrays));
        AnswerValidation past = AnswerValidator.Validate(Open, NestedAnswers.Build(AnswerValidator.MaxDepth + 1, arrays));

        Assert.True(at.IsValid, string.Join(Environment.NewLine, at.Failures));
        Assert.StartsWith(TooDeep, Assert.Single(past.Failures), StringComparison.Ordinal);
    }

    [Fact]
    public void The_depth_counts_the_root_as_level_1_as_the_parser_does()
    {
        string sixtyFour = NestedAnswers.Build(64);
        string sixtyFive = NestedAnswers.Build(65);

        JsonDocument.Parse(sixtyFour).Dispose();
        Assert.ThrowsAny<JsonException>(() => JsonDocument.Parse(sixtyFive));
    }

    public static TheoryData<string, string> EarlierRefusalsPastTheBound
    {
        get
        {
            string deep = NestedAnswers.Build(AnswerValidator.MaxDepth + 1);
            string With(string members) => "{" + members + deep[1..];
            return new()
            {
                { NestedAnswers.Build(65), "The answer is not a JSON document: " },
                { deep + " trailing", "The answer is not a JSON document: " },
                { With("""
                    "summary":"a",
                    """), "The answer repeats a member name: " },
                { With("""
                    "a\udc00":1,
                    """), "The answer holds a member name that cannot be read as text: " },
                { With("""
                    "note":"\ud800",
                    """), UnreadableValue },
            };
        }
    }

    [Theory]
    [MemberData(nameof(EarlierRefusalsPastTheBound))]
    public void An_earlier_refusal_keeps_its_place_beside_a_document_nested_past_the_bound(string document, string prefix)
    {
        foreach (string schema in new[] { "open", "build" })
        {
            AnswerValidation outcome = AnswerValidator.Validate(DepthSchema(schema), document);

            Assert.False(outcome.IsValid);
            Assert.StartsWith(prefix, Assert.Single(outcome.Failures), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_document_nested_past_the_bound_that_also_fails_the_schema_gets_only_the_depth_failure()
    {
        string document = NestedAnswers.Build(AnswerValidator.MaxDepth + 1).Replace("\"done\"", "\"maybe\"", StringComparison.Ordinal);
        Assert.False(AnswerValidator.Validate(DepthSchema("build"), NestedAnswers.Build(2).Replace("\"done\"", "\"maybe\"", StringComparison.Ordinal)).IsValid);

        AnswerValidation outcome = AnswerValidator.Validate(DepthSchema("build"), document);

        Assert.StartsWith(TooDeep, Assert.Single(outcome.Failures), StringComparison.Ordinal);
    }

    [Fact]
    public void The_depth_prefix_is_its_own()
    {
        string[] others =
        [
            "The answer is not a JSON document: ",
            "The answer repeats a member name: ",
            "The answer holds a member name that cannot be read as text: ",
            UnreadableValue,
        ];

        foreach (string other in others)
        {
            Assert.False(TooDeep.StartsWith(other, StringComparison.Ordinal), other);
            Assert.False(other.StartsWith(TooDeep, StringComparison.Ordinal), other);
        }
    }

    private static AnswerSchema DepthSchema(string name) => name == "open"
        ? Open
        : SoftwareAgents.Build.ResolveAnswerSchema();

    private static AnswerSchema Schema(string name) => name == "open"
        ? Open
        : SoftwareAgents.ReviewerSecurity.ResolveAnswerSchema();

    [Fact]
    public void A_document_that_is_json_but_not_an_object_fails()
    {
        Assert.False(AnswerValidator.Validate(Named("build"), "\"done\"").IsValid);
        Assert.False(AnswerValidator.Validate(Named("build"), "[]").IsValid);
    }

    [Fact]
    public void Review_findings_must_each_carry_a_title()
    {
        Assert.True(AnswerValidator.Validate(Named("review"), """{"verdict":"not-clean","findings":[{"title":"Race","location":"a.cs:3"}]}""").IsValid);
        Assert.False(AnswerValidator.Validate(Named("review"), """{"verdict":"not-clean","findings":[{"detail":"no title"}]}""").IsValid);
    }

    [Fact]
    public void A_finding_missing_its_title_is_named_with_its_kind_and_full_path()
    {
        AnswerValidation outcome = AnswerValidator.Validate(Named("review"), """{"verdict":"not-clean","findings":[{"detail":"no title"}]}""");

        Assert.Contains(outcome.Failures, f => f.Contains("PropertyRequired") && f.Contains("#/findings[0].title"));
    }

    [Fact]
    public void Each_wrongly_typed_property_inside_a_finding_gets_its_own_line()
    {
        AnswerValidation outcome = AnswerValidator.Validate(
            Named("review"), """{"verdict":"not-clean","findings":[{"title":"ok"},{"title":3,"detail":4}]}""");

        Assert.Contains(outcome.Failures, f => f.Contains("StringExpected") && f.Contains("#/findings[1].title"));
        Assert.Contains(outcome.Failures, f => f.Contains("StringExpected") && f.Contains("#/findings[1].detail"));
    }

    [Fact]
    public void A_top_level_failure_keeps_its_text_alongside_a_nested_one()
    {
        AnswerValidation outcome = AnswerValidator.Validate(Named("review"), """{"verdict":"maybe","findings":[{"detail":"x"}]}""");

        Assert.Contains("NotInEnumeration at #/verdict", outcome.Failures);
        Assert.Contains(outcome.Failures, f => f.Contains("#/findings[0].title"));
    }

    [Fact]
    public void A_schema_refers_within_itself_through_a_json_pointer()
    {
        var schema = new AnswerSchema(
            "pointed",
            ["done"],
            """{"type":"object","required":["verdict"],"definitions":{"verdict":{"type":"string","enum":["done"]}},"properties":{"verdict":{"$ref":"#/definitions/verdict"}}}""");

        Assert.True(AnswerValidator.Validate(schema, """{"verdict":"done"}""").IsValid);
        Assert.False(AnswerValidator.Validate(schema, """{"verdict":"blocked"}""").IsValid);
    }

    [Fact]
    public void A_schema_referring_to_a_file_is_refused_and_the_file_is_not_read()
    {
        string file = Path.Combine(Path.GetTempPath(), $"coanda-answer-{Ids.New():N}.json");
        File.WriteAllText(file, """{"type":"string","enum":["done"]}""");
        try
        {
            var schema = new AnswerSchema(
                "outside", ["done"], """{"type":"object","properties":{"verdict":{"$ref":""" + JsonSerializer.Serialize(file) + "}}}");

            // The file's schema accepts the answer, so a reader that followed the reference would pass it.
            Exception refusal = Assert.ThrowsAny<Exception>(() => AnswerValidator.Validate(schema, """{"verdict":"done"}"""));
            Assert.Contains(file, Messages(refusal), StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void A_schema_referring_to_a_url_is_refused_rather_than_fetched()
    {
        var schema = new AnswerSchema(
            "outside", ["done"], """{"type":"object","properties":{"verdict":{"$ref":"http://127.0.0.1:9/answer.json"}}}""");

        Exception refusal = Assert.ThrowsAny<Exception>(() => AnswerValidator.Validate(schema, """{"verdict":"done"}"""));
        Assert.Contains("refers to 'http://127.0.0.1:9/answer.json', outside itself", Messages(refusal), StringComparison.Ordinal);
    }

    [Fact]
    public void Checking_drafted_content_keeps_nothing_compiled_whether_the_rules_accept_it_or_not()
    {
        string tag = Ids.New().ToString("N");
        string refused = """{"title":"TAG-refused","properties":{"verdict":{"type":"string","enum":["done"]}}}""".Replace("TAG", tag, StringComparison.Ordinal);
        string accepted = """{"title":"TAG-accepted","type":"object","required":["verdict"],"properties":{"verdict":{"type":"string","enum":["done"]}}}""".Replace("TAG", tag, StringComparison.Ordinal);

        using (JsonDocument content = JsonDocument.Parse(refused))
        {
            Assert.ThrowsAny<Exception>(() => AnswerSchemaRules.Verdicts("drafted", content.RootElement));
            Assert.False(AnswerValidator.IsKept(content.RootElement.GetRawText()));
        }

        using (JsonDocument content = JsonDocument.Parse(accepted))
        {
            Assert.Equal(["done"], AnswerSchemaRules.Verdicts("drafted", content.RootElement));
            Assert.False(AnswerValidator.IsKept(content.RootElement.GetRawText()));
        }
    }

    [Fact]
    public void The_compiled_schemas_kept_for_answers_never_exceed_the_limit()
    {
        string tag = Ids.New().ToString("N");
        for (int i = 0; i < AnswerValidator.CacheLimit * 2; i++)
        {
            var schema = new AnswerSchema(
                "bounded",
                ["done"],
                """{"title":"TAG","type":"object","required":["verdict"],"properties":{"verdict":{"type":"string","enum":["done"]}}}""".Replace("TAG", $"{tag}-{i}", StringComparison.Ordinal));

            Assert.True(AnswerValidator.Validate(schema, """{"verdict":"done"}""").IsValid);
            Assert.InRange(AnswerValidator.KeptCount, 1, AnswerValidator.CacheLimit);
        }
    }

    private static AnswerSchema Named(string name) =>
        NameOnlyAnswerSchemas.Find(name) ?? throw new InvalidOperationException($"No name-only schema '{name}'.");

    private static string Messages(Exception exception) => exception.InnerException is { } inner
        ? $"{exception.Message} {Messages(inner)}"
        : exception.Message;
}
