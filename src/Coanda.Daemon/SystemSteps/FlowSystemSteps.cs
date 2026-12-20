using System.Text.Json;
using Coanda.Core;
using Coanda.Core.Flows;
using Coanda.Core.Projects;
using Coanda.Core.Registry;
using Coanda.Daemon.Attention;
using Coanda.Daemon.Executors;
using Coanda.Daemon.FlowRuns;
using Coanda.Daemon.Modules;
using Coanda.Daemon.Parcels;
using Coanda.Daemon.Projects;
using Coanda.Daemon.Store;
using Coanda.Daemon.Windows;
using Coanda.Sdk.Commands;
using Coanda.Sdk.Contract;
using Fisher;

namespace Coanda.Daemon.SystemSteps;

/// <summary>
/// The one place a system step is dispatched, asked a dispatch's status, or told to stop one. The core's
/// own steps, and any a test registers beside them, are implemented here, one implementation per name;
/// every other step is a module's, named <c>&lt;module&gt;/&lt;step&gt;</c>, and is dispatched through
/// that module's host adapter when the module is switched on for the flow run's project and describes
/// the step. A flow run that started under an earlier flow version naming one of the five software steps
/// unprefixed dispatches that step to the software module (<see cref="UnprefixedSoftwareSteps.CurrentName"/>). A step no
/// switched-on module provides pauses naming it, a step of a module that provides it but is unconfigured on this node
/// pauses naming the settings the module needs, and is not dispatched, a done result its step's result schema refuses pauses
/// as a step that threw does, and a missing or ill-kinded argument of a core step pauses.
/// </summary>
public sealed class FlowSystemSteps
{
    private readonly Dictionary<string, IFlowSystemStep> systemSteps = new(StringComparer.Ordinal);
    private readonly HostedModules modules;
    private readonly IDocumentStore? store;
    private readonly ModuleSettingsService? settings;

    /// <summary>
    /// The steps <paramref name="registered"/>, and the steps of <paramref name="modules"/>, which are
    /// dispatched in a project whose record, read from <paramref name="store"/>, switches their module on,
    /// once <paramref name="settings"/> says the module is configured there on this node. With no modules or
    /// no store, only the registered steps are dispatched; with no settings, a module step is dispatched
    /// without asking whether its module is configured.
    /// </summary>
    public FlowSystemSteps(
        IEnumerable<IFlowSystemStep> registered, HostedModules? modules = null, IDocumentStore? store = null, ModuleSettingsService? settings = null)
    {
        foreach (IFlowSystemStep systemStep in registered)
        {
            if (!systemSteps.TryAdd(systemStep.Name, systemStep))
            {
                throw new InvalidOperationException($"The system step '{systemStep.Name}' is registered twice; each name has one implementation.");
            }
        }

        this.modules = modules ?? new HostedModules(new Dictionary<string, ModuleHostAdapter>());
        this.store = store;
        this.settings = settings;
    }

    /// <summary>The names of the steps implemented here: the core's and any a test registered.</summary>
    public IReadOnlySet<string> Names => systemSteps.Keys.ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// The core's system steps, with the move-parcel step writing through <paramref name="parcels"/>, the
    /// derive-parcels step reading the flow run's answers through <paramref name="flowRuns"/>, the project's repositories
    /// through <paramref name="projects"/>, and creating parcels through <paramref name="parcels"/>, the wait-for-derived-parcels step reading the flow run and the parcels
    /// it derived through the same two, the set-field step reading the flow run's answers through
    /// <paramref name="flowRuns"/> and writing a field through <paramref name="parcels"/>, the timer reading <paramref name="clock"/>, and the
    /// deliver-to-window step reading a project's window through <paramref name="windows"/> and its attention
    /// through <paramref name="attention"/>, and sending through <paramref name="executor"/>.
    /// </summary>
    public static IReadOnlyList<IFlowSystemStep> Core(
        ParcelService parcels,
        FlowRunService flowRuns,
        ProjectService projects,
        WindowService windows,
        AttentionService attention,
        IAgentExecutor executor,
        TimeProvider clock) =>
    [
        new MoveParcelSystemStep(parcels),
        new TimerSystemStep(clock),
        new WaitForHumanSystemStep(),
        new WaitForExternalEventSystemStep(),
        new EmitOutcomeSystemStep(),
        new DeriveParcelsSystemStep(parcels, flowRuns, projects),
        new DeliverToWindowSystemStep(windows, attention, executor),
        new WaitForDerivedParcelsSystemStep(parcels, flowRuns),
        new SetFieldSystemStep(parcels, flowRuns),
    ];

