using Coanda.Core.Definitions;
using Coanda.Daemon.Definitions;
using Coanda.Daemon.Store;
using Coanda.Tests.Core;
using Fisher;

namespace Coanda.Tests.Daemon;

/// <summary>
/// Opens a store the way the daemon leaves it: the shipped parcel types seeded. Parcel types come
/// from the store, so a test that opens one without starting the daemon seeds it first. A flow it seeds
/// may name the software steps as this build names them or as builds before the prefix did.
/// </summary>
/// <remarks>
/// The store holds no trigger definition of the software module, whatever list it is handed: the daemon's module import
/// never retires a definition its hosted directory leaves out, so a trigger seeded here would stay live on a daemon later
/// started on the same home, even on the <see cref="SoftwareModules.WithoutTriggers"/> default. A test that needs a shipped
/// trigger hosts a directory that brings it (<see cref="SoftwareModules.WithoutRefineBinding"/> or
/// <see cref="SoftwareModules.Shipped"/>) when it starts the daemon.
/// </remarks>
public static class SeededStore
{
    public static Task<IDocumentStore> OpenAsync(string databasePath) =>
        OpenAsync(databasePath, SoftwareDefinitions.ParcelTypes);

    /// <summary>
    /// Opens a store seeded with <paramref name="shipped"/> less any trigger in it; a flow run test passes
    /// <see cref="SoftwareDefinitions.All"/> so the flows resolve.
    /// </summary>
    public static async Task<IDocumentStore> OpenAsync(string databasePath, IReadOnlyCollection<ModuleDefinition> shipped)
    {
        IDocumentStore store = StoreConfiguration.Open(databasePath);
        await new DefinitionService(store, TimeProvider.System, systemSteps: PreviousFlows.SystemSteps).ImportAsync(
            SoftwareDefinitions.Artifact(shipped.Where(d => d.Kind != DefinitionKind.Trigger)), CancellationToken.None);
        return store;
    }
}
