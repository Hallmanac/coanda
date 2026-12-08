using System.Reflection;
using System.Security.Cryptography;
using Coanda.Core;
using Coanda.Core.Parcels;
using Coanda.Daemon.SystemSteps;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Api.Middleware;
using Coanda.Daemon.Api.Portal;
using Coanda.Daemon.Attention;
using Coanda.Sdk.Commands;
using Coanda.Daemon.Flows;
using Coanda.Daemon.Identity;
using Coanda.Daemon.Definitions;
using Coanda.Daemon.Executors;
using Coanda.Daemon.FlowRuns;
using Coanda.Daemon.Modules;
using Coanda.Daemon.Parcels;
using Coanda.Daemon.Projects;
using Coanda.Daemon.Store;
using Coanda.Daemon.Transport;
using Coanda.Daemon.Triggers;
using Coanda.Daemon.Windows;
using Fisher;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Coanda.Daemon.Api;

/// <summary>
/// The daemon: the only writer to the node's record, hosting one loopback API that every surface
/// calls. Binds an ephemeral port on 127.0.0.1, writes its address and token to the node home,
/// and removes them on a clean stop.
/// </summary>
public sealed class DaemonHost
{
    public const string TokenHeader = "X-Coanda-Token";
    public const string PrincipalHeader = "X-Coanda-Principal";

    public static string Version =>
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "0.0.0";

    public static Task<RunningDaemon> StartAsync(NodeHome home, int port, CancellationToken cancellationToken) =>
        StartAsync(home, port, new DaemonOptions(), cancellationToken);

