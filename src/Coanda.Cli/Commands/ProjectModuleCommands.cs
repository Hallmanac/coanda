using System.ComponentModel;
using System.Text.Json;
using Coanda.Daemon;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Modules;
using Coanda.Daemon.Projects;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Coanda.Cli.Commands;

public class ProjectModuleSettings : CommandSettings
{
    [CommandArgument(0, "<PROJECT>")]
    [Description("The project's name.")]
    public required string Project { get; init; }

    [CommandArgument(1, "<MODULE>")]
    [Description("The module's name, one switched on for the project.")]
    public required string Module { get; init; }
}

public sealed class ProjectModuleSetSettings : ProjectModuleSettings
{
    [CommandArgument(2, "<NAME>")]
    [Description("The name of a replicated setting the module declares.")]
    public required string Name { get; init; }

    [CommandArgument(3, "<VALUE>")]
    [Description("The setting's value: read as JSON when it is JSON, such as true, 3, or [\"a\"], and as text otherwise.")]
    public required string Value { get; init; }

    /// <summary>The value as <see cref="ModuleSettingOption.ValueOf"/> reads it: as JSON when it parses as JSON, and as text otherwise.</summary>
    public JsonElement ToValue() => ModuleSettingOption.ValueOf(Value);
}

public sealed class ProjectModuleSelectProfileSettings : ProjectModuleSettings
{
    [CommandArgument(2, "<PROFILE>")]
    [Description("The name of a credential profile this node holds for the module: an entry directly inside the module's area of the node home.")]
    public required string Profile { get; init; }
}

public sealed class ProjectModuleSetCommand : AsyncCommand<ProjectModuleSetSettings>
{
    protected override async Task<int> ExecuteAsync(CommandContext context, ProjectModuleSetSettings settings, CancellationToken cancellationToken)
    {
        using var client = new DaemonClient(NodeHome.Resolve());
        ModuleSettingsShown shown = await client.PostAsync<ModuleSettingsShown>(
            $"{ProjectModuleEndpoints.Path}/settings",
            new ProjectModuleSetRequest(settings.Project, settings.Module, settings.Name, settings.ToValue()),
            cancellationToken);
        ProjectModuleShowCommand.Write(shown);
        return 0;
    }
}

public sealed class ProjectModuleSelectProfileCommand : AsyncCommand<ProjectModuleSelectProfileSettings>
{
    protected override async Task<int> ExecuteAsync(CommandContext context, ProjectModuleSelectProfileSettings settings, CancellationToken cancellationToken)
    {
        using var client = new DaemonClient(NodeHome.Resolve());
        ModuleSettingsShown shown = await client.PostAsync<ModuleSettingsShown>(
            $"{ProjectModuleEndpoints.Path}/profile",
            new ProjectModuleSelectProfileRequest(settings.Project, settings.Module, settings.Profile),
            cancellationToken);
        ProjectModuleShowCommand.Write(shown);
        return 0;
    }
}

public sealed class ProjectModuleSwitchSettings : CommandSettings
{
    [CommandArgument(0, "<PROJECT>")]
    [Description("The project's name.")]
    public required string Project { get; init; }

    [CommandArgument(1, "<MODULE>")]
    [Description("The module's name.")]
    public required string Module { get; init; }
}

/// <summary>Switches one module this node hosts on for a project and prints the project's modules after it.</summary>
public sealed class ProjectModuleOnCommand : AsyncCommand<ProjectModuleSwitchSettings>
{
    protected override Task<int> ExecuteAsync(CommandContext context, ProjectModuleSwitchSettings settings, CancellationToken cancellationToken) =>
        ProjectModuleSwitch.RunAsync("on", settings, cancellationToken);
}

/// <summary>Switches one module off for a project and prints the project's modules after it.</summary>
public sealed class ProjectModuleOffCommand : AsyncCommand<ProjectModuleSwitchSettings>
{
    protected override Task<int> ExecuteAsync(CommandContext context, ProjectModuleSwitchSettings settings, CancellationToken cancellationToken) =>
        ProjectModuleSwitch.RunAsync("off", settings, cancellationToken);
}

