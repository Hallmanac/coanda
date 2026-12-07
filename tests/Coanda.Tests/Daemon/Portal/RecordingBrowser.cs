using Coanda.Cli.Commands;

namespace Coanda.Tests.Daemon.Portal;

/// <summary>A browser launcher that opens nothing and keeps each address it is handed.</summary>
internal sealed class RecordingBrowser : IBrowserLauncher
{
    public List<string> Opened { get; } = [];

    public void Open(string address) => Opened.Add(address);
}
