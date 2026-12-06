using Coanda.Core;
using Coanda.Core.Definitions;
using Coanda.Core.Registry;
using Coanda.Core.Types;
using Coanda.Daemon.Api;
using Coanda.Daemon.Modules;
using Coanda.Daemon.Store;
using Coanda.Sdk.Contract;
using Fisher;
using JasperFx.Events.Documents;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Daemon.Modules;

/// <summary>
/// A module with no code of its own is composed as the SDK's stock module built from its directory
/// (<see cref="ComposedModule.Stock"/>): any number of them are hosted beside one another, each describing
/// no steps with its own manifest's version, each one's definitions imported in module scope and its skills
/// held under its own name, and one whose manifest names another module is refused at start.
/// </summary>
public sealed class StockModuleHostingTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task Two_stock_modules_are_hosted_each_describing_no_steps_with_its_own_definitions_and_skills()
    {
        using var temp = new TemporaryHome();
        using StandInModuleDirectory notes = StandInModuleDirectory.Write("notes", "1.2.0", ModuleDefinition.FromParcelType(TypeNamed("memo")));
        using StandInModuleDirectory atlas = StandInModuleDirectory.Write("atlas", "3.0.0", ModuleDefinition.FromParcelType(TypeNamed("chart")));
        string jot = notes.WriteSkill("jot", "Jot it down.");
        string plot = atlas.WriteSkill("plot", "Plot it.");
        var options = new DaemonOptions { ComposedModules = [ComposedModule.Stock("notes", notes.Path), ComposedModule.Stock("atlas", atlas.Path)] };

        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, options, None);

        HostedModules hosted = daemon.Services.GetRequiredService<HostedModules>();
        Assert.Contains("notes", hosted.Names);
        Assert.Contains("atlas", hosted.Names);
        foreach ((string module, string version) in new[] { ("notes", "1.2.0"), ("atlas", "3.0.0") })
        {
            DescribeAnswer? answer = hosted.DescribeOf(module);
            Assert.NotNull(answer);
            Assert.Equal((ModuleApi.Version, version), (answer.ModuleApiVersion, answer.Version));
            Assert.Empty(answer.Steps);
            Assert.Empty(answer.EventKinds);
            Assert.Empty(answer.Subscriptions);
            Assert.Empty(answer.SettingsSchema.Replicated);
            Assert.Null(answer.SettingsSchema.CredentialProfile);
        }

        List<Definition> imported;
        await using (IQuerySession session = daemon.Services.GetRequiredService<IDocumentStore>().QuerySession(Tenants.Node))
        {
            imported = [.. await session.Query<Definition>().ToListAsync(None)];
        }

        Definition memo = Assert.Single(imported, d => d.Module == "notes");
        Assert.Equal(("memo", DefinitionScope.Module, "1.2.0"), (memo.Name, memo.Scope, memo.ModuleVersion));
        Definition chart = Assert.Single(imported, d => d.Module == "atlas");
        Assert.Equal(("chart", DefinitionScope.Module, "3.0.0"), (chart.Name, chart.Scope, chart.ModuleVersion));

        ModuleSkills skills = daemon.Services.GetRequiredService<ModuleSkills>();
        Assert.Equal([new ModuleSkill("jot", jot)], skills.Of("notes"));
        Assert.Equal([new ModuleSkill("plot", plot)], skills.Of("atlas"));
    }

    [Fact]
    public async Task A_stock_module_whose_manifest_names_another_module_is_refused_at_start()
    {
        using var temp = new TemporaryHome();
        using StandInModuleDirectory notes = StandInModuleDirectory.Write("jottings", "1.0.0");
        var options = new DaemonOptions { ComposedModules = [ComposedModule.Stock("notes", notes.Path)] };

        DomainException refused = await Assert.ThrowsAsync<DomainException>(() => Daemons.StartAsync(temp.Home, options, None));

        Assert.Equal(
            $"The manifest in '{notes.Path}' names the module 'jottings', but it is hosted as 'notes', the name its steps are prefixed with and projects switch it on by.",
            refused.Message);
        Assert.False(File.Exists(temp.Home.DaemonInfoPath));
    }

    private static ParcelType TypeNamed(string name) => SoftwareTypes.UnownedTask with { Name = name, FlowBindings = [] };
}
