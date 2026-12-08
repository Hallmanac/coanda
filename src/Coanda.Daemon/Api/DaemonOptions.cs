using Coanda.Core.Parcels;
using Coanda.Core.Triggers;
using Coanda.Sdk.Commands;
using Coanda.Daemon.Executors;
using Coanda.Daemon.Modules;
using Coanda.Daemon.SystemSteps;
using Coanda.Daemon.Triggers;
using Coanda.Sdk.Hosting;
using Microsoft.Extensions.Logging;

namespace Coanda.Daemon.Api;

/// <summary>
/// What the daemon host accepts when it is started. <c>coa daemon run</c> gets the executor and the
/// credential profiles from the node configuration (<see cref="NodeConfiguration"/>), supplies the
/// command runner that starts real processes, and has the host that builds the executable add the modules
/// it composes and the modules a new project is switched on for; it takes the defaults for the rest. A
/// test builds these directly, or through the same host.
/// </summary>
public sealed record DaemonOptions
{
    public static readonly TimeSpan DefaultAgentStepLimit = TimeSpan.FromMinutes(30);

    public static readonly TimeSpan DefaultWatchCallLimit = TimeSpan.FromMinutes(2);

    public static readonly TimeSpan DefaultFlowRunCheckInterval = TimeSpan.FromMinutes(1);

    /// <summary>The executor agent steps run through; null runs them through a scripted executor with no entries, so every agent step pauses.</summary>
    public IAgentExecutor? Executor { get; init; }

    /// <summary>
    /// The runner every external command goes through: the core's clones and fetches of each repo, and
    /// whatever a composed module runs, since it is given this runner (<see cref="ModuleHostContext.CommandRunner"/>);
    /// null uses <see cref="NoCommandRunner"/>, which starts nothing and fails every command.
    /// </summary>
    public ICommandRunner? CommandRunner { get; init; }

    /// <summary>
    /// The credential profiles the node holds, by vendor and name; an agent step in a project that
    /// names one spawns with it. None when none is given.
    /// </summary>
    public IReadOnlyList<CredentialProfile> Profiles { get; init; } = [];

    /// <summary>
    /// The gates the daemon runs beside the shipped gate set, which it always runs; moves pass
    /// through them and drafted parcel types are validated against them. None by default.
    /// </summary>
    public IReadOnlyList<IGate> Gates { get; init; } = [];

    /// <summary>
    /// System steps the daemon implements beside the core's, which it always implements, and which flows
    /// in any project may name; a name that is already implemented is refused. None by default: a test
    /// brings a step of its own here.
    /// </summary>
    public IReadOnlyList<IFlowSystemStep> SystemSteps { get; init; } = [];

    /// <summary>
    /// Modules the host composes, which the daemon builds at start from the context it gives each one and
    /// hosts in its own process, in this order: each gets its module area under the node home and a core
    /// token issued for the start, and its definitions are imported in module scope from its directory.
    /// A host adapter carries every call to it, as it does to a module in <see cref="Modules"/>. None by
    /// default: <c>coa daemon run</c> has the host that builds the executable add its own.
    /// </summary>
    public IReadOnlyList<ComposedModule> ComposedModules { get; init; } = [];

    /// <summary>
    /// The names of the modules a project registered on this node is switched on for, which a project
    /// registered before modules were also has switched on at start: the node configuration's
    /// <c>defaultModules</c>, or null when it names none, which leaves the list to the host that builds
    /// the executable. A daemon started with null switches on none. Every name must be a module the
    /// daemon hosts, or the start is refused before anything is recorded.
    /// </summary>
    public IReadOnlyList<string>? DefaultModules { get; init; }

    /// <summary>
    /// The names of the projects this node watches: it hands its modules those projects' watches and accepts
    /// their external events in them, and sends an empty set of watches for any other project and refuses a
    /// module's event there. The node configuration's <c>watchedProjects</c>, or null when it gives none,
    /// which watches every project. An entry names a project when, trimmed, it equals the project's name
    /// without regard to letter case (<see cref="Modules.WatchedProjects"/>).
    /// </summary>
    public IReadOnlyList<string>? WatchedProjects { get; init; }

    /// <summary>
    /// Modules the daemon hosts in its own process beside the composed ones, by name, already built, each
    /// called through a host adapter as a composed module is: waited on for health and asked to describe
    /// itself at start, dispatched the steps it describes, and fed the core events it subscribes to. Each
    /// gets a module area and is issued no core token. None by default: a test brings stand-in modules here.
    /// </summary>
    public IReadOnlyDictionary<string, IModule> Modules { get; init; } = new Dictionary<string, IModule>();

