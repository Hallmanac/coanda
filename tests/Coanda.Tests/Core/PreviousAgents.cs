using System.Text.Json;
using System.Text.Json.Nodes;
using Coanda.Core.Agents;

namespace Coanda.Tests.Core;

/// <summary>Shipped agents as an earlier build carried them, for tests of what a store seeded by that build holds.</summary>
public static class PreviousAgents
{
    /// <summary>The output the discovery agent was given before it listed the tasks it proposes in its answer's <c>parcels</c>.</summary>
    public const string DiscoveryOutputBeforeParcels =
        "End your reply with exactly one JSON document and nothing after it. The document is an object with a \"verdict\" field and an optional \"summary\" field laying out what you found and why. Use the verdict \"derive\" when the idea is understood well enough to be split into tasks, and describe those tasks in the summary. Use the verdict \"carry-forward\" when it should stay open for further discovery, and say in the summary what is still unknown.";

    /// <summary>The output the discovery agent was given before each task it proposes carried its <c>fields</c>.</summary>
    public const string DiscoveryOutputBeforeFields =
        "End your reply with exactly one JSON document and nothing after it. The document is an object with a \"verdict\" field and an optional \"summary\" field laying out what you found and why. Use the verdict \"derive\" when the idea is understood well enough to be split into tasks, and add a \"parcels\" field: an array of at least one and at most 50 entries, with one object per task you propose, each holding a \"type\" field whose value is \"task\" and a \"title\" field naming the task in at most 1000 characters. The summary still lays out what you found and why. Use the verdict \"carry-forward\" when it should stay open for further discovery, and say in the summary what is still unknown.";

    /// <summary>The output the discovery agent was given before an entry it proposes could name the earlier entries that block it in <c>blockedBy</c>.</summary>
    public const string DiscoveryOutputBeforeBlockedBy =
        "End your reply with exactly one JSON document and nothing after it. The document is an object with a \"verdict\" field and an optional \"summary\" field laying out what you found and why. Use the verdict \"derive\" when the idea is understood well enough to be split into tasks, and add a \"parcels\" field: an array of at least one and at most 50 entries, with one object per task you propose, each holding a \"type\" field whose value is \"task\", a \"title\" field naming the task in at most 1000 characters, and a \"fields\" object holding exactly three members and no others: \"objective\" as {\"text\": \"...\"}, a text of at most 65536 characters stating the task's objective as one outcome; \"criteria\" as {\"items\": [\"...\"]}, a list of at least one and at most 200 items, each of at most 8000 characters, holding acceptance criteria that someone who did not write them can check; and \"non-goals\" as {\"items\": [\"...\"]}, a list of the same bounds, giving the task the non-goals that bound it. No text or item may be empty or only white space. The summary still lays out what you found and why. Use the verdict \"carry-forward\" when it should stay open for further discovery, and say in the summary what is still unknown.";

    /// <summary>The discovery agent's schema content before each entry of its <c>parcels</c> carried <c>fields</c>: a type and a title only.</summary>
    public const string DiscoverySchemaBeforeFields = """
        {
          "$schema": "http://json-schema.org/draft-07/schema#",
          "title": "The answer of a discovery step",
          "type": "object",
          "required": ["verdict"],
          "properties": {
            "verdict": { "type": "string", "enum": ["derive", "carry-forward"] },
            "summary": { "type": "string" },
            "parcels": {
              "type": "array",
              "minItems": 1,
              "maxItems": 50,
              "items": {
                "type": "object",
                "required": ["type", "title"],
                "properties": {
                  "type": { "type": "string", "enum": ["task"] },
                  "title": { "type": "string", "maxLength": 1000, "pattern": "\\S" }
                }
              }
            }
          }
        }
        """;

