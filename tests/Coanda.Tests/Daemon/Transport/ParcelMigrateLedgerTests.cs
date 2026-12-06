using Coanda.Core;
using Coanda.Core.Definitions;
using Coanda.Core.Definitions.Events;
using Coanda.Core.Identity.Events;
using Coanda.Core.Parcels;
using Coanda.Core.Parcels.Events;
using Coanda.Core.Projects;
using Coanda.Core.Registry;
using Coanda.Core.Types;
using Coanda.Daemon.Definitions;
using Coanda.Daemon.Parcels;
using Coanda.Daemon.Transport;
using Fisher;

namespace Coanda.Tests.Daemon.Transport;

/// <summary>
/// A migration is exported on the ledger and imported by another node, which then shows the parcel at the version it
/// keeps; and the migration's line is tagged with the repos of both the version the parcel left and the version it
/// keeps, or project-wide when either tags the parcel project-wide or the node does not hold the version it left.
/// </summary>
public sealed class ParcelMigrateLedgerTests
{
    private const string Alpha = "alpha";
    private const string Module = "software";
    private static readonly CancellationToken None = LedgerNode.None;
    private static readonly Principal Owner = Principal.LocalOwner;

    private static readonly ParcelType Chore = new()
    {
        Name = "chore",
        Stages = ["todo", "doing", "paused", "closed"],
        EntryStages = ["todo"],
        TerminalStage = "closed",
        Resolutions = ["completed"],
        PausedStage = "paused",
        Moves = new Dictionary<string, IReadOnlyList<string>> { ["todo"] = ["doing"] },
    };

    /// <summary>The chore type declaring two module-owned lists, 'repos' and 'mirrors', and marking <paramref name="tag"/> as its tag field, or neither when it is null.</summary>
    private static ParcelType Tagging(string? tag) => Chore with
    {
        Fields =
        [
            new FieldDeclaration { Name = "repos", Kind = FieldKinds.TextList, Owner = Module, Tag = tag == "repos" },
            new FieldDeclaration { Name = "mirrors", Kind = FieldKinds.TextList, Owner = Module, Tag = tag == "mirrors" },
        ],
    };

    [Fact]
    public async Task A_node_that_imports_the_ledger_shows_the_migrated_parcel_at_the_version_it_keeps()
    {
        await using LedgerNode first = await LedgerNode.StartAsync(Alpha);
        await using LedgerNode second = await LedgerNode.StartAsync();
        await TrustedPeersAsync(first, second);
        ParcelType earlier = Chore;
        ParcelType later = Chore with { Resolutions = ["completed", "dropped"] };
        await PublishAsync(first, earlier);
        Parcel parcel = await Parcels(first).AddAsync(Owner, Alpha, Chore.Name, "Migrated", null, None);
        await PublishAsync(first, later);
        ParcelMigration migration = await Parcels(first).MigrateAsync(Owner, Alpha, parcel.Id, None);
        Assert.Equal((earlier.Hash, later.Hash), (migration.FromTypeHash, migration.ToTypeHash));
        await ExportAsync(first);

        await JoinAsync(first, second);

        Parcel? shown = await Parcels(second).ShowAsync(Owner, Alpha, parcel.Id, None);
        Assert.Equal((later.Hash, "todo"), (shown?.TypeHash, shown?.Stage));
    }