    /// <summary>
    /// The system step names a flow may name: the steps implemented here, and the steps described by the
    /// modules switched on for <paramref name="project"/>, or, for a definition that belongs to no
    /// project, by every module the daemon hosts.
    /// </summary>
    public async Task<IReadOnlySet<string>> NamesAsync(string? project, CancellationToken cancellationToken)
    {
        IEnumerable<string> switchedOn = project is null
            ? modules.Names
            : (await ProjectOfAsync(project, cancellationToken))?.Modules ?? [];
        return new HashSet<string>([.. systemSteps.Keys, .. modules.StepsOf(switchedOn)], StringComparer.Ordinal);
    }

    /// <summary>
    /// What the argument schema of each module step a flow of <paramref name="project"/>, or of no project
    /// when it is null, may name says of a step's arguments: the step's providing module is one switched on
    /// for the project, or, for no project, one the daemon hosts. A step implemented here, or one no such
    /// module provides, has no complaint, so the core's steps are checked as their names alone are.
    /// </summary>
    public async Task<StepArgumentCheck> ArgumentCheckAsync(string? project, CancellationToken cancellationToken)
    {
        IReadOnlySet<string> switchedOn = project is null
            ? modules.Names.ToHashSet(StringComparer.Ordinal)
            : ((await ProjectOfAsync(project, cancellationToken))?.Modules ?? []).ToHashSet(StringComparer.Ordinal);
        return (name, arguments) =>
            !systemSteps.ContainsKey(name) && ModuleNames.PrefixOf(name) is { } module && switchedOn.Contains(module)
                ? modules.ArgumentComplaintsOf(module, name, arguments)
                : [];
    }

    /// <summary>
    /// What the argument schema of the step a stored flow names <paramref name="name"/> says of
    /// <paramref name="arguments"/>, as dispatch would read the name: one of the five steps the binary
    /// shipped unprefixed is the software module's. A step implemented here, or one no module the daemon
    /// hosts provides, has no complaint.
    /// </summary>
    public IReadOnlyList<StepArgumentComplaint> StoredArgumentComplaintsOf(string name, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        if (systemSteps.ContainsKey(name))
        {
            return [];
        }

        string canonical = UnprefixedSoftwareSteps.CurrentName(name);
        return ModuleNames.PrefixOf(canonical) is { } module
            ? modules.ArgumentComplaintsOf(module, canonical, arguments)
            : [];
    }

    public async ValueTask<SystemStepAnswer> DispatchAsync(SystemStepDispatch request, CancellationToken cancellationToken)
    {
        string name = request.SystemStep;
        if (systemSteps.TryGetValue(name, out IFlowSystemStep? systemStep))
        {
            try
            {
                return await systemStep.DispatchAsync(request, cancellationToken);
            }
            catch (SystemStepArgumentException refused)
            {
                return new SystemStepAnswer.Paused(refused.Message, FlowRunLevers.PerformAgain(refused.Step));
            }
        }

        (ModuleHostAdapter? adapter, string? unprovided) = await ResolveAsync(request.Project, request.Step.Name, name, cancellationToken);
        if (adapter is null)
        {
            return new SystemStepAnswer.Paused(unprovided ?? string.Empty, FlowRunLevers.PerformAgain(request.Step.Name));
        }

        if (await UnconfiguredAsync(request.Project, request.Step.Name, name, cancellationToken) is { } held)
        {
            return held;
        }

        DispatchAnswer answer = await adapter.DispatchAsync(request.ToContract(), cancellationToken);
        return answer switch
        {
            DispatchAnswer.Done done => Done(request.Step, name, done.Result),
            DispatchAnswer.Paused paused => new SystemStepAnswer.Paused(paused.Reason, paused.Lever),
            DispatchAnswer.Running => new SystemStepAnswer.Running(),
            _ => throw new InvalidOperationException($"A module answered a dispatch in a way the daemon does not know: {answer.GetType().Name}."),
        };
    }