    /// <summary>
    /// The rules the discovery agent carried before its persona described the checkout it reads, after the
    /// sentence that sends it to the project guidance.
    /// </summary>
    public const string DiscoveryRulesBeforeCheckout =
        "Read the idea, then the code, the design documents, and the project's decisions and lessons that bear on it. Separate what you verified from what you infer. Look for conflicts between the idea and what the project has already settled, and name them. Prefer a few well-bounded tasks over one large one.";

    /// <summary>
    /// The words the discovery and conformance reviewer agents' rules used for the project's decisions before their
    /// context listed them, each with the words that replaced them.
    /// </summary>
    private static readonly Dictionary<string, (string Before, string Now)> RecordWording = new(StringComparer.Ordinal)
    {
        ["discovery"] = (
            "the design documents, and the project's decisions and lessons that bear on it.",
            "the design documents, and the decisions and lessons your context lists that bear on it."),
        ["reviewer-conformance"] = (
            "and the project's recorded decisions before you read the change under review.",
            "and the decisions and lessons your context lists before you read the change under review."),
    };

    /// <summary>
    /// <paramref name="shipped"/>, one of the build, fix, discovery, and conformance reviewer agents, as main shipped it
    /// before its context listed the project's decisions and lessons: its rules without
    /// <see cref="SoftwareAgents.ProjectRecord"/> and with the words they used for the project's decisions then.
    /// </summary>
    public static AgentDefinition BeforeRecord(AgentDefinition shipped)
    {
        string rules = shipped.Persona.Rules;
        string closing = $" {SoftwareAgents.ProjectRecord}";
        if (!rules.EndsWith(closing, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"The {shipped.Name} agent's rules do not close with the project record.");
        }

        rules = rules[..^closing.Length];
        if (RecordWording.TryGetValue(shipped.Name, out (string Before, string Now) wording))
        {
            if (!rules.Contains(wording.Now, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"The {shipped.Name} agent's rules do not point at the record in its context.");
            }

            rules = rules.Replace(wording.Now, wording.Before, StringComparison.Ordinal);
        }

        return shipped with { Persona = shipped.Persona with { Rules = rules } };
    }

    /// <summary>
    /// The sentence the discovery agent's rules carried, after the one confining it to its work path, before a
    /// project with several repos gave it a folder per repo, and the sentences that replaced it.
    /// </summary>
    private static readonly (string Before, string Now) SeveralReposWording = (
        "It normally holds a checkout of the project's own repository at its primary branch, but none is made when the project has no single repository to check out. ",
        "It normally holds a checkout of the project's own repository at its primary branch. In a project with several repositories it holds instead one folder per repository, named after it, beside its .coanda folder, each a checkout of that repository's primary branch, and a folder's AGENTS.md and CLAUDE.md govern only work in that folder's repository. ");

    /// <summary>The sentences the discovery agent's output gained when an entry it proposes could name its task's repository.</summary>
    private const string ReposOutput =
        "An entry may also hold a \"repos\" field: an array holding the name of the one repository its task works in, such as [\"api\"]. "
        + "When your work path holds one folder per repository, give every entry a \"repos\" field naming the repository its task works in, "
        + "spelled exactly as that repository's folder is named, and when an idea needs work in several repositories, propose one task for each; "
        + "otherwise leave \"repos\" out. ";

