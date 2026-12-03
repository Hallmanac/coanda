using Coanda.Core.Parcels;
using Coanda.Core.Registry;
using Coanda.Modules.Software;
using Coanda.Modules.Software.Events;
using Coanda.Sdk.Contract;
using Coanda.Tests.Daemon.FlowRuns;
using Coanda.Tests.Modules.Software.GitHub;

namespace Coanda.Tests.Modules.Software.Events;

/// <summary>
/// The software module checks a project for moved bases only while the last watch request for that project
/// holds a <c>software/base-moved</c> watch, and stops checking once a later request replaces it or the
/// module is disposed. The daemon's own module checks at its default interval, which no test outlasts, so
/// every read of GitHub here is the fresh module's.
/// </summary>
public sealed class BaseMoveWatchTests : IAsyncLifetime
{
    private const string Project = SoftwareNode.Project;
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(20);

    private SoftwareNode node = null!;

    public async Task InitializeAsync() => node = await SoftwareNode.StartAsync();

    public async Task DisposeAsync() => await node.DisposeAsync();

    [Fact]
    public async Task A_later_watch_request_with_no_watches_stops_the_checks_a_base_moved_watch_started()
    {
        await NamingAsync(41);
        await using SoftwareModule module = node.FreshModule(baseMoveInterval: Interval);

        await module.WatchAsync(new WatchRequest(Project, [new Watch(BaseMoves.Kind, [])]), None);
        await FlowRunDriver.UntilAsync(() => ReadsOf(41) >= 2, "two checks have read the pull request");
        await module.WatchAsync(new WatchRequest(Project, []), None);
        int read = ReadsOf(41);
        await Task.Delay(Interval * 10, None);

        Assert.Equal(read, ReadsOf(41));
    }

    [Fact]
    public async Task A_watch_request_holding_only_other_kinds_starts_no_check()
    {
        await NamingAsync(42);
        await using SoftwareModule module = node.FreshModule(baseMoveInterval: Interval);

        await module.WatchAsync(new WatchRequest(Project, [new Watch("software/something-else", [])]), None);
        await Task.Delay(Interval * 10, None);

        Assert.Equal(0, ReadsOf(42));
    }

    [Fact]
    public async Task Once_the_module_is_disposed_no_check_starts()
    {
        await NamingAsync(43);
        SoftwareModule module = node.FreshModule(baseMoveInterval: Interval);
        await module.WatchAsync(new WatchRequest(Project, [new Watch(BaseMoves.Kind, [])]), None);
        await FlowRunDriver.UntilAsync(() => ReadsOf(43) >= 1, "a check has read the pull request");

        await module.DisposeAsync();
        int read = ReadsOf(43);
        await Task.Delay(Interval * 10, None);

        Assert.Equal(read, ReadsOf(43));
    }

    private async Task NamingAsync(int number)
    {
        Parcel parcel = await node.TaskAsync($"Names pull request {number}");
        await node.Parcels.SetFieldAsync(
            Principal.LocalOwner, Project, parcel.Id, TaskFields.PullRequest, FieldValue.OfReference($"{number}", FakeGitHub.Url), None);
    }

    private int ReadsOf(int number) =>
        node.GitHub.Requests.Count(r => r.IsPullRequestRead && r.Segments[4] == $"{number}");
}