    /// <summary>
    /// Asks the system step <paramref name="name"/> of the flow step <paramref name="step"/> where its
    /// dispatch <paramref name="dispatchId"/> stands; a step no switched-on module provides pauses, as
    /// its dispatch would.
    /// </summary>
    public async ValueTask<SystemStepStatus> StatusAsync(string project, FlowStep step, string name, Guid dispatchId, CancellationToken cancellationToken)
    {
        if (systemSteps.TryGetValue(name, out IFlowSystemStep? systemStep))
        {
            return await systemStep.StatusAsync(dispatchId, cancellationToken);
        }

        (ModuleHostAdapter? adapter, string? unprovided) = await ResolveAsync(project, step.Name, name, cancellationToken);
        if (adapter is null)
        {
            return new SystemStepStatus.Paused(unprovided ?? string.Empty, FlowRunLevers.PerformAgain(step.Name));
        }

        StatusAnswer answer = await adapter.StatusAsync(new StatusRequest(dispatchId), cancellationToken);
        return answer switch
        {
            StatusAnswer.Running running => new SystemStepStatus.Running(running.Progress),
            StatusAnswer.Done done => Done(step, name, done.Result) switch
            {
                SystemStepAnswer.Done met => new SystemStepStatus.Done(met.Result),
                SystemStepAnswer.Paused refused => new SystemStepStatus.Paused(refused.Reason, refused.Lever),
                _ => throw new InvalidOperationException("A result is either met or refused."),
            },
            StatusAnswer.Paused paused => new SystemStepStatus.Paused(paused.Reason, paused.Lever),
            StatusAnswer.Unknown => new SystemStepStatus.Unknown(),
            _ => throw new InvalidOperationException($"A module answered a status in a way the daemon does not know: {answer.GetType().Name}."),
        };
    }

    /// <summary>
    /// Tells the system step <paramref name="name"/> to stop its dispatch <paramref name="dispatchId"/>;
    /// a step no module the daemon hosts provides has nothing running here to stop.
    /// </summary>
    public async ValueTask StopAsync(string name, Guid dispatchId, CancellationToken cancellationToken)
    {
        if (systemSteps.TryGetValue(name, out IFlowSystemStep? systemStep))
        {
            await systemStep.StopAsync(dispatchId, cancellationToken);
            return;
        }

        string step = UnprefixedSoftwareSteps.CurrentName(name);
        if (ModuleNames.PrefixOf(step) is { } module && modules.Provides(module, step) && modules.AdapterOf(module) is { } adapter)
        {
            await adapter.StopAsync(new StopRequest(dispatchId), cancellationToken);
        }
    }

    /// <summary>
    /// The outcome a done <paramref name="result"/> recorded after its dispatch, under the dispatch's id, is
    /// recorded as for the flow step <paramref name="step"/>: what the same result answered at the
    /// dispatch is recorded as. A step implemented here records it as given; a module's step records it
    /// once it meets the step's result schema, and pauses with the perform-again lever when it does not.
    /// A module step no module this node hosts describes is refused, since no schema can say what its
    /// result may be.
    /// </summary>
    public SystemStepAnswer RecordedDone(FlowStep step, StepResult result)
    {
        string name = step.SystemStep ?? string.Empty;
        if (systemSteps.ContainsKey(name))
        {
            return new SystemStepAnswer.Done(JsonSerializer.SerializeToElement(result, ModuleJson.Options));
        }

        string canonical = UnprefixedSoftwareSteps.CurrentName(name);
        return ModuleNames.PrefixOf(canonical) is { } module && modules.Provides(module, canonical)
            ? Done(step, name, result)
            : throw new DomainException(
                $"Step '{step.Name}' names the system step '{name}', which no module this node hosts describes, so a result for it cannot be checked and is not recorded.");
    }

    /// <summary>
    /// The host adapter that dispatches the system step <paramref name="name"/> in
    /// <paramref name="project"/>, or the reason none does: the step's module is not switched on for
    /// the project, the daemon hosts no such module, or the module does not describe the step.
    /// </summary>
    private async Task<(ModuleHostAdapter? Adapter, string? Unprovided)> ResolveAsync(
        string project, string step, string name, CancellationToken cancellationToken)
    {
        string canonical = UnprefixedSoftwareSteps.CurrentName(name);
        string unprovided = $"Step '{step}' names the system step '{name}', which no module switched on for project '{project}' provides";
        if (ModuleNames.PrefixOf(canonical) is not { } module)
        {
            return (null, $"{unprovided}; it names no module.");
        }

        Project? record = await ProjectOfAsync(project, cancellationToken);
        if (record is null || !record.IsSwitchedOn(module))
        {
            return (null, $"{unprovided}; it names module '{module}', which is not switched on for the project.");
        }

        if (modules.AdapterOf(module) is not { } adapter)
        {
            return (null, $"{unprovided}; it names module '{module}', which this node does not host.");
        }

        return modules.Provides(module, canonical)
            ? (adapter, null)
            : (null, $"{unprovided}; it names module '{module}', which describes no such step.");
    }

