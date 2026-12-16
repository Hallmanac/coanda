using System.Text.Json;
using Coanda.Cli;
using Coanda.Core;
using Coanda.Core.FlowRuns;
using Coanda.Core.Flows;
using Coanda.Core.Parcels;
using Coanda.Core.Parcels.Events;
using Coanda.Core.Projects;
using Coanda.Core.Projects.Events;
using Coanda.Core.Registry;
using Coanda.Daemon;
using Coanda.Daemon.Api;
using Coanda.Daemon.FlowRuns;
using Coanda.Daemon.Modules;
using Coanda.Daemon.Parcels;
using Coanda.Daemon.Projects;
using Coanda.Daemon.SystemSteps;
using Coanda.Modules.Software;
using Coanda.Sdk.Commands;
using Coanda.Sdk.Contract;
using Coanda.Tests.Daemon;
using Coanda.Tests.Daemon.Commands;
using Coanda.Tests.Daemon.FlowRuns;
using Coanda.Tests.Modules.Software.GitHub;
using Fisher;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Coanda.Tests.Modules.Software;

/// <summary>
/// A running daemon hosting the software module, for a test that dispatches one of the module's steps
/// directly: the module runs its commands on <see cref="Runner"/> and reaches GitHub through the fake
/// <see cref="GitHub"/>, and reads and writes through the daemon's API as the software module. The
/// projects it registers have the module switched on, and each holds <see cref="Steps"/>, a flow with
/// one step per software step, so a flow run can sit in a step and hold its dispatch.
/// </summary>
internal sealed class SoftwareNode : IAsyncDisposable
{
    public const string Project = "alpha";

    private static readonly CancellationToken None = CancellationToken.None;

    private readonly TemporaryHome temp;
    private bool disposed;

    private SoftwareNode(TemporaryHome temp, RunningDaemon daemon, ScriptedCommandRunner runner, FakeGitHub github)
    {
        this.temp = temp;
        Daemon = daemon;
        Runner = runner;
        GitHub = github;
    }

    /// <summary>A flow whose steps are the module's eight, each named as the build, merge, and discovery flows name it, every one ending on any verdict it answers.</summary>
    public static Flow Steps { get; } = new()
    {
        Name = "steps",
        Accepts = ["task"],
        Outcome = "stepped",
        Budget = 1m,
        SpawnCap = 1,
        Steps =
        [
            Step("worktree", SoftwareSteps.Worktree, "done"),
            Step("gates", SoftwareSteps.Gates, "done", "failed"),
            Step("review-diff", SoftwareSteps.ReviewDiff, "done"),
            Step("open-pr", SoftwareSteps.OpenPr, "opened"),
            Step("gated-merge", SoftwareSteps.GatedMerge, "merged", "pending", "behind"),
            Step("rebase", SoftwareSteps.Rebase, "done"),
            Step("checkout", SoftwareSteps.Checkout, "done"),
            Step("pull-request-diff", SoftwareSteps.PullRequestDiff, "done"),
        ],
    };

    public RunningDaemon Daemon { get; }

    public ScriptedCommandRunner Runner { get; }

    public FakeGitHub GitHub { get; }

    public NodeHome Home => temp.Home;

    public IServiceProvider Services => Daemon.Services;

    public IDocumentStore Store => Services.GetRequiredService<IDocumentStore>();

    public ParcelService Parcels => Services.GetRequiredService<ParcelService>();

    public ProjectService Projects => Services.GetRequiredService<ProjectService>();

    /// <summary>A flow run service of the test's own on the daemon's store, which hands nothing to the daemon's advancer.</summary>
    public FlowRunService FlowRuns => new(Store, TimeProvider.System);

    /// <summary>The daemon's workers, which the module feed holds a flow run's ended or stopped delivery on.</summary>
    public FlowRunWorkers Workers => Services.GetRequiredService<FlowRunWorkers>();

    /// <summary>
    /// Delivers to the module, as the module feed would, that the flow run <paramref name="flowRunId"/>
    /// ended, for a flow run the store need not hold, so the module removes its worktree.
    /// </summary>
    public Task DeliverEndAsync(Guid flowRunId, string project = Project) =>
        Services.GetRequiredService<SoftwareModule>().FeedAsync(new FeedDelivery([new FeedEvent.FlowRunEnded(project, 1, flowRunId)]), None);

