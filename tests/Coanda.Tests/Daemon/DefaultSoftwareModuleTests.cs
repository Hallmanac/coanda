using Coanda.Cli;
using Coanda.Core.Definitions;
using Coanda.Daemon;
using Coanda.Daemon.Api;
using Coanda.Daemon.Store;
using Coanda.Modules.Software;
using Fisher;
using JasperFx.Events.Documents;

namespace Coanda.Tests.Daemon;

/// <summary>
/// The software module directory a test daemon hosts when the test names none (<see cref="SoftwareModules.WithoutTriggers"/>)
/// brings none of the module's shipped triggers, and neither does a store <see cref="SeededStore"/> opens, so no shipped
/// trigger starts a flow run or creates a parcel beside a test's own.
/// </summary>
public sealed class DefaultSoftwareModuleTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task A_test_daemon_that_names_no_software_module_directory_imports_no_trigger_of_the_software_module_on_a_new_home()
    {
        using var temp = new TemporaryHome();
        await StartAndStopAsync(temp.Home, onNewHome: true);

        IReadOnlyList<Definition> software = await SoftwareDefinitionsInAsync(temp.Home);
        Assert.Equivalent(SoftwareFlows.All.Select(f => f.Name), software.Where(d => d.Kind == DefinitionKind.Flow).Select(d => d.Name), strict: true);
        Assert.DoesNotContain(software, d => d.Kind == DefinitionKind.Trigger);
    }

    [Fact]
    public async Task A_home_seeded_with_every_software_definition_holds_no_trigger_of_the_software_module_after_a_default_start()
    {
        using var temp = new TemporaryHome();
        await (await SeededStore.OpenAsync(temp.Home.DatabasePath, SoftwareDefinitions.All)).DisposeAsync();
        await StartAndStopAsync(temp.Home, onNewHome: false);

        IReadOnlyList<Definition> software = await SoftwareDefinitionsInAsync(temp.Home);
        Assert.Contains(software, d => d.Kind == DefinitionKind.Flow);
        Assert.DoesNotContain(software, d => d.Kind == DefinitionKind.Trigger);
    }

    private static async Task StartAndStopAsync(NodeHome home, bool onNewHome)
    {
        await using RunningDaemon daemon = onNewHome
            ? await Daemons.StartOnNewHomeAsync(home, None)
            : await Daemons.StartAsync(home, None);
        using var client = new DaemonClient(home);
        await client.StopAsync(None);
        await daemon.WaitForShutdownAsync(None);
    }

    private static async Task<IReadOnlyList<Definition>> SoftwareDefinitionsInAsync(NodeHome home)
    {
        await using IDocumentStore store = StoreConfiguration.Open(home.DatabasePath);
        await using IQuerySession session = store.QuerySession(Tenants.Node);
        IReadOnlyList<Definition> all = await session.Query<Definition>().ToListAsync(None);
        return [.. all.Where(d => d.Module == SoftwareSteps.Module)];
    }
}
