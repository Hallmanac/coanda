using Coanda.Core;
using Coanda.Daemon.Api;
using Coanda.Sdk.Contract;
using Coanda.Sdk.Hosting;
using Coanda.Daemon;

namespace Coanda.Tests.Daemon.Modules;

/// <summary>
/// The daemon's checks of a hosted module's describe answer at its start: an answer that speaks another
/// module API version, or that describes an external event kind without the module's own name before the
/// slash, stops the start before the address file is written.
/// </summary>
public sealed class DescribeCheckTests
{
    private const string Tracker = "tracker";

    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task A_module_that_speaks_another_module_api_version_stops_the_start_naming_the_module_and_both_versions()
    {
        using var temp = new TemporaryHome();
        var tracker = new FeedModule([], moduleApiVersion: ModuleApi.Version + 1);

        DomainException refused = await Assert.ThrowsAsync<DomainException>(() => StartAsync(temp, tracker));

        Assert.Equal(
            $"Module '{Tracker}' speaks module API version {ModuleApi.Version + 1}; this daemon speaks version {ModuleApi.Version}.",
            refused.Message);
        Assert.False(File.Exists(temp.Home.DaemonInfoPath));
    }

    [Theory]
    [InlineData("other/issue-opened")]
    [InlineData("issue-opened")]
    [InlineData("Tracker/issue-opened")]
    public async Task A_module_that_describes_an_event_kind_without_its_own_prefix_stops_the_start_naming_the_module_and_the_kind(string kind)
    {
        using var temp = new TemporaryHome();
        var tracker = new FeedModule([], eventKinds: [new("tracker/issue-closed", []), new(kind, ["repo"])]);

        DomainException refused = await Assert.ThrowsAsync<DomainException>(() => StartAsync(temp, tracker));

        Assert.Equal(
            $"Module '{Tracker}' describes the external event kind '{kind}'; a module's event kinds carry its own name before a slash, '{Tracker}/<name>'.",
            refused.Message);
        Assert.False(File.Exists(temp.Home.DaemonInfoPath));
    }

    [Fact]
    public async Task A_module_that_speaks_this_version_and_prefixes_its_event_kinds_starts()
    {
        using var temp = new TemporaryHome();
        var tracker = new FeedModule([], eventKinds: [new("tracker/issue-opened", ["repo"])]);

        await using RunningDaemon daemon = await StartAsync(temp, tracker);

        Assert.True(File.Exists(temp.Home.DaemonInfoPath));
    }

    private static Task<RunningDaemon> StartAsync(TemporaryHome temp, IModule tracker) =>
        Daemons.StartAsync(temp.Home, new DaemonOptions { Modules = new Dictionary<string, IModule> { [Tracker] = tracker } }, None);
}
