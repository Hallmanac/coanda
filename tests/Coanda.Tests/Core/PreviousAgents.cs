using System.Text.Json;
using Coanda.Core.Agents;

namespace Coanda.Tests.Core;

/// <summary>Shipped agents as an earlier build carried them, for tests of what a store seeded by that build holds.</summary>
public static class PreviousAgents
{
    /// <summary>The output the discovery agent was given before it listed the tasks it proposes in its answer's <c>parcels</c>.</summary>
    public const string DiscoveryOutputBeforeParcels =
        "End your reply with exactly one JSON document and nothing after it. The document is an object with a \"verdict\" field and an optional \"summary\" field laying out what you found and why. Use the verdict \"derive\" when the idea is understood well enough to be split into tasks, and describe those tasks in the summary. Use the verdict \"carry-forward\" when it should stay open for further discovery, and say in the summary what is still unknown.";

    /// <summary>
    /// The rules the discovery agent carried before its persona described the checkout it reads, after the
    /// sentence that sends it to the project guidance.
    /// </summary>
    public const string DiscoveryRulesBeforeCheckout =
        "Read the idea, then the code, the design documents, and the project's decisions and lessons that bear on it. Separate what you verified from what you infer. Look for conflicts between the idea and what the project has already settled, and name them. Prefer a few well-bounded tasks over one large one.";

    /// <summary>
    /// The discovery agent as main shipped it when it was first confined, before its persona told it of
    /// the checkout in its work path and its lack of web access: today's, with the rules it had then.
    /// </summary>
    public static AgentDefinition DiscoveryBeforeCheckoutPersona => SoftwareAgents.Discovery with
    {
        Persona = SoftwareAgents.Discovery.Persona with { Rules = $"{SoftwareAgents.ProjectGuidance} {DiscoveryRulesBeforeCheckout}" },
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
}