public static class ProjectModuleSwitch
{
    public static async Task<int> RunAsync(string verb, ProjectModuleSwitchSettings settings, CancellationToken cancellationToken)
    {
        using var client = new DaemonClient(NodeHome.Resolve());
        ProjectModuleSwitched switched = await client.PostAsync<ProjectModuleSwitched>(
            $"{ProjectModuleEndpoints.Path}/{verb}", new ProjectModuleSwitchRequest(settings.Project, settings.Module), cancellationToken);
        foreach (string line in Describe(switched))
        {
            Console.Out.WriteLine(line);
        }

        return 0;
    }

    /// <summary>
    /// The lines <c>coa project module on</c> and <c>off</c> print: what the switch did, or that nothing changed,
    /// and the project's modules as they stand after it, with their control characters escaped.
    /// </summary>
    public static IReadOnlyList<string> Describe(ProjectModuleSwitched switched)
    {
        string state = switched.On ? "on" : "off";
        string[] lines =
        [
            switched.Changed
                ? $"Switched module {switched.Module} {state} for project {switched.Project}."
                : $"Module {switched.Module} was already {state} for project {switched.Project}; nothing changed.",
            switched.Modules.Count == 0
                ? $"Project {switched.Project} has no modules on."
                : $"Modules on for project {switched.Project}: {string.Join(", ", switched.Modules)}.",
        ];
        return [.. lines.Select(Printable.Text)];
    }
}

public sealed class ProjectModuleShowCommand : AsyncCommand<ProjectModuleSettings>
{
    protected override async Task<int> ExecuteAsync(CommandContext context, ProjectModuleSettings settings, CancellationToken cancellationToken)
    {
        using var client = new DaemonClient(NodeHome.Resolve());
        Write(await client.GetAsync<ModuleSettingsShown>(ProjectModuleEndpoints.ShowPathOf(settings.Project, settings.Module), cancellationToken));
        return 0;
    }

    public static void Write(ModuleSettingsShown shown)
    {
        var table = new Table().HideHeaders().AddColumns("k", "v");
        foreach ((string key, string value) in ShowRows(shown))
        {
            table.AddRow(key, value);
        }

        AnsiConsole.Write(table);
    }

    /// <summary>
    /// The rows <c>coa project module show</c> prints, as markup with the settings' own text escaped, control characters included:
    /// each replicated setting with its value, its default marked as the default, or unset; the
    /// credential profile setting; and the module's state on this node.
    /// </summary>
    public static IReadOnlyList<(string Key, string Value)> ShowRows(ModuleSettingsShown shown) =>
    [
        ("Project", Printable.Markup(shown.Project)),
        ("Module", Printable.Markup(shown.Module)),
        .. shown.Replicated.Select(s => (Printable.Markup(s.Name), Required(s.Required, s.Source switch
        {
            SettingSource.Set => Json(s.Value),
            SettingSource.Default => $"{Json(s.Value)} (the default)",
            _ => "unset",
        }))),
        .. shown.CredentialProfile is { } profile ? [(ModuleSettingsService.CredentialProfileName, Required(profile.Required, Profile(profile)))] : Array.Empty<(string, string)>(),
        ("State", shown.Configuration.State == ModuleState.Configured
            ? "configured on this node"
            : $"on and unconfigured on this node; needs {Printable.Markup(string.Join(", ", shown.Configuration.Missing))}"),
    ];

    private static string Profile(CredentialProfileShown profile) => profile.Source switch
    {
        SettingSource.Set => Printable.Markup(profile.Profile),
        SettingSource.Missing => $"{Printable.Markup(profile.Profile)}, which this node no longer holds",
        SettingSource.Default => "the node's default identity (the default)",
        _ => "none",
    };

    private static string Required(bool required, string value) => required ? $"{value}; required" : value;

    private static string Json(JsonElement? value) => Printable.Markup(value is { } element ? element.GetRawText() : "null");
}