    /// <summary>
    /// The settings schemas of modules the daemon does not host, by module name, read beside the hosted
    /// modules' own; null holds none. A test brings stand-in modules here.
    /// </summary>
    public IModuleSettingsSchemas? ModuleSettingsSchemas { get; init; }

    /// <summary>
    /// Directories of modules the daemon does not host, each holding a <c>module.json</c> and a
    /// definitions folder, whose definitions it imports at start after the composed modules'. None by
    /// default: a test brings stand-in modules here.
    /// </summary>
    public IReadOnlyList<string> ModulePaths { get; init; } = [];

    /// <summary>
    /// The directory whose files the daemon serves under <c>/portal/</c> and nowhere else; null, as a test that serves no
    /// portal leaves it, or a directory that does not exist, answers every path there with a sentence saying the portal is
    /// not installed. <c>coa daemon run</c> gives the <c>portal</c> directory beside the executable. No node configuration
    /// key sets it.
    /// </summary>
    public string? PortalPath { get; init; }

    /// <summary>
    /// The clock the portal's one-time codes and sessions take their lifetimes from, and nothing else in the daemon does;
    /// null, as <c>coa daemon run</c> leaves it, uses the system clock. Only a test supplies it, to pass a code's minute
    /// or a session's twelve hours without waiting.
    /// </summary>
    internal TimeProvider? PortalClock { get; init; }

    /// <summary>A logger provider the daemon's log goes to beside the console, or null for the console alone.</summary>
    public ILoggerProvider? LoggerProvider { get; init; }

    /// <summary>
    /// How often the daemon exports the events it authored in each project and pushes them from every
    /// clone of the project's repos; null runs no export loop, though a service call still exports a
    /// project at once. <c>coa daemon run</c> supplies <see cref="Transport.LedgerExport.DefaultInterval"/>
    /// unless the node configuration sets <c>ledgerExport</c> to false (<see cref="NodeConfiguration"/>).
    /// </summary>
    public TimeSpan? ExportInterval { get; init; }

    /// <summary>
    /// How often the daemon fetches its peers' ledger refs into every clone of each project's repos and
    /// imports their lines; null runs no import loop, though a service call still imports a project at once.
    /// <c>coa daemon run</c> supplies <see cref="Transport.LedgerImport.DefaultInterval"/> unless the node
    /// configuration sets <c>ledgerImport</c> to false (<see cref="NodeConfiguration"/>).
    /// </summary>
    public TimeSpan? ImportInterval { get; init; }

    /// <summary>How long one agent step, its retry included, may run before its session is stopped and the flow run pauses.</summary>
    public TimeSpan AgentStepLimit { get; init; } = DefaultAgentStepLimit;

    /// <summary>
    /// How often the daemon advances again each flow run whose advance failed on this node since its start, and pauses
    /// one whose advance fails again after that (<see cref="FlowRuns.FlowRunAdvancer"/>); a minute by default. No node
    /// configuration key sets it, and <c>coa daemon run</c> leaves it as it is.
    /// </summary>
    public TimeSpan FlowRunCheckInterval { get; init; } = DefaultFlowRunCheckInterval;

    /// <summary>
    /// What the flow run advancer awaits at the start of each pass over a flow run, given its id; null, as
    /// <c>coa daemon run</c> leaves it, awaits nothing. Only a test supplies it, to fail or hold open an advance.
    /// </summary>
    internal Func<Guid, CancellationToken, Task>? FlowRunAdvancing { get; init; }

    /// <summary>
    /// What the flow run advancer awaits just before each read of a flow run in a pass over it, given its id; null, as
    /// <c>coa daemon run</c> leaves it, awaits nothing. Only a test supplies it, to fail a read as the store failing it would.
    /// </summary>
    internal Func<Guid, CancellationToken, Task>? FlowRunReading { get; init; }

    /// <summary>
    /// What the flow run advancer awaits just before it records a pause of a flow run that carries no agent step's usage,
    /// given its id; null, as <c>coa daemon run</c> leaves it, awaits nothing. Only a test supplies it, to fail or refuse that pause.
    /// </summary>
    internal Func<Guid, CancellationToken, Task>? FlowRunPausing { get; init; }

    /// <summary>
    /// What the flow run advancer awaits at the start of readying a group visit's member launches, given the flow run's
    /// id; null, as <c>coa daemon run</c> leaves it, awaits nothing. Only a test supplies it, to fail that readying.
    /// </summary>
    internal Func<Guid, CancellationToken, Task>? FlowRunLaunchesPreparing { get; init; }

