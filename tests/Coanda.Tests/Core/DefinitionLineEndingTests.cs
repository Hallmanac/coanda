using Coanda.Core.Agents;
using Coanda.Core.Definitions;

namespace Coanda.Tests.Core;

/// <summary>
/// Every definition writer, and every writer of the answer schema an agent's prompt shows, ends its
/// lines with a line feed alone on every platform, so the text is byte-identical on every node. The
/// text is inspected exactly as the writers return it: on a platform whose newline is a carriage
/// return and a line feed, a writer that falls back to the platform's newline fails here.
/// </summary>
public sealed class DefinitionLineEndingTests
{
    private static IReadOnlyList<ModuleDefinition> Shipped =>
        [.. SoftwareDefinitions.All, .. RecordDefinitions.All, .. EvalsDefinitions.All];

    [Fact]
    public void Every_shipped_definitions_canonical_text_ends_its_lines_with_a_line_feed_alone()
    {
        Assert.Equal(
            [DefinitionKind.ParcelType, DefinitionKind.Flow, DefinitionKind.Agent, DefinitionKind.Trigger],
            Shipped.Select(definition => definition.Kind).Distinct().Order());

        foreach (ModuleDefinition definition in Shipped)
        {
            // the canonical text of the {definition.Kind} '{definition.Name}' is indented over several lines
            Assert.Contains("\n", definition.Content);
            Assert.DoesNotContain("\r", definition.Content);
        }
    }

    [Fact]
    public void Every_shipped_agents_answer_schema_document_ends_its_lines_with_a_line_feed_alone()
    {
        AgentDefinition[] agents =
        [
            .. Shipped
                .Where(definition => definition.Kind == DefinitionKind.Agent)
                .Select(definition => AgentDefinition.FromJson(definition.Content)),
        ];

        Assert.NotEmpty(agents);
        foreach (AgentDefinition agent in agents)
        {
            AnswerSchema schema = agent.ResolveAnswerSchema();

            // agent '{agent.Name}' carries its own answer schema content, which the prompt shows
            Assert.NotNull(agent.AnswerSchemaContent);
            Assert.Contains("\n", schema.Document);
            Assert.DoesNotContain("\r", schema.Document);
        }
    }

    [Fact]
    public void Every_name_only_answer_schema_document_ends_its_lines_with_a_line_feed_alone()
    {
        Assert.Equal(4, NameOnlyAnswerSchemas.All.Count);
        foreach (AnswerSchema schema in NameOnlyAnswerSchemas.All)
        {
            // the name-only schema '{schema.Name}' is indented over several lines
            Assert.Contains("\n", schema.Document);
            Assert.DoesNotContain("\r", schema.Document);
        }
    }
}
