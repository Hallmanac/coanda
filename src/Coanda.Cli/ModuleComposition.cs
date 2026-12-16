using Coanda.Daemon.Api;
using Coanda.Daemon.Modules;
using Coanda.Modules.Software;
using Coanda.Modules.Software.GitHub;

namespace Coanda.Cli;

/// <summary>
/// The one place the executable composes the modules its daemon hosts: it builds the software module and
/// gives it its options, composes the record and evals modules, which have no code of their own, each as
/// the SDK's stock module, and hands all three to the daemon with the modules a new project is switched on
/// for when the node configuration names none.
/// The daemon names no module, and neither does any command, so this is the only file in the executable
/// that names a module's types. <c>coa daemon run</c> starts its daemon through it, and so does every test
/// that starts one.
/// </summary>
internal static class ModuleComposition
{
    /// <summary>How long the gates step's build command, and then its test command, may each run unless the host says otherwise.</summary>
    public static readonly TimeSpan DefaultGatesCommandLimit = TimeSpan.FromMinutes(60);

    /// <summary>
    /// The name the record module is hosted as, which ships the decision and lesson parcel types and the distill
    /// definitions (the distillation parcel type, the distill flow and agent, and the distill-on-build-end trigger,
    /// which creates at most 4 distillations an hour in a project), and no code: the name its <c>module.json</c>
    /// gives it, and the name a project switches it on by.
    /// </summary>
    public const string RecordModule = "record";

    /// <summary>
    /// The name the evals module is hosted as, which ships the evaluation parcel type, the judge agent, the judge
    /// flow, and the judge-on-end trigger, which judges the build step of at most one ended build flow run an hour in
    /// a project on each node, and no code: the name its <c>module.json</c> gives it, and the name a project switches
    /// it on by.
    /// </summary>
    public const string EvalsModule = "evals";

    /// <summary>
    /// The modules a project registered on this node is switched on for when the node configuration names
    /// none: the software module alone, so the record and evals modules stay off until an owner switches them on.
    /// </summary>
    public static readonly IReadOnlyList<string> DefaultModules = [SoftwareSteps.Module];

    /// <summary>
    /// Where the build puts the software module's <c>module.json</c> and definitions folder: under
    /// <c>modules/software/</c> beside the executable's assembly, copied there from the module's project.
    /// </summary>
    public static string SoftwareModulePath => Path.Combine(AppContext.BaseDirectory, "modules", SoftwareSteps.Module);

    /// <summary>
    /// Where the build puts the record module's <c>module.json</c> and definitions folder: under
    /// <c>modules/record/</c> beside the executable's assembly, copied there from the module's project.
    /// </summary>
    public static string RecordModulePath => Path.Combine(AppContext.BaseDirectory, "modules", RecordModule);

    /// <summary>
    /// Where the build puts the evals module's <c>module.json</c> and definitions folder: under
    /// <c>modules/evals/</c> beside the executable's assembly, copied there from the module's project.
    /// </summary>
    public static string EvalsModulePath => Path.Combine(AppContext.BaseDirectory, "modules", EvalsModule);

    /// <summary>
    /// <paramref name="options"/> with the software module, built as <paramref name="software"/> says, the
    /// record module, as the SDK's stock module built from <see cref="RecordModulePath"/>, and the evals module,
    /// as the SDK's stock module built from <see cref="EvalsModulePath"/>, composed ahead of any module they
    /// already compose. The modules a new project is switched on for
    /// are those the options already name, which are the node configuration's <c>defaultModules</c>, or
    /// <see cref="DefaultModules"/> when they name none; an empty list is kept as none. A gates command
    /// limit, a base move interval, or a review request interval that is not positive is refused here, before any daemon starts.
    /// </summary>
    public static DaemonOptions Compose(DaemonOptions options, SoftwareHosting software)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(software);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(software.GatesCommandLimit, TimeSpan.Zero, nameof(software));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(software.BaseMoveInterval, TimeSpan.Zero, nameof(software));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(software.ReviewRequestInterval, TimeSpan.Zero, nameof(software));
        Func<HttpMessageHandler> gitHubHandler = software.GitHubHandler ?? (() => new NoGitHubHandler());
        ComposedModule composed = ComposedModule.Of(
            SoftwareSteps.Module,
            software.ModulePath ?? SoftwareModulePath,
            context => new SoftwareModule(new SoftwareModuleOptions
            {
                HomePath = context.HomePath,
                ProfilesPath = context.AreaPath,
                CoreApi = context.CoreApi,
                CommandRunner = context.CommandRunner,
                GitHubHandler = gitHubHandler,
                LoggerFactory = context.LoggerFactory,
                GatesCommandLimit = software.GatesCommandLimit,
                BaseMoveInterval = software.BaseMoveInterval,
                ReviewRequestInterval = software.ReviewRequestInterval,
            }));
        return options with
        {
            ComposedModules =
            [
                composed,
                ComposedModule.Stock(RecordModule, RecordModulePath),
                ComposedModule.Stock(EvalsModule, EvalsModulePath),
                .. options.ComposedModules,
            ],
            DefaultModules = options.DefaultModules ?? DefaultModules,
        };
    }
}

/// <summary>What the host gives the software module beside what the daemon gives every composed module.</summary>
internal sealed record SoftwareHosting
{
    /// <summary>What <c>coa daemon run</c> hosts the module with: its GitHub client reaches the network.</summary>
    public static readonly SoftwareHosting Networked = new() { GitHubHandler = GitHubClient.NetworkHandler };

    /// <summary>
    /// The factory of the primary message handler the module's GitHub client sends its requests through,
    /// called each time the client factory makes a handler, so it returns a new one each call; null uses
    /// <see cref="NoGitHubHandler"/>, which fails every request, so the open-pr step pauses.
    /// <c>coa daemon run</c> supplies <see cref="GitHubClient.NetworkHandler"/>.
    /// </summary>
    public Func<HttpMessageHandler>? GitHubHandler { get; init; }

    /// <summary>
    /// The directory the module's <c>module.json</c> and definitions folder are read from at start, whose
    /// definitions are imported in module scope; null reads <see cref="ModuleComposition.SoftwareModulePath"/>.
    /// </summary>
    public string? ModulePath { get; init; }

    /// <summary>
    /// How long the gates step's build command, and then its test command, may each run before it is
    /// ended and the step answers failed, so a command that never exits sends the work to its fix lap.
    /// </summary>
    public TimeSpan GatesCommandLimit { get; init; } = ModuleComposition.DefaultGatesCommandLimit;

    /// <summary>
    /// How long the module waits between checks of a watched project for parcels whose own pull request
    /// the primary branch has moved ahead of.
    /// </summary>
    public TimeSpan BaseMoveInterval { get; init; } = SoftwareModuleOptions.DefaultBaseMoveInterval;

    /// <summary>
    /// How long the module waits between checks of a watched project for pull requests requesting the review
    /// of the account its GitHub token acts as.
    /// </summary>
    public TimeSpan ReviewRequestInterval { get; init; } = SoftwareModuleOptions.DefaultReviewRequestInterval;
}