    /// <summary>
    /// The pause a dispatch of the system step <paramref name="name"/>, at the flow step <paramref name="step"/>
    /// of a flow run in <paramref name="project"/>, takes instead of reaching its module, when the module is
    /// unconfigured there on this node; null when it is configured. The caller has established that the module
    /// is switched on for the project, hosted here, and describes the step, which reading its state requires.
    /// </summary>
    private async Task<SystemStepAnswer.Paused?> UnconfiguredAsync(string project, string step, string name, CancellationToken cancellationToken)
    {
        string module = ModuleNames.PrefixOf(UnprefixedSoftwareSteps.CurrentName(name)) ?? string.Empty;
        if (settings is null
            || await settings.StateAsync(project, module, cancellationToken) is not { State: ModuleState.Unconfigured } configuration)
        {
            return null;
        }

        string needs = configuration.Missing.Count == 1
            ? $"the setting {Listed(configuration.Missing)}"
            : $"the settings {Listed(configuration.Missing)}";
        return new SystemStepAnswer.Paused(
            $"Step '{step}' names the system step '{name}' of module '{module}', which is switched on for project '{project}' and unconfigured on this node, so the step was not dispatched; the module needs {needs}.",
            UnconfiguredLever(project, module, step, configuration.Missing));
    }

    /// <summary>
    /// The lever of a step paused because <paramref name="module"/> is unconfigured: what supplies each of the
    /// <paramref name="missing"/> settings (<see cref="SupplyOf"/>), then the resume, then, for each command withheld,
    /// the sentence saying why it is not given.
    /// </summary>
    internal static string UnconfiguredLever(string project, string module, string step, IReadOnlyList<string> missing)
    {
        IReadOnlyList<(string Text, string? Withheld)> each = [.. missing.Select(setting => SupplyOf(project, module, setting))];
        string supplies = string.Join("; ", each.Select(supply => supply.Text));
        IEnumerable<string> withheld = each
            .Select(supply => supply.Withheld)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .Select(verbs => $" {CopiedCommand.Withheld(verbs)}");
        return $"{char.ToUpperInvariant(supplies[0])}{supplies[1..]}, then resume the flow run to perform step '{step}' again.{string.Concat(withheld)}";
    }

    /// <summary>The settings named, quoted, with "and" before the last.</summary>
    private static string Listed(IReadOnlyList<string> names) =>
        names.Count == 1
            ? $"'{names[0]}'"
            : $"{string.Join(", ", names.SkipLast(1).Select(n => $"'{n}'"))} and '{names[^1]}'";

    /// <summary>
    /// What gives the module's setting <paramref name="setting"/> a value in the project, and the command that does it,
    /// or, when the project, the module, or the setting may not stand in a copied command, the same words with no
    /// command and the verbs of the command withheld (<see cref="CopiedCommand.Withheld"/>).
    /// </summary>
    internal static (string Text, string? Withheld) SupplyOf(string project, string module, string setting)
    {
        bool profile = setting == ModuleSettingsService.CredentialProfileName;
        string verbs = profile ? "coa project module select-profile" : "coa project module set";
        string text = profile
            ? $"select one of this node's credential profiles for module '{module}''s setting '{setting}' in project '{project}'"
            : $"set module '{module}''s setting '{setting}' in project '{project}'";
        string arguments = profile
            ? $"{project} {module} <profile>"
            : $"{project} {module} {setting} <value>";
        return CopiedCommand.MayCarryAll(project, module, setting)
            ? ($"{text} ({verbs} {arguments})", null)
            : (text, verbs);
    }

    /// <summary>
    /// A module's done result as the flow run records it, once it meets its step's result schema, or the
    /// pause a step that threw gets when it does not. An earlier flow version's open-pr step may route on
    /// a verdict open-pr no longer answers (<see cref="UnprefixedSoftwareSteps.OpenPrResult"/>).
    /// </summary>
    private SystemStepAnswer Done(FlowStep step, string name, StepResult result)
    {
        string canonical = UnprefixedSoftwareSteps.CurrentName(name);
        string module = ModuleNames.PrefixOf(canonical) ?? string.Empty;
        JsonElement document = JsonSerializer.SerializeToElement(result, ModuleJson.Options);
        IReadOnlyList<string> refusals = modules.RefusalsOf(module, canonical, document);
        if (refusals.Count > 0)
        {
            return new SystemStepAnswer.Paused(
                $"Step '{step.Name}' dispatched the system step '{name}', but module '{module}' answered a result its step's result schema refuses: {string.Join("; ", refusals)}.",
                FlowRunLevers.PerformAgain(step.Name));
        }

        StepResult recorded = UnprefixedSoftwareSteps.OpenPrResult(step, result);
        return ReferenceEquals(recorded, result)
            ? new SystemStepAnswer.Done(document)
            : new SystemStepAnswer.Done(JsonSerializer.SerializeToElement(recorded, ModuleJson.Options));
    }

    private async Task<Project?> ProjectOfAsync(string project, CancellationToken cancellationToken) =>
        store is null
            ? null
            : await ProjectService.FindAsync(store, Tenants.RequireProject(project), cancellationToken);
}
