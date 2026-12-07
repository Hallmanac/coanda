using System.ComponentModel;
using Coanda.Core;
using Coanda.Daemon;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Sdk.Commands;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Coanda.Cli.Commands;

public sealed class DaemonRunSettings : CommandSettings
{
    [CommandOption("--port <PORT>")]
    [Description("Loopback port to bind; 0 picks a free one.")]
    public int Port { get; init; }

    [CommandOption("--log-to-file")]
    [Description("Write the daemon's log to the node home instead of the console (what a detached start uses).")]
    public bool LogToFile { get; init; }
}

/// <summary>Runs the daemon in the foreground until stopped. `coa daemon start` launches this detached.</summary>
public sealed class DaemonRunCommand : AsyncCommand<DaemonRunSettings>
{
    protected override async Task<int> ExecuteAsync(CommandContext context, DaemonRunSettings settings, CancellationToken cancellationToken)
    {
        NodeHome home = NodeHome.Resolve();
        if (settings.LogToFile)
        {
            // A failure opening the log is printed to the daemon output file, which coa daemon start
            // quotes with its control characters escaped, so it is printed there plainly too.
            AnsiConsole.Console = PlainConsole(Console.Out);
            Refusal.Console = AnsiConsole.Console;
            StreamWriter log = OpenLog(home);
            Console.SetOut(log);
            Console.SetError(log);

            // The exception handler prints a refusal through Refusal.Console, which keeps the
            // writer it was created on, so it is pointed at the log too or a refusal would miss it. A
            // log line is not wrapped at a terminal's width.
            IAnsiConsole console = PlainConsole(log);
            console.Profile.Width = 4096;
            AnsiConsole.Console = console;
            Refusal.Console = console;
        }

        // Read after the redirect, so a refusal lands in the log, and before anything binds a port.
        // The daemon a person runs starts real processes, hosts the modules the executable composes,
        // whose steps reach the network, and exports and pushes its ledger unless the node
        // configuration turns that off. It serves the portal from the fixed directory beside the executable.
        DaemonOptions options = ModuleComposition.Compose(
            NodeConfiguration.Load(home) with { CommandRunner = new ProcessCommandRunner(), PortalPath = PortalPath },
            SoftwareHosting.Networked);
        await using RunningDaemon daemon = await DaemonHost.StartAsync(home, settings.Port, options, cancellationToken);
        Console.WriteLine($"coanda daemon {daemon.Info.Version} listening on {daemon.Info.BaseAddress} (pid {daemon.Info.Pid}), home {home.Path}");
        await daemon.WaitForShutdownAsync(cancellationToken);
        return 0;
    }

    /// <summary>
    /// The directory <c>coa daemon run</c> serves under <c>/portal/</c>: <c>portal/</c> beside the executable's assembly. When
    /// it is absent the daemon answers there that the portal is not installed.
    /// </summary>
    internal static string PortalPath => Path.Combine(AppContext.BaseDirectory, "portal");

    /// <summary>
    /// A console writing to <paramref name="writer"/> with no colors, styles, or links. Its profile is not
    /// enriched, since the enricher for a CI runner turns escape sequences back on.
    /// </summary>
    private static IAnsiConsole PlainConsole(TextWriter writer) => AnsiConsole.Create(new AnsiConsoleSettings
    {
        Out = new AnsiConsoleOutput(writer),
        Ansi = AnsiSupport.No,
        ColorSystem = ColorSystemSupport.NoColors,
        Enrichment = new ProfileEnrichment { UseDefaultEnrichers = false },
    });

    /// <summary>
    /// Creates or narrows the home, then opens its log for appending. The log is owner-only from
    /// the moment it is created, and a log an earlier run left wider is narrowed before this writes to it.
    /// </summary>
    internal static StreamWriter OpenLog(NodeHome home)
    {
        home.EnsureExists();
        return new StreamWriter(OwnerOnly.Open(home.LogPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
    }
}

public sealed class DaemonStartCommand : AsyncCommand
{
    protected override async Task<int> ExecuteAsync(CommandContext context, CancellationToken cancellationToken)
    {
        using var client = new DaemonClient(NodeHome.Resolve());
        DaemonInfo? already = await client.FindRunningAsync(cancellationToken);
        if (already is not null)
        {
            if (DaemonClient.RefusalToStartBeside(already) is { } refusal)
            {
                throw new DomainException(refusal);
            }

            AnsiConsole.MarkupLine(Printable.Interpolated($"The daemon is already running on {already.BaseAddress} (pid {already.Pid})."));
            return 0;
        }

        DaemonInfo info = await client.EnsureRunningAsync(cancellationToken);
        AnsiConsole.MarkupLine(Printable.Interpolated($"Started the daemon on {info.BaseAddress} (pid {info.Pid}); log at {client.Home.LogPath}."));
        return 0;
    }
}

public sealed class DaemonStopCommand : AsyncCommand
{
    protected override async Task<int> ExecuteAsync(CommandContext context, CancellationToken cancellationToken)
    {
        using var client = new DaemonClient(NodeHome.Resolve());
        await client.StopAsync(cancellationToken);
        AnsiConsole.MarkupLine("Asked the daemon to stop.");
        return 0;
    }
}

public sealed class DaemonStatusCommand : AsyncCommand
{
    protected override async Task<int> ExecuteAsync(CommandContext context, CancellationToken cancellationToken)
    {
        using var client = new DaemonClient(NodeHome.Resolve());
        DaemonStatusView? status = await client.StatusAsync(cancellationToken);
        if (status is null)
        {
            AnsiConsole.MarkupLine(Printable.Interpolated($"No daemon is running. Home: {client.Home.Path}"));
            return 0;
        }

        var table = new Table().HideHeaders().AddColumns("k", "v");
        foreach ((string key, string value) in StatusRows(status))
        {
            table.AddRow(key, value);
        }

        AnsiConsole.Write(table);
        return 0;
    }

    /// <summary>
    /// The rows <c>coa daemon status</c> prints, as markup with the text the daemon sends escaped, control characters included: its
    /// version, its home, and its database. The address, pid, and start time are built from numbers
    /// and a date and need no escaping.
    /// </summary>
    public static IReadOnlyList<(string Key, string Value)> StatusRows(DaemonStatusView status) =>
    [
        ("Version", Printable.Markup(string.IsNullOrWhiteSpace(status.Version) ? "(none recorded)" : status.Version)),
        ("Address", $"http://127.0.0.1:{status.Port}"),
        ("Pid", status.Pid.ToString()),
        ("Started", status.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm zzz")),
        ("Home", Printable.Markup(status.Home)),
        ("Database", Printable.Markup(status.Database)),
    ];
}