    public static async Task<RunningDaemon> StartAsync(NodeHome home, int port, DaemonOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.AgentStepLimit, TimeSpan.Zero, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.FeedFirstRetryWait, TimeSpan.Zero, nameof(options));
        if (options.ExportInterval is { } exportInterval)
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(exportInterval, TimeSpan.Zero, nameof(options));
        }

        if (options.ImportInterval is { } importInterval)
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(importInterval, TimeSpan.Zero, nameof(options));
        }

        // Before the home is touched or anything is recorded, so a refused start leaves the store as it found it.
        RequireDistinctModules(options);
        RequireHostedDefaults(home, options);

        // Narrows what an earlier run left wider, then takes the home's lock before anything touches the
        // database, holding it until the daemon stops, so a record export or rebuild never runs beside a
        // daemon, even one still starting.
        home.EnsureExists();
        HomeLock homeLock = HomeLock.Take(home, "the daemon");
        try
        {
            return await StartLockedAsync(home, port, options, homeLock, cancellationToken);
        }
        catch
        {
            homeLock.Dispose();
            throw;
        }
    }

    private static async Task<RunningDaemon> StartLockedAsync(NodeHome home, int port, DaemonOptions options, HomeLock homeLock, CancellationToken cancellationToken)
    {
        // The home was narrowed before the lock was taken; the database is created owner-only before the
        // check below or the store opens it.
        home.EnsureDatabase();
        // Made at the first start on a home and read at every later one; a home holding part of one is refused here.
        NodeIdentity identity = await NodeIdentity.EnsureAsync(home, cancellationToken);
        string[] moduleAreas = [.. options.ComposedModules.Select(m => m.Name), .. options.Modules.Keys, .. options.ModuleSettingsSchemas?.Modules ?? []];
        foreach (string module in moduleAreas)
        {
            home.EnsureModuleArea(module);
        }

        // Before the store is configured, which would add this build's tables to an old record.
        PreRenameStore.ThrowIfFound(home);
        EarlierShapes.ThrowIfFound(home);
        string token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        DateTimeOffset startedAt = DateTimeOffset.UtcNow;

        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.AddSimpleConsole(o => o.TimestampFormat = "yyyy-MM-dd HH:mm:ss ");

        // The host's line for each request quotes its address whole, query string included, so a credential a caller
        // misplaced there would reach the log; the daemon keeps no such line.
        builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
        if (options.LoggerProvider is { } provider)
        {
            builder.Logging.AddProvider(provider);
        }

        builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
        builder.Services.AddSingleton(home);
        builder.Services.AddSingleton(identity);
        builder.Services.AddSingleton(NodeOwner.Of(home));
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddCoandaStore(home);
        // The shipped gates run whatever the options name; the options add gates, never remove one.
        builder.Services.AddSingleton(new GateSet([.. GateSet.ShippedGates, .. options.Gates]));
        // Flows are validated against the core's system steps and the steps the modules switched on for
        // the flow's project describe, or every hosted module's for a definition of no project, and a
        // module step's arguments against the argument schema its module describes.
        builder.Services.AddSingleton(services => new DefinitionService(
            services.GetRequiredService<IDocumentStore>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<GateSet>(),
            services.GetRequiredService<FlowSystemSteps>().NamesAsync,
            services.GetRequiredService<FlowSystemSteps>().ArgumentCheckAsync));
        builder.Services.AddSingleton(new CredentialProfiles(options.Profiles));
        builder.Services.AddSingleton<ModuleSkills>();
        builder.Services.AddSingleton<RepoClones>();
        builder.Services.AddSingleton(new DefaultModules(options.DefaultModules ?? []));
        builder.Services.AddSingleton(new WatchedProjects(options.WatchedProjects));
        builder.Services.AddSingleton<ProjectService>();
        builder.Services.AddSingleton<AgentOverlayService>();
        builder.Services.AddSingleton<ParcelService>();
        builder.Services.AddSingleton<FlowService>();
        builder.Services.AddSingleton<IAgentExecutor>(options.Executor ?? new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>()));
        builder.Services.AddSingleton(new FlowRunAdvancerOptions(options.AgentStepLimit, options.FlowRunCheckInterval)
        {
            Advancing = options.FlowRunAdvancing,
            Reading = options.FlowRunReading,
            Pausing = options.FlowRunPausing,
            PreparingLaunches = options.FlowRunLaunchesPreparing,
            ReadingMembers = options.FlowRunMembersReading,
            RecordingAnswer = options.FlowRunAnswerRecording,
            Joining = options.FlowRunJoining,
        });
        builder.Services.AddSingleton<ICommandRunner>(options.CommandRunner ?? new NoCommandRunner());
        builder.Services.AddSingleton<FlowRunWorkers>();

        // Each module the host composed, hosted in this process behind its host adapter. It is given the
        // node home, where it finds each repo's clone by the layout, its own area, the command runner, the
        // logger factory, and the core's address and its token, which exist only once the daemon is
        // listening, and it reaches the daemon otherwise only through the core's API. Its core access is
        // a service keyed by its name.
        List<(ComposedModule Module, ModuleCoreAccess Core)> composed = [.. options.ComposedModules.Select(m => (m, new ModuleCoreAccess(m.Name)))];
        foreach ((ComposedModule module, ModuleCoreAccess core) in composed)
        {
            builder.Services.AddKeyedSingleton(module.Name, core);
            module.Register(builder.Services, services => new ModuleHostContext(
                home.Path,
                home.ModuleAreaOf(module.Name),
                core.Options,
                services.GetRequiredService<ICommandRunner>(),
                services.GetRequiredService<ILoggerFactory>()));
        }

        builder.Services.AddSingleton(services => new HostedModules(
            new Dictionary<string, ModuleHostAdapter>(
                [
                    .. composed.Select(c => new KeyValuePair<string, ModuleHostAdapter>(c.Module.Name, new ModuleHostAdapter(c.Module.Resolve(services)))),
                    .. options.Modules.Select(m => new KeyValuePair<string, ModuleHostAdapter>(m.Key, new ModuleHostAdapter(m.Value))),
                ],
                StringComparer.Ordinal),
            options.ModuleSettingsSchemas));
        builder.Services.AddSingleton(services => new FlowSystemSteps(
            [
                .. FlowSystemSteps.Core(
                    services.GetRequiredService<ParcelService>(),
                    // The registered flow run service takes the advancer, which takes these steps, so the
                    // derive-parcels step reads flow runs through one of its own with no advancer.
                    new FlowRunService(services.GetRequiredService<IDocumentStore>(), services.GetRequiredService<TimeProvider>()),
                    services.GetRequiredService<ProjectService>(),
                    services.GetRequiredService<WindowService>(),
                    services.GetRequiredService<AttentionService>(),
                    services.GetRequiredService<IAgentExecutor>(),
                    services.GetRequiredService<TimeProvider>()),
                .. options.SystemSteps,
            ],
            services.GetRequiredService<HostedModules>(),
            services.GetRequiredService<IDocumentStore>(),
            services.GetRequiredService<ModuleSettingsService>()));
        builder.Services.AddSingleton<SessionTokens>();
        builder.Services.AddSingleton<ModuleTokens>();

        // The portal's codes and sessions live in this process's memory alone, on a clock of their own that only a test
        // replaces, so a test can pass a code's minute without moving any loop's clock.
        builder.Services.AddSingleton(services => new PortalSessions(
            options.PortalClock ?? TimeProvider.System, services.GetRequiredService<ILogger<PortalSessions>>()));
        builder.Services.AddSingleton(new PortalFiles(options.PortalPath));
        // Reads each hosted module's settings schema from its describe answer whenever it is asked.
        builder.Services.AddSingleton(services => services.GetRequiredService<HostedModules>().SettingsSchemas);
        builder.Services.AddSingleton<ModuleSettingsService>();
        builder.Services.AddSingleton<FlowRunAdvancer>();
        builder.Services.AddSingleton<IFlowRunAdvancer>(services => services.GetRequiredService<FlowRunAdvancer>());
        builder.Services.AddHostedService(services => services.GetRequiredService<FlowRunAdvancer>());
        builder.Services.AddSingleton<FlowRunService>();
        builder.Services.AddSingleton<AttentionService>();
        builder.Services.AddSingleton<WindowService>();
        builder.Services.AddSingleton<LostClaims>();
        builder.Services.AddSingleton<ParcelClaimant>();
        builder.Services.AddSingleton<NodeVoucher>();
        builder.Services.AddSingleton<NodeJoiner>();
        builder.Services.AddSingleton<TriggerService>();
        builder.Services.AddSingleton(services =>
        {
            TriggerLoop loop = ActivatorUtilities.CreateInstance<TriggerLoop>(services);
            loop.FollowDecided = options.FollowDecided;
            loop.DeferredFollowStarting = options.DeferredFollowStarting;
            loop.DirectFollowStarting = options.DirectFollowStarting;
            loop.WaitedEntryStarting = options.WaitedEntryStarting;
            loop.FollowsDeferring = options.FollowsDeferring;
            loop.SubscriptionFiring = options.SubscriptionFiring;
            return loop;
        });

        // Registered after the runner, so it stops first: a start it makes while stopping is advanced on the next start.
        builder.Services.AddHostedService(services => services.GetRequiredService<TriggerLoop>());

        // A round the stop interrupts has saved only whole pages of lines, and the next start writes and pushes them.
        builder.Services.AddSingleton<LedgerExport>();
        builder.Services.AddHostedService(services => services.GetRequiredService<LedgerExport>());

        // A round the stop interrupts has stored only whole saves of lines, and the next start reads on from the last.
        builder.Services.AddSingleton<LedgerImport>();
        builder.Services.AddHostedService(services => services.GetRequiredService<LedgerImport>());

        // Sends each hosted module the watches its projects' triggers compile to, at the start and again
        // whenever what compiles changes, retrying a request the module failed to accept.
        builder.Services.AddSingleton(services => ActivatorUtilities.CreateInstance<ModuleWatches>(services, options.WatchCallLimit));
        builder.Services.AddHostedService(services => services.GetRequiredService<ModuleWatches>());

        // Registered last, so it stops first: a delivery a stop interrupts is not counted as handled and comes again.
        builder.Services.AddSingleton(services => ActivatorUtilities.CreateInstance<ModuleFeed>(services, options.FeedFirstRetryWait));
        builder.Services.AddHostedService(services => services.GetRequiredService<ModuleFeed>());

        builder.Services.AddOpenApi();

        WebApplication app = builder.Build();

        // The Host, Origin, and path checks and then the token check run first, for every call; only the endpoints the
        // portal allowlist opens skip the token. The DomainException mapping sits inside it, wrapping the endpoints.
        app.UseDaemonToken(
            token,
            app.Services.GetRequiredService<SessionTokens>(),
            app.Services.GetRequiredService<ModuleTokens>(),
            app.Services.GetRequiredService<PortalSessions>(),
            app.Services.GetRequiredService<NodeOwner>(),
            app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(PortalSessions)));
        app.UseDomainExceptionMapping();

        // Every endpoint is mapped through one group with no prefix, so each carries the portal allowlist's decision
        // for its method and route.
        RouteGroupBuilder api = app.MapGroup(string.Empty);
        ((IEndpointConventionBuilder)api).Add(PortalAllowlist.Mark);
        api.MapDaemonEndpoints();
        api.MapTypeEndpoints();
        api.MapFlowEndpoints();
        api.MapAgentEndpoints();
        api.MapDefinitionEndpoints();
        api.MapFlowRunEndpoints();
        api.MapAttentionEndpoints();
        api.MapWindowEndpoints();
        api.MapProjectEndpoints();
        api.MapProjectModuleEndpoints();
        api.MapParcelEndpoints();
        api.MapEventEndpoints();
        api.MapNodeEndpoints();
        api.MapPortalEndpoints();

        // Served in every environment: the slim builder's environment is Production unless set.
        api.MapOpenApi();

        await app.StartAsync(cancellationToken);
        int boundPort = BoundPort(app);

        try
        {
            // Each composed module calls the core's API at the address the daemon now listens on,
            // presenting a token issued to it for this start. A module handed over already built is
            // issued none.
            foreach ((ComposedModule module, ModuleCoreAccess core) in composed)
            {
                core.Connect(
                    new Uri($"http://127.0.0.1:{boundPort}"),
                    await app.Services.GetRequiredService<ModuleTokens>().ReissueAsync(module.Name, cancellationToken));
            }

            // A node that registered projects before its owner id was recorded records the id it has acted as.
            await app.Services.GetRequiredService<ProjectService>().RecordOwnerAsync(cancellationToken);

            // A project registered before modules were has the default modules switched on, before any
            // of its live flow runs reaches a module's step and before a module's start reads it.
            await app.Services.GetRequiredService<ProjectService>().SwitchOnDefaultsAsync(cancellationToken);

            // Each clone an earlier build kept under clones/ moves to the per-repo layout, and every repo
            // of every project gets its clone, once each project has its repos and before any module starts
            // or any live flow run is advanced, so no module's git command runs against a clone while the
            // core moves or makes it. The core runs no worktree command: the software module repairs a
            // moved clone's worktrees at its start sweep, below.
            await app.Services.GetRequiredService<RepoClones>().StartAsync(cancellationToken);

            // Each hosted module is waited on for health and asked to describe itself once the API it
            // calls is listening, and before anything is advertised: flows are validated against its
            // answer and module settings are read through it. A module answers health only once its own
            // start is done, so whatever a module's start sweeps of flow runs that ended or were stopped
            // while no daemon ran is done before any live flow run is advanced; the software module's
            // sweep repairs every clone's linked worktrees first, so one whose clone moved works again.
            await app.Services.GetRequiredService<HostedModules>().StartAsync(cancellationToken);

            // Types come from the store, so the modules' ones are in it before anything is served
            // or advertised: the address file is written only after this returns. Until install exists,
            // the start stands in for it, reading each module's definitions folder from its directory.
            await ImportModulesAsync(
                app.Services.GetRequiredService<DefinitionService>(), app.Services.GetRequiredService<ModuleSkills>(), options, cancellationToken);

            // Each hosted module is handed the watches its projects' triggers compile to, once the triggers
            // its own definitions ship are imported and before the address is advertised. The position the
            // watches read changes from is fixed before the first request compiles, since the API is already
            // listening; a request that fails here is sent again by the loop, which never holds the start.
            ModuleWatches watches = app.Services.GetRequiredService<ModuleWatches>();
            await watches.SendAllAsync(cancellationToken);

            // A flow version recorded before its module's argument schema refused its arguments still
            // reads, resolves, and runs; the start says which ones its module now refuses.
            await StoredFlowArguments.WarnAsync(
                app.Services.GetRequiredService<IDocumentStore>(),
                app.Services.GetRequiredService<FlowSystemSteps>(),
                app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(StoredFlowArguments)),
                cancellationToken);

            // Each module's feed position is fixed before any live flow run is advanced, so on a node
            // where a feed has never run, an end a resumed flow run records lands past the position and
            // is delivered; everything at or below it ended before this start, and the module's own
            // start, done above, has already swept what those flow runs left. Fixing it before the
            // address is advertised also keeps anything recorded through the API from landing below it.
            ModuleFeed feed = app.Services.GetRequiredService<ModuleFeed>();
            await feed.SettlePositionsAsync(cancellationToken);

            // A flow run on a parcel another node's claim already wins is stopped before anything is
            // advanced, whether or not the import loop runs: the claim may have been stored by a daemon that
            // stopped before its own import could stop the flow run. The stop lands past the feed positions
            // fixed above, so the module is given it and removes the flow run's worktree.
            await app.Services.GetRequiredService<LostClaims>().YieldAllAsync(cancellationToken);

            // Every live flow run that is not paused carries on from its current step. Only once each has been
            // requested does the check begin that advances again a flow run whose advance failed.
            FlowRunAdvancer advancer = app.Services.GetRequiredService<FlowRunAdvancer>();
            await advancer.AdvanceLiveAsync(cancellationToken);
            advancer.BeginAdvancingFailed();

            // The trigger loop's position is fixed before the address is advertised, so nothing
            // recorded through the API can land before the point it reads from.
            TriggerLoop triggers = app.Services.GetRequiredService<TriggerLoop>();
            await triggers.SettlePositionAsync(cancellationToken);
            triggers.Begin();
            feed.Begin();
            watches.Begin();
            if (options.ExportInterval is { } interval)
            {
                app.Services.GetRequiredService<LedgerExport>().Begin(interval);
            }

            if (options.ImportInterval is { } importEvery)
            {
                app.Services.GetRequiredService<LedgerImport>().Begin(importEvery);
            }

            // Saved inside the start, so a save that fails disposes the daemon it would have advertised.
            var info = new DaemonInfo(Environment.ProcessId, boundPort, token, startedAt, Version);
            info.Save(home);
            app.Lifetime.ApplicationStopped.Register(() =>
            {
                // The home's lock is released even when the address file cannot be deleted.
                try
                {
                    DaemonInfo.Delete(home);
                }
                finally
                {
                    homeLock.Dispose();
                }
            });

            return new RunningDaemon(app, info, homeLock);
        }
        catch
        {
            await RunningDaemon.StopAndDisposeAsync(app);
            throw;
        }
    }

    /// <summary>
    /// Imports the definitions of each composed module, whose manifest must name it by the name it is
    /// hosted as, the name its steps are prefixed with and projects switch it on by, then those of each
    /// module in <see cref="DaemonOptions.ModulePaths"/>, each module in one save. The skills each
    /// directory's skills folder ships are held under the module name its manifest gives.
    /// </summary>
    private static async Task ImportModulesAsync(DefinitionService definitions, ModuleSkills skills, DaemonOptions options, CancellationToken cancellationToken)
    {
        foreach (ComposedModule module in options.ComposedModules)
        {
            ModuleArtifact artifact = await ModuleArtifact.ReadAsync(module.Path, cancellationToken);
            if (!string.Equals(artifact.Module, module.Name, StringComparison.Ordinal))
            {
                throw new DomainException(
                    $"The manifest in '{module.Path}' names the module '{artifact.Module}', but it is hosted as '{module.Name}', the name its steps are prefixed with and projects switch it on by.");
            }

            await definitions.ImportAsync(artifact, cancellationToken);
            skills.Hold(artifact);
        }

        foreach (string path in options.ModulePaths)
        {
            ModuleArtifact artifact = await ModuleArtifact.ReadAsync(path, cancellationToken);
            await definitions.ImportAsync(artifact, cancellationToken);
            skills.Hold(artifact);
        }
    }

    /// <summary>
    /// Refuses two modules hosted under one name, from any mix of the modules the host composed and those
    /// handed over already built (<see cref="DaemonOptions.Modules"/>), naming the name. A module is reached
    /// by its name, its steps are prefixed with it, and projects switch it on by it, so one name can stand
    /// for one module only.
    /// </summary>
    private static void RequireDistinctModules(DaemonOptions options)
    {
        string[] hosted = [.. options.ComposedModules.Select(m => m.Name), .. options.Modules.Keys];
        if (hosted.GroupBy(m => m, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is not { Key: { } duplicated })
        {
            return;
        }

        throw new DomainException(
            $"The daemon was given more than one module named '{duplicated}'; a module is hosted, prefixes its steps, and is switched on for a project by its name, so each module it hosts must have a name of its own.");
    }

    /// <summary>
    /// Refuses a default module (<see cref="DaemonOptions.DefaultModules"/>) the daemon does not host,
    /// naming the node configuration the list is read from, the module, and the modules it does host:
    /// those the host composed and those handed over already built. Nothing describes a module yet, and
    /// nothing needs to, since the names are known before any module starts.
    /// </summary>
    private static void RequireHostedDefaults(NodeHome home, DaemonOptions options)
    {
        string[] hosted = [.. options.ComposedModules.Select(m => m.Name), .. options.Modules.Keys];
        if ((options.DefaultModules ?? []).FirstOrDefault(m => !hosted.Contains(m, StringComparer.Ordinal)) is not { } missing)
        {
            return;
        }

        throw new DomainException(
            $"The node configuration {home.ConfigurationPath} names the module '{missing}' in \"defaultModules\", which this daemon does not host; it {HostedModules.Listing(hosted)}.");
    }

    private static int BoundPort(WebApplication app)
    {
        IServerAddressesFeature? addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>();
        string address = addresses?.Addresses.FirstOrDefault() ?? throw new InvalidOperationException("The daemon bound no address.");
        return new Uri(address).Port;
    }
}