    /// <summary>
    /// Starts a node whose module runs commands on <paramref name="runner"/> and reaches GitHub through
    /// <paramref name="github"/>, or through <paramref name="handler"/> when one is given, with the
    /// projects <paramref name="projects"/> (<see cref="Project"/> when none) registered, its log also
    /// going to <paramref name="log"/> when one is given, the module checking a watched project for moved
    /// bases every <paramref name="baseMoveInterval"/> and for review requests every <paramref name="reviewRequestInterval"/>
    /// when one is given, the node watching only <paramref name="watchedProjects"/> when they are given, and the node hosting
    /// the software module directory <paramref name="modulePath"/> when one is given and <see cref="SoftwareModules.WithoutTriggers"/>,
    /// the <see cref="Daemons"/> default, otherwise; a test that needs the shipped triggers names
    /// <see cref="SoftwareModules.WithoutRefineBinding"/>. Registering a project makes the core's clone of
    /// its repo through <paramref name="runner"/>; those commands are forgotten once the node is started,
    /// so a test reads only what its own steps run, against the clone the core made.
    /// </summary>
    public static async Task<SoftwareNode> StartAsync(
        ScriptedCommandRunner? runner = null,
        FakeGitHub? github = null,
        Func<HttpMessageHandler>? handler = null,
        TimeSpan? gatesCommandLimit = null,
        RecordingLogger? log = null,
        TimeSpan? baseMoveInterval = null,
        TimeSpan? reviewRequestInterval = null,
        IReadOnlyList<string>? watchedProjects = null,
        string? modulePath = null,
        params string[] projects)
    {
        var temp = new TemporaryHome();
        runner ??= new ScriptedCommandRunner();
        github ??= new FakeGitHub();
        RunningDaemon daemon = await Daemons.StartAsync(
            temp.Home,
            new DaemonOptions
            {
                CommandRunner = runner,
                LoggerProvider = log,
                WatchedProjects = watchedProjects,
            },
            new SoftwareHosting
            {
                GitHubHandler = handler ?? github.Handler,
                GatesCommandLimit = gatesCommandLimit ?? ModuleComposition.DefaultGatesCommandLimit,
                BaseMoveInterval = baseMoveInterval ?? SoftwareModuleOptions.DefaultBaseMoveInterval,
                ReviewRequestInterval = reviewRequestInterval ?? SoftwareModuleOptions.DefaultReviewRequestInterval,
                ModulePath = modulePath,
            },
            None);
        var node = new SoftwareNode(temp, daemon, runner, github);
        try
        {
            foreach (string project in projects.Length == 0 ? [Project] : projects)
            {
                await RegisteredProjects.AddAsync(daemon, project, None);
                await Publishing.FlowAsync(daemon, project, Steps);
            }
        }
        catch
        {
            // the caller is never handed the node, so nothing else would stop its daemon or remove its home
            await node.DisposeAsync();
            throw;
        }

        runner.ForgetCommands();
        return node;
    }

    /// <summary>
    /// A software module of its own over this node's home, command runner, GitHub, and core, built as the
    /// daemon builds its own, so it holds nothing the daemon's module learned in memory: what a restart
    /// of the daemon would start with. It runs its commands on <paramref name="runner"/> when one is
    /// given, and on <see cref="Runner"/> otherwise, and checks a watched project for moved bases every
    /// <paramref name="baseMoveInterval"/> and for review requests every <paramref name="reviewRequestInterval"/>
    /// when one is given. The caller disposes it.
    /// </summary>
    public SoftwareModule FreshModule(ICommandRunner? runner = null, TimeSpan? baseMoveInterval = null, TimeSpan? reviewRequestInterval = null) => new(new SoftwareModuleOptions
    {
        HomePath = Home.Path,
        ProfilesPath = Home.ModuleAreaOf(SoftwareSteps.Module),
        CoreApi = Services.GetRequiredKeyedService<ModuleCoreAccess>(SoftwareSteps.Module).Options,
        CommandRunner = runner ?? Runner,
        GitHubHandler = GitHub.Handler,
        LoggerFactory = Services.GetRequiredService<ILoggerFactory>(),
        GatesCommandLimit = ModuleComposition.DefaultGatesCommandLimit,
        BaseMoveInterval = baseMoveInterval ?? SoftwareModuleOptions.DefaultBaseMoveInterval,
        ReviewRequestInterval = reviewRequestInterval ?? SoftwareModuleOptions.DefaultReviewRequestInterval,
    });

