using Coanda.Cli;
using Coanda.Core.Definitions;
using Coanda.Core.Projects;
using Coanda.Core.Registry;
using Coanda.Daemon.Api;
using Coanda.Daemon.Definitions;
using Coanda.Daemon.Modules;
using Coanda.Daemon.Store;
using Coanda.Modules.Software;
using Coanda.Sdk.Client;
using Coanda.Sdk.Contract;
using Coanda.Sdk.Hosting;
using Coanda.Tests.Daemon;
using Coanda.Tests.Daemon.Commands;
using Coanda.Tests.Daemon.Modules;
using Coanda.Tests.Modules.Software.GitHub;
using Fisher;
using JasperFx.Events.Documents;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Cli;

/// <summary>
/// The executable composes the software, record, and evals modules and hands them to the daemon
/// (<see cref="ModuleComposition"/>): a daemon started through that composition hosts all three, imports their
/// definitions in module scope, issues each a core token, and switches the software module alone on for a
/// newly registered project, while a module handed to the daemon already built gets a module area and no
/// core token. The record and evals modules have no code of their own and are each hosted as the SDK's stock module.
/// </summary>
public sealed class ModuleCompositionTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task A_daemon_started_through_the_composition_hosts_the_software_module_imports_its_definitions_in_module_scope_and_switches_it_on_for_a_new_project()
    {
        using var temp = new TemporaryHome();
        DaemonOptions options = ModuleComposition.Compose(
            new DaemonOptions { CommandRunner = new ScriptedCommandRunner() },
            new SoftwareHosting { GitHubHandler = new FakeGitHub().Handler });

        await using RunningDaemon daemon = await DaemonHost.StartAsync(temp.Home, 0, options, None);

        Assert.Equal(
            [ModuleComposition.EvalsModule, ModuleComposition.RecordModule, SoftwareSteps.Module],
            daemon.Services.GetRequiredService<HostedModules>().Names.Order(StringComparer.Ordinal));
        Assert.IsType<SoftwareModule>(daemon.Services.GetRequiredService<SoftwareModule>());
        Assert.True(Directory.Exists(temp.Home.ModuleAreaOf(SoftwareSteps.Module)));

        // The module's core access was connected with a token that resolves to the module's own principal.
        CoreApiOptions core = daemon.Services.GetRequiredKeyedService<ModuleCoreAccess>(SoftwareSteps.Module).Options();
        Assert.Equal(new Uri(daemon.Info.BaseAddress), core.Address);
        Principal? module = await daemon.Services.GetRequiredService<ModuleTokens>().ResolveAsync(core.Token, None);
        Assert.Equal((Role.Module, SoftwareSteps.Module), (module?.Role, module?.Module));

        List<Definition> imported;
        await using (IQuerySession session = daemon.Services.GetRequiredService<IDocumentStore>().QuerySession(Tenants.Node))
        {
            imported = [.. await session.Query<Definition>().ToListAsync(None)];
        }

        Assert.Equal(SoftwareDefinitions.All.Count, imported.Count(d => d.Module == SoftwareSteps.Module));
        Assert.All(imported.Where(d => d.Module == SoftwareSteps.Module), d => Assert.Equal(DefinitionScope.Module, d.Scope));
        Assert.Equal(SoftwareDefinitions.All.Count + RecordDefinitions.All.Count + EvalsDefinitions.All.Count, imported.Count);

        Project registered = await RegisteredProjects.AddAsync(daemon, "alpha", None);
        Assert.Equal([SoftwareSteps.Module], registered.Modules);
    }

    [Fact]
    public async Task A_daemon_started_through_the_composition_hosts_the_record_module_as_a_stock_module_beside_the_software_module_and_imports_its_types_in_module_scope()
    {
        using var temp = new TemporaryHome();
        DaemonOptions options = ModuleComposition.Compose(
            new DaemonOptions { CommandRunner = new ScriptedCommandRunner() },
            new SoftwareHosting { GitHubHandler = new FakeGitHub().Handler });

        await using RunningDaemon daemon = await DaemonHost.StartAsync(temp.Home, 0, options, None);

        HostedModules hosted = daemon.Services.GetRequiredService<HostedModules>();
        Assert.Contains(SoftwareSteps.Module, hosted.Names);
        Assert.Contains(ModuleComposition.RecordModule, hosted.Names);
        StockModule record = daemon.Services.GetRequiredKeyedService<StockModule>(ModuleComposition.RecordModule);
        Assert.Equal((ModuleComposition.RecordModule, ModuleComposition.RecordModulePath), (record.Name, record.DirectoryPath));
        DescribeAnswer? described = hosted.DescribeOf(ModuleComposition.RecordModule);
        Assert.NotNull(described);
        Assert.Equal(RecordDefinitions.Manifest.Version, described.Version);
        Assert.Empty(described.Steps);
        Assert.Empty(described.EventKinds);
        Assert.Empty(described.Subscriptions);
        Assert.True(Directory.Exists(temp.Home.ModuleAreaOf(ModuleComposition.RecordModule)));

        // The record module's core access was connected with a token that resolves to its own principal.
        CoreApiOptions core = daemon.Services.GetRequiredKeyedService<ModuleCoreAccess>(ModuleComposition.RecordModule).Options();
        Principal? principal = await daemon.Services.GetRequiredService<ModuleTokens>().ResolveAsync(core.Token, None);
        Assert.Equal((Role.Module, ModuleComposition.RecordModule), (principal?.Role, principal?.Module));

        List<Definition> imported;
        await using (IQuerySession session = daemon.Services.GetRequiredService<IDocumentStore>().QuerySession(Tenants.Node))
        {
            imported = [.. await session.Query<Definition>().ToListAsync(None)];
        }

        Assert.Equivalent(
            RecordDefinitions.All.Select(d => (d.Kind, d.Name, d.ContentHash, DefinitionScope.Module, DefinitionStatus.Published, RecordDefinitions.Manifest.Version)),
            imported.Where(d => d.Module == ModuleComposition.RecordModule).Select(d => (d.Kind, d.Name, d.ContentHash, d.Scope, d.Status, d.ModuleVersion)),
            strict: true);
    }

    [Fact]
    public async Task A_daemon_started_through_the_composition_hosts_the_evals_module_as_a_stock_module_and_imports_its_three_definitions_in_module_scope()
    {
        using var temp = new TemporaryHome();
        DaemonOptions options = ModuleComposition.Compose(
            new DaemonOptions { CommandRunner = new ScriptedCommandRunner() },
            new SoftwareHosting { GitHubHandler = new FakeGitHub().Handler });

        await using RunningDaemon daemon = await DaemonHost.StartAsync(temp.Home, 0, options, None);

        HostedModules hosted = daemon.Services.GetRequiredService<HostedModules>();
        StockModule evals = daemon.Services.GetRequiredKeyedService<StockModule>(ModuleComposition.EvalsModule);
        Assert.Equal((ModuleComposition.EvalsModule, ModuleComposition.EvalsModulePath), (evals.Name, evals.DirectoryPath));
        DescribeAnswer? described = hosted.DescribeOf(ModuleComposition.EvalsModule);
        Assert.NotNull(described);
        Assert.Equal(EvalsDefinitions.Manifest.Version, described.Version);
        Assert.Empty(described.Steps);
        Assert.Empty(described.EventKinds);
        Assert.Empty(described.Subscriptions);
        Assert.True(Directory.Exists(temp.Home.ModuleAreaOf(ModuleComposition.EvalsModule)));

        CoreApiOptions core = daemon.Services.GetRequiredKeyedService<ModuleCoreAccess>(ModuleComposition.EvalsModule).Options();
        Principal? principal = await daemon.Services.GetRequiredService<ModuleTokens>().ResolveAsync(core.Token, None);
        Assert.Equal((Role.Module, ModuleComposition.EvalsModule), (principal?.Role, principal?.Module));

        List<Definition> imported;
        await using (IQuerySession session = daemon.Services.GetRequiredService<IDocumentStore>().QuerySession(Tenants.Node))
        {
            imported = [.. await session.Query<Definition>().ToListAsync(None)];
        }

        Assert.Equivalent(
            EvalsDefinitions.All.Select(d => (d.Kind, d.Name, d.ContentHash, DefinitionScope.Module, DefinitionStatus.Published, EvalsDefinitions.Manifest.Version)),
            imported.Where(d => d.Module == ModuleComposition.EvalsModule).Select(d => (d.Kind, d.Name, d.ContentHash, d.Scope, d.Status, d.ModuleVersion)),
            strict: true);

        // The evals module is off for a newly registered project until an owner switches it on.
        Project registered = await RegisteredProjects.AddAsync(daemon, "alpha", None);
        Assert.DoesNotContain(ModuleComposition.EvalsModule, registered.Modules);
    }

    [Fact]
    public async Task A_module_handed_to_the_daemon_already_built_gets_a_module_area_and_no_core_token()
    {
        using var temp = new TemporaryHome();
        var options = new DaemonOptions { Modules = new Dictionary<string, IModule> { ["cms"] = new FeedModule([]) } };

        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, options, None);

        Assert.Equal(
            ["cms", ModuleComposition.EvalsModule, ModuleComposition.RecordModule, SoftwareSteps.Module],
            daemon.Services.GetRequiredService<HostedModules>().Names.Order(StringComparer.Ordinal));
        Assert.True(Directory.Exists(temp.Home.ModuleAreaOf("cms")));
        Assert.Null(daemon.Services.GetKeyedService<ModuleCoreAccess>("cms"));
        await using IQuerySession session = daemon.Services.GetRequiredService<IDocumentStore>().QuerySession(Tenants.Node);
        Assert.Equal(
            [ModuleComposition.EvalsModule, ModuleComposition.RecordModule, SoftwareSteps.Module],
            (await session.Query<ModuleTokenRecord>().ToListAsync(None)).Select(r => r.Module).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Two_composed_modules_of_one_type_are_refused_before_the_daemon_listens()
    {
        using var temp = new TemporaryHome();
        var options = new DaemonOptions
        {
            ComposedModules =
            [
                ComposedModule.Of("other", ModuleComposition.SoftwareModulePath, _ => new FeedModule([])),
                ComposedModule.Of("cms", ModuleComposition.SoftwareModulePath, _ => new FeedModule([])),
            ],
        };

        InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(() => DaemonHost.StartAsync(temp.Home, 0, options, None));

        Assert.Equal("The module 'cms' is composed as a FeedModule, and another composed module already is; the daemon hosts one module of each type.", refused.Message);
        Assert.False(File.Exists(temp.Home.DaemonInfoPath));
    }

    [Fact]
    public void The_composition_switches_on_the_software_module_alone_when_the_options_name_no_default_modules()
    {
        DaemonOptions options = ModuleComposition.Compose(new DaemonOptions(), new SoftwareHosting());

        Assert.Equal([SoftwareSteps.Module], options.DefaultModules);
    }

    [Theory]
    [InlineData("")]
    [InlineData("cms")]
    [InlineData("cms software")]
    public void The_composition_keeps_the_default_modules_the_options_name(string list)
    {
        string[] named = list.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        DaemonOptions options = ModuleComposition.Compose(new DaemonOptions { DefaultModules = named }, new SoftwareHosting());

        Assert.Equal(named, options.DefaultModules);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_gates_command_limit_that_is_not_positive_is_refused_before_the_daemon_starts(int seconds) =>
        // coa daemon run composes its options before it starts the daemon, so the refusal comes first.
        Assert.Throws<ArgumentOutOfRangeException>(
            () => ModuleComposition.Compose(new DaemonOptions(), new SoftwareHosting { GatesCommandLimit = TimeSpan.FromSeconds(seconds) }));
}