    /// <summary>
    /// What the flow run advancer awaits just before it reads a flow run's status after one member of a group visit
    /// ends while others still run, given the flow run's id; null, as <c>coa daemon run</c> leaves it, awaits nothing.
    /// Only a test supplies it, to fail that read.
    /// </summary>
    internal Func<Guid, CancellationToken, Task>? FlowRunMembersReading { get; init; }

    /// <summary>
    /// What the flow run advancer awaits just before it records an agent step's answer, given the flow run's id and the
    /// step's name; null, as <c>coa daemon run</c> leaves it, awaits nothing. Only a test supplies it, to fail that recording.
    /// </summary>
    internal Func<Guid, string, CancellationToken, Task>? FlowRunAnswerRecording { get; init; }

    /// <summary>
    /// What the flow run advancer awaits just before it records a group visit's joined result, given the flow run's id;
    /// null, as <c>coa daemon run</c> leaves it, awaits nothing. Only a test supplies it, to fail that recording or to
    /// pause the flow run before it.
    /// </summary>
    internal Func<Guid, CancellationToken, Task>? FlowRunJoining { get; init; }

    /// <summary>
    /// How long a hosted module's watch call may run before the daemon treats it as failed, cancels its token,
    /// and tries the request again on the watch retry's backoff (<see cref="Modules.ModuleWatches"/>); two
    /// minutes by default. Only a test shortens it.
    /// </summary>
    public TimeSpan WatchCallLimit { get; init; } = DefaultWatchCallLimit;

    /// <summary>
    /// The wait before a failed module feed delivery's second attempt, each later wait double the one before
    /// it (<see cref="Coanda.Daemon.Modules.ModuleFeed"/>); <see cref="Coanda.Daemon.Modules.ModuleFeed.DefaultFirstRetryWait"/> unless a
    /// test sets it. No node configuration key sets it, and <c>coa daemon run</c> leaves it as it is. Only a
    /// test supplies it, to shorten the retries or to lengthen a wait past its own patience.
    /// </summary>
    internal TimeSpan FeedFirstRetryWait { get; init; } = Coanda.Daemon.Modules.ModuleFeed.DefaultFirstRetryWait;

    /// <summary>
    /// What the trigger loop awaits after each follower of a flow run's end is decided and before the
    /// next one; null, as <c>coa daemon run</c> leaves it, awaits nothing. Only a test supplies it.
    /// </summary>
    internal Func<FollowChoice, CancellationToken, Task>? FollowDecided { get; init; }

    /// <summary>
    /// What the trigger loop awaits just before it starts a follow from a parcel's follow queue; null, as
    /// <c>coa daemon run</c> leaves it, awaits nothing. Only a test supplies it, to fail or hold open that start.
    /// </summary>
    internal Func<DeferredFollowStart, CancellationToken, Task>? DeferredFollowStarting { get; init; }

    /// <summary>
    /// What the trigger loop awaits just before it starts a follower straight from a flow run's end; null, as
    /// <c>coa daemon run</c> leaves it, awaits nothing. Only a test supplies it, to fail or hold open that start.
    /// </summary>
    internal Func<DirectFollowStart, CancellationToken, Task>? DirectFollowStarting { get; init; }

    /// <summary>
    /// What the trigger loop awaits just before it starts a bound flow whose entry waited for the parcels blocking it
    /// to close; null, as <c>coa daemon run</c> leaves it, awaits nothing. Only a test supplies it, to fail that start.
    /// </summary>
    internal Func<WaitedEntryStart, CancellationToken, Task>? WaitedEntryStarting { get; init; }

    /// <summary>
    /// What the trigger loop awaits just before it writes the waiting follows of a flow run's end, given their parcel's
    /// id, whether at the end or when the next start decides again the follows a failed write left out; null, as
    /// <c>coa daemon run</c> leaves it, awaits nothing. Only a test supplies it, to fail that write.
    /// </summary>
    internal Func<Guid, CancellationToken, Task>? FollowsDeferring { get; init; }

    /// <summary>
    /// What the trigger loop awaits just before a subscription fires on an external event; null, as
    /// <c>coa daemon run</c> leaves it, awaits nothing. Only a test supplies it, to fail that firing.
    /// </summary>
    internal Func<Subscription, CancellationToken, Task>? SubscriptionFiring { get; init; }
}