    [Fact]
    public async Task A_migrations_line_carries_the_repos_of_both_versions_and_is_project_wide_when_either_tags_the_parcel_project_wide()
    {
        await using LedgerNode node = await LedgerNode.StartAsync(Alpha);

        // From a version that marks no tag field to one that tags the parcel with 'docs'.
        await RecordAsync(node, Tagging(null), version: 1);
        Parcel widening = await AddWithAsync(node, "Widening", repos: ["web"], mirrors: ["docs"]);

        // From a version tagging the parcel with 'web' to one tagging it with 'docs'.
        await RecordAsync(node, Tagging("repos"), version: 2);
        Parcel moving = await AddWithAsync(node, "Moving", repos: ["web"], mirrors: ["docs"]);

        // From a version this node does not hold.
        Guid unheld = Ids.New();
        await using (IDocumentSession session = node.Store.LightweightSession(Alpha))
        {
            session.Events.StartStream<Parcel>(
                unheld, new ParcelCreated(unheld, Alpha, Chore.Name, $"sha256:{new string('c', 64)}", "todo", "From elsewhere", "peer", DateTimeOffset.UtcNow));
            await session.SaveChangesAsync(None);
        }

        await RecordAsync(node, Tagging("mirrors"), version: 3);
        foreach (Guid parcel in new[] { widening.Id, moving.Id, unheld })
        {
            Assert.True((await Parcels(node).MigrateAsync(Owner, Alpha, parcel, None)).Recorded);
        }

        await ExportAsync(node);

        IReadOnlyList<SignedLine> lines = await node.ParsedAsync(node.RemotePath(Alpha));
        Assert.Equal(
            [(widening.Id, true, ""), (moving.Id, false, "docs,web"), (unheld, true, "")],
            lines.Where(l => l.Content.Event.Type == "parcel_migrated")
                .Select(l => (l.Content.StreamId, l.Content.Tag.IsProjectWide, string.Join(',', l.Content.Tag.RepoNames ?? []))));

        // Every other line of a migrated parcel is tagged from the version it keeps at export.
        Assert.All(
            lines.Where(l => (l.Content.StreamId == widening.Id || l.Content.StreamId == moving.Id) && l.Content.Event.Type != "parcel_migrated"),
            l => Assert.Equal(["docs"], l.Content.Tag.RepoNames));
    }

    private static async Task<Parcel> AddWithAsync(LedgerNode node, string title, string[] repos, string[] mirrors)
    {
        Parcel parcel = await Parcels(node).AddAsync(Owner, Alpha, Chore.Name, title, null, None);
        await Parcels(node).SetFieldAsync(Owner, Alpha, parcel.Id, "repos", FieldValue.OfItems(repos), None);
        return await Parcels(node).SetFieldAsync(Owner, Alpha, parcel.Id, "mirrors", FieldValue.OfItems(mirrors), None);
    }

    private static async Task PublishAsync(LedgerNode node, ParcelType type)
    {
        var definitions = new DefinitionService(node.Store, TimeProvider.System);
        Definition draft = await definitions.DraftParcelTypeAsync(Owner, DefinitionScope.Project, Alpha, type, null, None);
        await definitions.PublishAsync(Owner, Alpha, draft.Id, None);
    }

    /// <summary>
    /// Records <paramref name="type"/> as the published project-scope version numbered <paramref name="version"/>, as
    /// an import records a peer's: a type of project scope names a field's owner only when it forks a module's type
    /// that does, and these types fork none, so they are recorded rather than drafted.
    /// </summary>
    private static async Task RecordAsync(LedgerNode node, ParcelType type, int version)
    {
        var drafted = new DefinitionDrafted(
            Ids.New(), DefinitionKind.ParcelType, type.Name, DefinitionScope.Project, Alpha, version,
            ParcelType.CanonicalJson(type), type.Hash, null, Owner.Id, DateTimeOffset.UtcNow);
        await using IDocumentSession session = node.Store.LightweightSession(Alpha);
        session.Events.StartStream<Definition>(drafted.DefinitionId, drafted, new DefinitionPublished(drafted.DefinitionId, Owner.Id, DateTimeOffset.UtcNow));
        await session.SaveChangesAsync(None);
    }

    private static async Task TrustedPeersAsync(LedgerNode first, LedgerNode second)
    {
        await first.RecordRootAsync(Alpha);
        await first.RecordAsync(Alpha, new NodeVouched(second.Identity.NodeId, second.Identity.Key.PublicKey, DateTimeOffset.UtcNow));
        await first.TrustRootAsync(Alpha, first.Identity.Key.PublicKey);
    }

    private static async Task JoinAsync(LedgerNode first, LedgerNode second)
    {
        Project project = await first.ProjectAsync(Alpha);
        await second.AddProjectAsync(Alpha, project.Id, [first.RemotePath(Alpha)]);
        await second.TrustRootAsync(Alpha, first.Identity.Key.PublicKey);
        LedgerImportReport report = await second.Import.ImportAsync(Alpha, None);
        Assert.Empty(report.Failures);
        Assert.All(report.Origins, o => Assert.Null(o.Fault));
    }

    private static async Task ExportAsync(LedgerNode node)
    {
        LedgerPublication published = await node.Export.PublishAsync(Alpha, None);
        Assert.True(published.Published, string.Join("; ", published.Failures));
    }

    private static ParcelService Parcels(LedgerNode node) => new(node.Store, TimeProvider.System);
}