    /// <summary>
    /// The discovery agent as main shipped it before an entry of its <c>parcels</c> could name its task's repository:
    /// its output without the sentences describing the entry's <c>repos</c> member, and its schema content without that member.
    /// </summary>
    public static AgentDefinition DiscoveryBeforeRepos
    {
        get
        {
            AgentDefinition shipped = SoftwareAgents.Discovery;
            if (!shipped.Persona.Output.Contains(ReposOutput, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The discovery agent's output does not describe an entry's repos member.");
            }

            return shipped with
            {
                Persona = shipped.Persona with { Output = shipped.Persona.Output.Replace(ReposOutput, string.Empty, StringComparison.Ordinal) },
                AnswerSchemaContent = WithoutEntryMember(shipped, "repos"),
            };
        }
    }

    /// <summary>The schema content of <paramref name="agent"/>, a discovery agent, without the <paramref name="member"/> of a <c>parcels</c> entry.</summary>
    private static JsonElement WithoutEntryMember(AgentDefinition agent, string member)
    {
        JsonElement content = agent.AnswerSchemaContent
            ?? throw new InvalidOperationException("The discovery agent holds no schema content.");
        JsonNode schema = JsonNode.Parse(content.GetRawText())
            ?? throw new InvalidOperationException("The discovery agent's schema content is null.");
        JsonObject entry = schema["properties"]?["parcels"]?["items"]?["properties"]?.AsObject()
            ?? throw new InvalidOperationException("The discovery schema has no parcels entry properties.");
        if (!entry.Remove(member))
        {
            throw new InvalidOperationException($"The discovery schema's parcels entry has no {member} member.");
        }

        using JsonDocument without = JsonDocument.Parse(schema.ToJsonString());
        return without.RootElement.Clone();
    }

    /// <summary>
    /// The discovery agent as main shipped it before a project with several repos gave it a checkout of each,
    /// in a folder of its work path named after the repo: its rules with the sentence they carried then.
    /// </summary>
    public static AgentDefinition DiscoveryBeforeSeveralRepos
    {
        get
        {
            AgentDefinition shipped = DiscoveryBeforeRepos;
            if (!shipped.Persona.Rules.Contains(SeveralReposWording.Now, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The discovery agent's rules do not describe a folder per repo.");
            }

            return shipped with
            {
                Persona = shipped.Persona with { Rules = shipped.Persona.Rules.Replace(SeveralReposWording.Now, SeveralReposWording.Before, StringComparison.Ordinal) },
            };
        }
    }

    /// <summary>The discovery agent as main shipped it before its context listed the project's decisions and lessons.</summary>
    public static AgentDefinition DiscoveryBeforeRecord => BeforeRecord(DiscoveryBeforeSeveralRepos);

    /// <summary>
    /// The discovery agent as main shipped it before an entry of its <c>parcels</c> could name the earlier entries
    /// that block it: <see cref="DiscoveryBeforeRecord"/>, with the output it had then and its schema content without the entry's
    /// <c>blockedBy</c> member.
    /// </summary>
    public static AgentDefinition DiscoveryBeforeBlockedBy
    {
        get
        {
            AgentDefinition discovery = DiscoveryBeforeRecord;
            return discovery with
            {
                Persona = discovery.Persona with { Output = DiscoveryOutputBeforeBlockedBy },
                AnswerSchemaContent = WithoutEntryMember(discovery, "blockedBy"),
            };
        }
    }

    /// <summary>
    /// The discovery agent as main shipped it before each task it proposes carried its objective, criteria, and
    /// non-goals in a <c>fields</c> object: <see cref="DiscoveryBeforeBlockedBy"/>, with the output and schema
    /// content it had then.
    /// </summary>
    public static AgentDefinition DiscoveryBeforeFields
    {
        get
        {
            using JsonDocument schema = JsonDocument.Parse(DiscoverySchemaBeforeFields);
            AgentDefinition discovery = DiscoveryBeforeBlockedBy;
            return discovery with
            {
                Persona = discovery.Persona with { Output = DiscoveryOutputBeforeFields },
                AnswerSchemaContent = schema.RootElement.Clone(),
            };
        }
    }

    /// <summary>
    /// The discovery agent as main shipped it when it was first confined, before its persona told it of
    /// the checkout in its work path and its lack of web access: <see cref="DiscoveryBeforeFields"/>, with the rules it had then.
    /// </summary>
    public static AgentDefinition DiscoveryBeforeCheckoutPersona => DiscoveryBeforeFields with
    {
        Persona = DiscoveryBeforeFields.Persona with { Rules = $"{SoftwareAgents.ProjectGuidance} {DiscoveryRulesBeforeCheckout}" },
    };

    /// <summary>
    /// The discovery agent as main shipped it before it read a checkout of the primary branch:
    /// <see cref="DiscoveryBeforeCheckoutPersona"/>, unconfined and holding the web tool as well as read and search.
    /// </summary>
    public static AgentDefinition DiscoveryBeforeConfinement =>
        DiscoveryBeforeCheckoutPersona with { Confined = false, Tools = ["read", "search", "web"] };

    /// <summary>
    /// The discovery agent as main shipped it before its answer described a <c>parcels</c> list: as it was
    /// before its confinement (<see cref="DiscoveryBeforeConfinement"/>), with the output it had then and, as
    /// its schema content, the document the release shipped under its schema name.
    /// </summary>
    public static AgentDefinition DiscoveryBeforeParcels
    {
        get
        {
            AgentDefinition discovery = DiscoveryBeforeConfinement;
            AnswerSchema named = NameOnlyAnswerSchemas.Find(NameOnlyAnswerSchemas.Discovery)
                ?? throw new InvalidOperationException("No name-only discovery schema.");
            using JsonDocument document = JsonDocument.Parse(named.Document);
            return discovery with
            {
                Persona = discovery.Persona with { Output = DiscoveryOutputBeforeParcels },
                AnswerSchemaContent = document.RootElement.Clone(),
            };
        }
    }

    /// <summary>The refine agent's schema content before its answer was bounded: a verdict and a summary that is not blank, unbounded.</summary>
    public const string RefineSchemaBeforeBounds = """
        {
          "$schema": "http://json-schema.org/draft-07/schema#",
          "title": "The answer of a refine step",
          "type": "object",
          "required": ["verdict", "summary"],
          "properties": {
            "verdict": { "type": "string", "enum": ["ready", "not-ready"] },
            "summary": { "type": "string", "pattern": "\\S" }
          }
        }
        """;

    /// <summary>The refine agent's output before its answer was bounded, and the output that replaced it.</summary>
    private static readonly (string Before, string Now) RefineOutputWording = (
        "The document is an object with a \"verdict\" field and a \"summary\" field that is not blank. Use the verdict \"ready\" when the task can be built as written, and say in the summary what you checked. Use the verdict \"not-ready\" when it cannot, and say in the summary what is missing or wrong, criterion by criterion where that helps, so the person who wrote it knows what to change.",
        "The document is an object with a \"verdict\" field and a \"summary\" field that is not blank, and no other field. Use the verdict \"ready\" when the task can be built as written, and say in the summary what you checked. Use the verdict \"not-ready\" when it cannot, and say in the summary what is missing or wrong, criterion by criterion where that helps, so the person who wrote it knows what to change. Keep the summary to at most 8000 characters, and use no control character in it other than a tab or a line feed.");

    /// <summary>
    /// The refine agent as main first shipped it, before its answer refused an undeclared member and bounded its
    /// summary's length and characters: its output and schema content as they were then.
    /// </summary>
    public static AgentDefinition RefineBeforeBounds
    {
        get
        {
            AgentDefinition shipped = SoftwareAgents.Refine;
            if (!shipped.Persona.Output.EndsWith(RefineOutputWording.Now, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The refine agent's output does not state its bounds.");
            }

            using JsonDocument schema = JsonDocument.Parse(RefineSchemaBeforeBounds);
            return shipped with
            {
                Persona = shipped.Persona with { Output = shipped.Persona.Output.Replace(RefineOutputWording.Now, RefineOutputWording.Before, StringComparison.Ordinal) },
                AnswerSchemaContent = schema.RootElement.Clone(),
            };
        }
    }

    /// <summary>
    /// The schema content the build flow's three reviewers shared before their answer was bounded and closed: a
    /// verdict, a summary, and a list of findings, each with a title, a detail, and a location, none bounded and
    /// neither the answer nor a finding closed to other members.
    /// </summary>
    public const string ReviewSchemaBeforeBounds = """
        {
          "$schema": "http://json-schema.org/draft-07/schema#",
          "title": "The answer of a review step",
          "type": "object",
          "required": ["verdict"],
          "properties": {
            "verdict": { "type": "string", "enum": ["clean", "not-clean"] },
            "summary": { "type": "string" },
            "findings": {
              "type": "array",
              "items": {
                "type": "object",
                "required": ["title"],
                "properties": {
                  "title": { "type": "string" },
                  "detail": { "type": "string" },
                  "location": { "type": "string" }
                }
              }
            }
          }
        }
        """;

    /// <summary>The output each of the build flow's three reviewers was given before its answer was bounded and closed.</summary>
    private static readonly Dictionary<string, string> ReviewerOutputsBeforeBounds = new(StringComparer.Ordinal)
    {
        ["reviewer-adversarial"] =
            "End your reply with exactly one JSON document and nothing after it. The document is an object with a \"verdict\" field, an optional \"summary\" field, and a \"findings\" list. Use the verdict \"clean\" only when you hunted properly and found no defect worth fixing. Use the verdict \"not-clean\" when any defect remains. Give each finding a \"title\", and where you can a \"detail\" explaining how it fails and a \"location\" naming the file and line.",
        ["reviewer-conformance"] =
            "End your reply with exactly one JSON document and nothing after it. The document is an object with a \"verdict\" field, an optional \"summary\" field, and a \"findings\" list. Use the verdict \"clean\" when every acceptance criterion is met and no rule is broken. Use the verdict \"not-clean\" when a criterion is unmet, scope has crept past the stated non-goals, or a binding decision or convention is violated. Give each finding a \"title\", and where you can a \"detail\" and a \"location\".",
        ["reviewer-security"] =
            "End your reply with exactly one JSON document and nothing after it. The document is an object with a \"verdict\" field, an optional \"summary\" field, and a \"findings\" list. Use the verdict \"clean\" only when you read the whole change and found no security defect worth fixing, or when the change touches nothing that bears on security. Use the verdict \"not-clean\" when any security defect remains. Give each finding a \"title\", a \"location\" naming the file and line, and a \"detail\" saying the input or state that triggers it and how it fails.",
    };

    /// <summary>
    /// <paramref name="shipped"/>, one of the build flow's adversarial, conformance, and security reviewers, as main
    /// shipped it before the three shared one bounded, closed answer: its output and schema content as they were then
    /// (<see cref="ReviewSchemaBeforeBounds"/>).
    /// </summary>
    public static AgentDefinition ReviewerBeforeBounds(AgentDefinition shipped)
    {
        if (!ReviewerOutputsBeforeBounds.TryGetValue(shipped.Name, out string? output))
        {
            throw new InvalidOperationException($"The {shipped.Name} agent is not one of the build flow's three reviewers.");
        }

        using JsonDocument schema = JsonDocument.Parse(ReviewSchemaBeforeBounds);
        return shipped with
        {
            Persona = shipped.Persona with { Output = output },
            AnswerSchemaContent = schema.RootElement.Clone(),
        };
    }

    /// <summary>The sentence the challenger's rules gained, before the project record, for a context the cap cut.</summary>
    public const string ChallengerCutRule =
        "When your context ends with a line beginning \"Cut:\", the line the context assembler writes for a context its cap cut, name the cut in your summary and answer \"not-clean\", because the cap keeps the start of the context and the project's decisions and lessons are listed last, so a decision or lesson the task contradicts may be among what was left out. ";

    /// <summary>The challenger as main first shipped it, before its rules said what a context the cap cut asks of it.</summary>
    public static AgentDefinition ChallengerBeforeCut
    {
        get
        {
            AgentDefinition shipped = SoftwareAgents.Challenger;
            if (!shipped.Persona.Rules.Contains(ChallengerCutRule, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The challenger's rules do not say what a cut context asks of it.");
            }

            return shipped with
            {
                Persona = shipped.Persona with { Rules = shipped.Persona.Rules.Replace(ChallengerCutRule, string.Empty, StringComparison.Ordinal) },
            };
        }
    }
}
