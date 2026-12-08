using System.ComponentModel;
using System.Diagnostics;
using Coanda.Core;
using Coanda.Daemon;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Portal;
using Spectre.Console.Cli;

namespace Coanda.Cli.Commands;

/// <summary>
/// <c>coa portal open</c>: asks the daemon, with the daemon token itself, for a one-time code and opens the default browser
/// at the portal with the code in the address's fragment, which a browser never sends to any server. The code is printed
/// nowhere; when the browser does not open, the command is run again. When the daemon serves no portal directory, the mint
/// is refused with the sentence saying the portal is not installed, and no browser is opened.
/// </summary>
public sealed class PortalOpenCommand : AsyncCommand
{
    protected override async Task<int> ExecuteAsync(CommandContext context, CancellationToken cancellationToken)
    {
        using var client = new DaemonClient(NodeHome.Resolve());
        string page = await OpenAsync(client, SystemBrowser.Instance, cancellationToken);
        Console.Out.WriteLine($"Opened the portal at {page} in the default browser. The code in its address works once, within a minute; run coa portal open again for another.");
        return 0;
    }

    /// <summary>
    /// Mints a code through <paramref name="client"/> and hands <paramref name="launcher"/> the portal's address with the code
    /// in its fragment. Gives the address without the fragment.
    /// </summary>
    internal static async Task<string> OpenAsync(DaemonClient client, IBrowserLauncher launcher, CancellationToken cancellationToken)
    {
        DaemonInfo info = await client.EnsureRunningAsync(cancellationToken);
        PortalCodeView minted = await client.PostAsync<PortalCodeView>(PortalEndpoints.CodePath, new { }, cancellationToken);
        string page = $"{info.BaseAddress}{PortalEndpoints.FilesPrefix}/";
        launcher.Open($"{page}#code={Uri.EscapeDataString(minted.Code)}");
        return page;
    }
}

/// <summary>
/// <c>coa portal close</c>: ends every live portal session, so each is refused on its next call, and removes every code not
/// yet presented, so none can still be exchanged.
/// </summary>
public sealed class PortalCloseCommand : AsyncCommand
{
    protected override async Task<int> ExecuteAsync(CommandContext context, CancellationToken cancellationToken)
    {
        using var client = new DaemonClient(NodeHome.Resolve());
        PortalCloseView closed = await client.PostAsync<PortalCloseView>(PortalEndpoints.ClosePath, new { }, cancellationToken);
        Console.Out.WriteLine(Describe(closed));
        return 0;
    }

    public static string Describe(PortalCloseView closed) =>
        (closed.Closed, closed.Withdrawn) switch
        {
            (0, 0) => "No portal session was live and no code was waiting to be exchanged; nothing was ended.",
            (0, int codes) => $"No portal session was live; removed {Codes(codes)}.",
            (int sessions, 0) => $"{Sessions(sessions)}.",
            (int sessions, int codes) => $"{Sessions(sessions)}, and removed {Codes(codes)}.",
        };

    private static string Sessions(int count) =>
        count == 1
            ? "Ended the one live portal session"
            : $"Ended {count} live portal sessions";

    private static string Codes(int count) =>
        count == 1
            ? "the one code not yet exchanged, which can no longer open the portal"
            : $"{count} codes not yet exchanged, none of which can open the portal now";
}

/// <summary>What opens an address in the owner's default browser; a test substitutes one that records the address.</summary>
internal interface IBrowserLauncher
{
    void Open(string address);
}

/// <summary>
/// Opens an address in the default browser through the operating system's own opener: <c>open</c> on macOS, <c>xdg-open</c>
/// elsewhere on Unix, and the shell on Windows. The address travels in the opener's arguments, which another local user can
/// read while it runs; a code good for one exchange within a minute is what makes that acceptable.
/// </summary>
internal sealed class SystemBrowser : IBrowserLauncher
{
    public static readonly SystemBrowser Instance = new();

    public void Open(string address)
    {
        ProcessStartInfo start = OperatingSystem.IsWindows()
            ? new ProcessStartInfo(address) { UseShellExecute = true }
            : new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open") { ArgumentList = { address }, UseShellExecute = false };
        try
        {
            using Process? opener = Process.Start(start);
        }
        catch (Win32Exception failure)
        {
            throw new DomainException($"The default browser could not be opened: {failure.Message}. Run coa portal open again once a browser can be opened.");
        }
    }
}