    /// <summary>Gives the software module's setting <paramref name="name"/> the value <paramref name="value"/> in <paramref name="project"/>, as the owner would.</summary>
    public Task<ModuleSettingsShown> SetAsync(string project, string name, object value) =>
        Services.GetRequiredService<ModuleSettingsService>().SetAsync(
            Principal.LocalOwner, project, SoftwareSteps.Module, name, JsonSerializer.SerializeToElement(value), None);

    /// <summary>
    /// Registers <paramref name="project"/> with one repo at <paramref name="remote"/>, written straight to the
    /// store as a build before the credentials rule recorded it, since registration now refuses a remote carrying
    /// credentials; switches the software module on, gives it <see cref="RegisteredProjects.Settings"/>, and has the
    /// core make the repo's clone, as the next start would.
    /// </summary>
    public async Task RegisterEarlierAsync(string project, string remote)
    {
        var registered = new ProjectRegistered(Ids.New(), project, [ProjectRepo.FromRemote(remote)], Principal.LocalOwner.Id, DateTimeOffset.UtcNow);
        Coanda.Core.Projects.Project created = Coanda.Core.Projects.Project.Create(registered);
        ProjectModulesSet on = ProjectDecider.SetModules(project, created, [SoftwareSteps.Module], Principal.LocalOwner.Id, registered.RegisteredAt);
        await using (IDocumentSession session = Store.LightweightSession(project))
        {
            session.Events.StartStream<Coanda.Core.Projects.Project>(registered.ProjectId, registered, on);
            await session.SaveChangesAsync(None);
        }

        await Services.GetRequiredService<RepoClones>().EnsureAsync(created, None);
        foreach (ModuleSettingValue setting in RegisteredProjects.Settings)
        {
            await Services.GetRequiredService<ModuleSettingsService>().SetAsync(Principal.LocalOwner, project, setting.Module, setting.Name, setting.Value, None);
        }
    }

    public async Task<Parcel> TaskAsync(string title, string project = Project) =>
        await Parcels.AddAsync(Principal.LocalOwner, project, "task", title, null, None);

    /// <summary>
    /// Starts a flow run of <see cref="Steps"/> on the parcel, moves it into <paramref name="step"/>, and
    /// records a dispatch of that step, which the flow run then holds; nothing advances the flow run. A
    /// parcel id the project holds no parcel by is given a task first, as a dispatch does.
    /// </summary>
    public async Task<(Guid FlowRunId, Guid DispatchId)> HeldAsync(Guid parcelId, string step, string project = Project)
    {
        await EnsureTaskAsync(project, parcelId);
        FlowRunService flowRuns = FlowRuns;
        FlowRun started = await flowRuns.StartAsync(Principal.LocalOwner, project, parcelId, Steps.Name, None);
        if (started.CurrentStep != step)
        {
            await flowRuns.StartStepAsync(Principal.LocalOwner, project, started.Id, step, None);
        }

        FlowRun dispatched = await flowRuns.DispatchedAsync(Principal.LocalOwner, project, started.Id, step, None);
        return (started.Id, dispatched.Current?.DispatchId ?? throw new InvalidOperationException("The flow run holds no dispatch."));
    }

    /// <summary>Stops the flow run, as a person would, so another can start on its parcel.</summary>
    public Task StopAsync(Guid flowRunId, string project = Project) =>
        FlowRuns.StopAsync(Principal.LocalOwner, project, flowRunId, "the test is done with it", None);

