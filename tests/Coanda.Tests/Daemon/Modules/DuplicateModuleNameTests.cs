using Coanda.Cli;
using Coanda.Core;
using Coanda.Daemon.Api;
using Coanda.Daemon.Modules;
using Coanda.Modules.Software;
using Coanda.Sdk.Hosting;

namespace Coanda.Tests.Daemon.Modules;

/// <summary>
/// A daemon given two modules under one name, whether composed as stock modules, composed with code, or
/// handed over already built, refuses to start with a message naming the name, before it writes anything.
/// </summary>
public sealed class DuplicateModuleNameTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task Two_stock_modules_under_one_name_stop_the_start_naming_it()
    {
        using var temp = new TemporaryHome();
        var options = new DaemonOptions
        {
            ComposedModules = [ComposedModule.Stock("notes", ModuleComposition.RecordModulePath), ComposedModule.Stock("notes", ModuleComposition.RecordModulePath)],
        };

        DomainException refused = await Assert.ThrowsAsync<DomainException>(() => DaemonHost.StartAsync(temp.Home, 0, options, None));

        Refuses("notes", refused, temp);
    }

    [Fact]
    public async Task A_stock_module_under_the_name_of_a_module_composed_with_code_stops_the_start_naming_it()
    {
        using var temp = new TemporaryHome();
        var options = new DaemonOptions { ComposedModules = [ComposedModule.Stock(SoftwareSteps.Module, ModuleComposition.RecordModulePath)] };

        DomainException refused = await Assert.ThrowsAsync<DomainException>(() => Daemons.StartAsync(temp.Home, options, None));

        Refuses(SoftwareSteps.Module, refused, temp);
    }

    [Fact]
    public async Task A_module_handed_over_built_under_the_name_of_a_composed_one_stops_the_start_naming_it()
    {
        using var temp = new TemporaryHome();
        var options = new DaemonOptions { Modules = new Dictionary<string, IModule> { [ModuleComposition.RecordModule] = new FeedModule([]) } };

        DomainException refused = await Assert.ThrowsAsync<DomainException>(() => Daemons.StartAsync(temp.Home, options, None));

        Refuses(ModuleComposition.RecordModule, refused, temp);
    }

    private static void Refuses(string name, DomainException refused, TemporaryHome temp)
    {
        Assert.Equal(
            $"The daemon was given more than one module named '{name}'; a module is hosted, prefixes its steps, and is switched on for a project by its name, so each module it hosts must have a name of its own.",
            refused.Message);
        Assert.False(File.Exists(temp.Home.DaemonInfoPath));
    }
}