public sealed class RunningDaemon(WebApplication app, DaemonInfo info, HomeLock homeLock) : IAsyncDisposable
{
    private int disposed;

    public DaemonInfo Info { get; } = info;

    /// <summary>The daemon's services, so a test can write through a service no endpoint exposes yet.</summary>
    internal IServiceProvider Services => app.Services;

    public Task WaitForShutdownAsync(CancellationToken cancellationToken) => app.WaitForShutdownAsync(cancellationToken);

    public async Task StopAsync(CancellationToken cancellationToken) => await app.StopAsync(cancellationToken);

    /// <summary>
    /// Stops the daemon if nothing has stopped it yet and disposes it, then releases the home's lock it held
    /// from the start of its start. A second call does nothing.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 1)
        {
            return;
        }

        try
        {
            await StopAndDisposeAsync(app);
        }
        finally
        {
            homeLock.Dispose();
        }
    }

    /// <summary>
    /// Stops a started daemon that has not stopped, then disposes it. Disposing alone runs no hosted service's
    /// stop, so every loop a disposed daemon had begun would go on polling a store that is gone.
    /// </summary>
    internal static async Task StopAndDisposeAsync(WebApplication app)
    {
        try
        {
            if (!app.Lifetime.ApplicationStopped.IsCancellationRequested)
            {
                // Disposing takes no token; the host's own shutdown timeout bounds the stop.
                await app.StopAsync(CancellationToken.None);
            }
        }
        finally
        {
            await app.DisposeAsync();
        }
    }
}