    /// <summary>
    /// Dispatches the module's step <paramref name="step"/> for the flow run <paramref name="flowRunId"/>
    /// on the parcel <paramref name="parcelId"/>, under <paramref name="dispatchId"/> or a new id, and
    /// gives its answer as the daemon records it. The daemon's own module performs the step unless
    /// <paramref name="module"/> names another. The dispatch is of the step's first visit unless
    /// <paramref name="visit"/> names a later one, as a flow run that enters the step again dispatches.
    /// </summary>
    public async Task<SystemStepAnswer> DispatchAsync(
        string step,
        Guid parcelId,
        Guid flowRunId,
        Guid? dispatchId = null,
        string project = Project,
        CancellationToken? cancellationToken = null,
        SoftwareModule? module = null,
        int visit = 1)
    {
        await EnsureTaskAsync(project, parcelId);
        var request = new DispatchRequest(
            project, parcelId, flowRunId, step, visit, dispatchId ?? Ids.New(), Resumed: false,
            Home.FlowRunWorkPath(project, flowRunId), new Dictionary<string, JsonElement>());
        DispatchAnswer answer = await (module ?? Services.GetRequiredService<SoftwareModule>()).DispatchAsync(request, cancellationToken ?? None);
        return answer switch
        {
            DispatchAnswer.Done done => Checked(step, JsonSerializer.SerializeToElement(done.Result, ModuleJson.Options)),
            DispatchAnswer.Paused paused => new SystemStepAnswer.Paused(paused.Reason, paused.Lever),
            DispatchAnswer.Running => new SystemStepAnswer.Running(),
            _ => throw new InvalidOperationException($"The module answered {answer.GetType().Name}."),
        };
    }

    /// <summary>
    /// The done result <paramref name="result"/> of the step <paramref name="step"/>, once it meets the
    /// result schema the hosted module describes for the step, as the core's system step path checks it
    /// before it records the result; a test that reaches the module directly would otherwise skip that check.
    /// </summary>
    private SystemStepAnswer.Done Checked(string step, JsonElement result)
    {
        IReadOnlyList<string> refusals = Services.GetRequiredService<HostedModules>().RefusalsOf(SoftwareSteps.Module, step, result);
        Assert.True(refusals.Count == 0, $"The result {result.GetRawText()} of step '{step}' fails its result schema: {string.Join("; ", refusals)}.");
        return new SystemStepAnswer.Done(result);
    }

    /// <summary>
    /// Writes a task with the id <paramref name="parcelId"/> straight to the store when the project holds
    /// no parcel by that id, as a test that names a parcel by an id of its own expects one to exist: the
    /// module's steps read the task to find the repo it works in. A project the store holds no record of
    /// is left alone, so the step meets the core's own refusal.
    /// </summary>
    private async Task EnsureTaskAsync(string project, Guid parcelId)
    {
        if (await ProjectService.FindAsync(Store, project, None) is null)
        {
            return;
        }

        await using IDocumentSession session = Store.LightweightSession(project);
        if (await session.LoadAsync<Parcel>(parcelId, None) is not null)
        {
            return;
        }

        ParcelCreated created = ParcelDecider.Create(SoftwareTypes.Task, GateSet.Shipped, project, "Named by the test", null, Principal.LocalOwner.Id, DateTimeOffset.UtcNow)
            with { ParcelId = parcelId };
        session.Events.StartStream<Parcel>(parcelId, created);
        await session.SaveChangesAsync(None);
    }

    /// <summary>
    /// Stops and disposes the daemon and removes the home, once: a test class disposing the node a test
    /// already disposed, because the node that test started in its place failed to start, disposes nothing again.
    /// The daemon is disposed even when its stop throws, and the home is removed only once the daemon is
    /// disposed, so a failed stop never leaves the home removed under a daemon still holding it.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (disposed)
        {
            return;
        }

        try
        {
            await Daemon.StopAsync(None);
        }
        finally
        {
            await Daemon.DisposeAsync();
            disposed = true;
        }

        temp.Dispose();
    }

    private static FlowStep Step(string name, string systemStep, params string[] verdicts) => new()
    {
        Name = name,
        SystemStep = systemStep,
        Transitions = [.. verdicts.Select(v => new FlowTransition { Field = "verdict", Value = FlowValue.Of(v), VisitCap = 1, Target = Flow.End })],
    };
}
