using System.ComponentModel;
using Coanda.Core;
using Coanda.Daemon;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Identity;
using Coanda.Daemon.Transport;
using Spectre.Console.Cli;

namespace Coanda.Cli.Commands;

/// <summary>
/// Prints this node's id, its public key, and the key's fingerprint, one to a line. These commands write plain
/// lines, never wrapped to the terminal's width, so a key or a fingerprint is copied whole, each with its control
/// characters escaped.
/// </summary>
public sealed class NodeShowCommand : AsyncCommand
{
    protected override async Task<int> ExecuteAsync(CommandContext context, CancellationToken cancellationToken)
    {
        using var client = new DaemonClient(NodeHome.Resolve());
        NodeView node = await client.GetAsync<NodeView>("/node", cancellationToken);
        foreach (string line in Describe(node))
        {
            Console.Out.WriteLine(line);
        }

        return 0;
    }

    public static IReadOnlyList<string> Describe(NodeView node) =>
    [
        $"Node id:     {node.NodeId:D}",
        $"Public key:  {Printable.Text(node.PublicKey)}",
        $"Fingerprint: {Printable.Text(node.Fingerprint)}",
    ];
}

public sealed class NodeVouchSettings : ProjectSettings
{
    [CommandArgument(0, "<NODE-ID>")]
    [Description("The vouched node's id, as its coa node show prints it.")]
    public required string NodeId { get; init; }

    [CommandArgument(1, "<PUBLIC-KEY>")]
    [Description("The vouched node's public key, copied exactly from its coa node show.")]
    public required string Key { get; init; }
}

/// <summary>
/// Vouches, in a project, for a node id and its exact key, then publishes the project: 0 when the vouch is
/// pushed, 1 when it is recorded and not yet pushed, including in a project with no repo to push it to.
/// </summary>
public sealed class NodeVouchCommand : AsyncCommand<NodeVouchSettings>
{
    protected override async Task<int> ExecuteAsync(CommandContext context, NodeVouchSettings settings, CancellationToken cancellationToken)
    {
        using var client = new DaemonClient(NodeHome.Resolve());
        string project = settings.ResolveProject();
        NodeVouchResult vouched = await client.PostAsync<NodeVouchResult>("/node/vouch", new NodeVouchRequest(project, settings.NodeId, settings.Key), cancellationToken);
        foreach (string line in Describe(project, vouched))
        {
            Console.Out.WriteLine(line);
        }

        return vouched.Pushed
            ? 0
            : 1;
    }

    public static IReadOnlyList<string> Describe(string project, NodeVouchResult vouched)
    {
        List<string> lines = [];
        if (vouched.RootRecorded)
        {
            lines.Add($"Recorded this node as the owner root of project {project}, and trusts its own key as the project's root.");
        }

        lines.Add(vouched.Recorded
            ? $"Recorded a vouch in project {project} for node {vouched.NodeId:D} with the key {vouched.Key}."
            : $"Project {project} already holds this vouch for node {vouched.NodeId:D} with the key {vouched.Key}; nothing new was recorded.");
        lines.Add((vouched.Pushed, vouched.NoRepo) switch
        {
            (true, _) => "The vouch is pushed.",
            (false, true) => $"The vouch is recorded but not pushed: {vouched.Reason}",
            (false, false) => $"The vouch is recorded but not yet pushed: {vouched.Reason} Run the same command again to push it.",
        });
        if (!vouched.Trusted)
        {
            lines.Add(
                $"This node's key is not yet trusted in project {project} by the records this node holds: no vouch that counts for it has arrived at this node. A node counts the vouch recorded here only once that node trusts this node's key.");
        }

        lines.Add(VouchingRule);
        return [.. lines.Select(Printable.Text)];
    }

    /// <summary>The rule for which nodes may be vouched, printed on every answer, and what would lift it.</summary>
    public const string VouchingRule =
        "Vouch only for nodes you run yourself. Every node in the project accepts what a vouched node records, and this version of coa neither verifies the role of the node that signed what it imports nor asks you to accept a project's commands before this node runs them; either one would lift this rule.";
}

public sealed class JoinSettings : CommandSettings
{
    [CommandArgument(0, "<REMOTE>")]
    [Description("The project's remote, exactly as the owner's coa project show prints it.")]
    public required string Remote { get; init; }

    [CommandOption("--root <FINGERPRINT>")]
    [Description("The fingerprint of the owner's root key, as the owner's coa node show prints it, carried by a person and not read from the remote.")]
    public string? Root { get; init; }
}

/// <summary>Joins the project at a remote whose owner's root key has the given fingerprint, and imports it at once.</summary>
public sealed class JoinCommand : AsyncCommand<JoinSettings>
{
    protected override async Task<int> ExecuteAsync(CommandContext context, JoinSettings settings, CancellationToken cancellationToken)
    {
        // Checked before any daemon is contacted, so a missing or blank value never starts one.
        if (string.IsNullOrWhiteSpace(settings.Root))
        {
            throw new DomainException("Give --root the fingerprint of the owner's root key.");
        }

        using var client = new DaemonClient(NodeHome.Resolve());
        JoinResult joined = await client.PostAsync<JoinResult>("/join", new JoinRequest(settings.Remote, settings.Root), cancellationToken);
        foreach (string line in Describe(joined))
        {
            Console.Out.WriteLine(line);
        }

        // A join the import cut short before the owner's registration is not a join, whether or not a vouch has arrived.
        return joined.AlreadyHeld || joined.Registered
            ? 0
            : 1;
    }

    public static IReadOnlyList<string> Describe(JoinResult joined)
    {
        List<string> lines =
        [
            joined switch
            {
                { AlreadyHeld: true } => $"This node already holds project {joined.Project} under the same id; the join changed nothing.",
                { Registered: true } => $"Joined project {joined.Project}.",
                _ => $"The join of project {joined.Project} is not finished: the import has not yet stored the owner's registration of it. Run the same coa join again to pick up from where it stopped.",
            },
            $"Node id:     {joined.NodeId:D}",
            $"Public key:  {joined.PublicKey}",
        ];
        foreach (OriginImport origin in joined.Origins)
        {
            string held = origin.Held is { } at
                ? $"holds through line {at}"
                : "holds none of its lines";
            string fault = origin.Fault is { } stopped
                ? $"; stopped: {stopped.Reason}"
                : string.Empty;
            lines.Add($"Origin {origin.Origin:D}: stored {origin.Stored} lines, {held}{fault}");
        }

        lines.AddRange(joined.Failures.Select(f => $"Not read: {f}"));
        lines.Add(joined.Trusted
            ? "This node's key is trusted in the project: the owner's vouch for it has arrived."
            : "This node's key is not yet trusted in the project: the owner's vouch for it has not arrived. The owner's node stores what this node records once that vouch is recorded.");
        return [.. lines.Select(Printable.Text)];
    }
}
