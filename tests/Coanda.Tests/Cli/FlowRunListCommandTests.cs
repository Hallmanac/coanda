using Coanda.Cli;
using Coanda.Daemon;
using Coanda.Tests.Daemon;

namespace Coanda.Tests.Cli;

/// <summary>
/// <c>coa flow-run list</c> given no <c>--parcel</c>, or a value holding only white space, refuses in one
/// sentence naming the option and exits 2, before it contacts or starts a daemon.
/// </summary>
public sealed class FlowRunListCommandTests
{
    private const string Project = "listed";
    private static readonly CancellationToken None = CancellationToken.None;

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("    ")]
    [InlineData("      ")]
    public async Task A_missing_or_blank_parcel_is_refused_without_starting_a_daemon(string? parcel)
    {
        using var temp = new TemporaryHome();
        string[] arguments = parcel is null
            ? ["flow-run", "list", "--project", Project]
            : ["flow-run", "list", "--project", Project, "--parcel", parcel];

        Ran refused = await CoaProcess.RunAsync(temp.Home, None, arguments);
        bool daemonRunning = await DaemonRunningAsync(temp.Home);
        if (daemonRunning)
        {
            _ = await CoaProcess.RunAsync(temp.Home, None, "daemon", "stop");
        }

        Assert.False(daemonRunning, "The refusal started a daemon.");
        Assert.Equal(2, refused.ExitCode);
        Assert.Equal(string.Empty, refused.Output);
        Assert.Contains("--parcel", refused.Error, StringComparison.Ordinal);
        Assert.Contains("id or its short form", refused.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("Exception", refused.Error, StringComparison.Ordinal);
        Assert.DoesNotContain(" at ", refused.Error, StringComparison.Ordinal);
    }

    private static async Task<bool> DaemonRunningAsync(NodeHome home)
    {
        using var client = new DaemonClient(home, sessionToken: null);
        return await client.FindRunningAsync(None) is not null;
    }
}
