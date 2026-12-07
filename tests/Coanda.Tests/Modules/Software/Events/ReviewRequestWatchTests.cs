using System.Net;
using System.Text.Json.Nodes;
using Coanda.Core.Parcels;
using Coanda.Core.Registry;
using Coanda.Modules.Software;
using Coanda.Modules.Software.Events;
using Coanda.Sdk.Contract;
using Coanda.Tests.Daemon.FlowRuns;
using Coanda.Tests.Modules.Software.GitHub;

namespace Coanda.Tests.Modules.Software.Events;

/// <summary>
/// The software module hands each watch request to both of its producers, and each starts only its own
/// checks: a <c>software/review-requested</c> watch alone reads no pull request for a moved base, a
/// <c>software/base-moved</c> watch alone asks GitHub nothing about review requests, and with both held
/// the base-move checks run as before. The daemon's own module checks at its default intervals, which no
/// test outlasts, so every read of GitHub here is the fresh module's.
/// </summary>
public sealed class ReviewRequestWatchTests : IAsyncLifetime
{
    private const string Project = SoftwareNode.Project;
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(20);

    private SoftwareNode node = null!;

    public async Task InitializeAsync()
    {
        node = await SoftwareNode.StartAsync();
        node.GitHub.On(r => r.IsAccountRead, _ => FakeGitHub.Json(HttpStatusCode.OK, new JsonObject { ["id"] = 5001, ["login"] = "token-owner" }));
        node.GitHub.On(r => r.IsOpenListing, _ => FakeGitHub.Json(HttpStatusCode.OK, new JsonArray()));
        Parcel parcel = await node.TaskAsync("Names pull request 51");
        await node.Parcels.SetFieldAsync(
            Principal.LocalOwner, Project, parcel.Id, TaskFields.PullRequest, FieldValue.OfReference("51", FakeGitHub.Url), None);
    }

    public async Task DisposeAsync() => await node.DisposeAsync();

    [Fact]
    public async Task A_review_requested_watch_alone_starts_review_request_checks_and_no_base_move_checks()
    {
        await using SoftwareModule module = node.FreshModule(baseMoveInterval: Interval, reviewRequestInterval: Interval);

        await module.WatchAsync(new WatchRequest(Project, [new Watch(ReviewRequests.Kind, [])]), None);
        await FlowRunDriver.UntilAsync(() => ListingsRead() >= 2, "two checks have listed the open pull requests");
        await Task.Delay(Interval * 5, None);

        Assert.Equal(0, PullRequestReads());
    }

    [Fact]
    public async Task A_base_moved_watch_alone_asks_github_nothing_about_review_requests()
    {
        await using SoftwareModule module = node.FreshModule(baseMoveInterval: Interval, reviewRequestInterval: Interval);

        await module.WatchAsync(new WatchRequest(Project, [new Watch(BaseMoves.Kind, [])]), None);
        await FlowRunDriver.UntilAsync(() => PullRequestReads() >= 2, "two checks have read the pull request");
        await Task.Delay(Interval * 5, None);

        Assert.DoesNotContain(node.GitHub.Requests, r => r.IsAccountRead || r.IsOpenListing || r.IsIssueEvents);
    }

    [Fact]
    public async Task With_both_watches_held_both_checks_run_and_an_empty_request_stops_both()
    {
        await using SoftwareModule module = node.FreshModule(baseMoveInterval: Interval, reviewRequestInterval: Interval);

        await module.WatchAsync(new WatchRequest(Project, [new Watch(BaseMoves.Kind, []), new Watch(ReviewRequests.Kind, [])]), None);
        await FlowRunDriver.UntilAsync(() => PullRequestReads() >= 2 && ListingsRead() >= 2, "both checks have run twice");
        await module.WatchAsync(new WatchRequest(Project, []), None);
        int read = node.GitHub.Requests.Count;
        await Task.Delay(Interval * 10, None);

        Assert.Equal(read, node.GitHub.Requests.Count);
    }

    private int ListingsRead() => node.GitHub.Requests.Count(r => r.IsOpenListing);

    private int PullRequestReads() => node.GitHub.Requests.Count(r => r.IsPullRequestRead && r.Segments[4] == "51");
}
