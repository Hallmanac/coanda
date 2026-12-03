using System.Net;
using System.Text.Json.Nodes;
using Coanda.Modules.Software;
using Coanda.Modules.Software.Events;
using Coanda.Modules.Software.GitHub;
using Coanda.Modules.Software.Repositories;
using Coanda.Sdk.Client;
using Coanda.Sdk.Contract;
using Coanda.Tests.Daemon;
using Coanda.Tests.Daemon.Commands;
using Coanda.Tests.Daemon.FlowRuns;
using Coanda.Tests.Modules.Software.GitHub;
using Microsoft.Extensions.Logging;

namespace Coanda.Tests.Modules.Software.Events;

/// <summary>
/// The software module's check for moved bases, against a stand-in core and a fake GitHub: it records one
/// <c>software/base-moved</c> event for each open parcel whose own pull request the primary branch has moved
/// ahead of, and nothing for anything else, and a failure on one parcel or one project stops no other.
/// </summary>
public sealed class BaseMovesTests : IDisposable
{
    private const string Alpha = "alpha";
    private const string Beta = "beta";
    private const string Gamma = "gamma";
    private const string Base = "1111111111111111111111111111111111111111";
    private const string Moved = "2222222222222222222222222222222222222222";
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(20);

    private readonly TemporaryHome temp = new();
    private readonly StandInCore core = new();
    private readonly FakeGitHub github = new();
    private readonly ScriptedCommandRunner runner = new();
    private readonly RecordingLogger log = new();
    private int numbers = 100;

    public void Dispose()
    {
        log.Dispose();
        temp.Dispose();
    }

    [Fact]
    public async Task A_parcels_own_pull_request_behind_its_moved_base_records_one_event_whose_id_changes_only_when_the_base_moves_again()
    {
        core.Project(Alpha);
        CoreParcel parcel = core.Parcel(Alpha, "7", ["repo"]);
        Script(7, PullRequest(7, parcel), behind: 3, baseCommit: Base);
        await using BaseMoves moves = Moves();

        await moves.CheckAsync(Alpha, None);
        await moves.CheckAsync(Alpha, None);
        Script(7, PullRequest(7, parcel), behind: 4, baseCommit: Moved);
        await moves.CheckAsync(Alpha, None);

        Assert.Equal(3, core.Sent.Count);
        RecordedEvent first = core.Sent[0];
        Assert.Equal((Alpha, BaseMoves.Kind, parcel.Id), (first.Project, first.Kind, first.ParcelId));
        Assert.Equal(new Dictionary<string, string> { ["repo"] = "repo", ["pull-request"] = "7", ["base"] = Base }, first.Fields);
        Assert.Equal(first.ExternalId, core.Sent[1].ExternalId);
        Assert.NotEqual(first.ExternalId, core.Sent[2].ExternalId);
        Assert.Equal(Moved, core.Sent[2].Fields["base"]);
        // the comparison is of the primary branch with the pull request's head, read with the steps' token
        Assert.Contains(github.Requests, r => r.IsCompare && r.Uri.AbsolutePath.EndsWith($"/compare/main...{HeadOf(7)}", StringComparison.Ordinal));
        Assert.All(github.Requests, r => Assert.Equal($"Bearer {ScriptedCommandRunner.GitHubToken}", r.Authorization));
        // a check writes no parcel and changes no clone
        Assert.Empty(runner.GitCalls);
    }

    [Fact]
    public async Task Nothing_is_recorded_for_a_pull_request_or_parcel_that_is_not_a_parcels_own_behind_its_primary_branch()
    {
        core.Project(Alpha);
        core.Project(Beta, repos: [new CoreRepo("one", "https://github.com/example/one.git"), new CoreRepo("two", "https://github.com/example/two.git")]);
        core.Project(Gamma, remote: "https://gitlab.com/example/repo.git");

        // A pull request no parcel names, behind its base.
        Script(99, new JsonObject(), behind: 5, baseCommit: Base);
        Qualifying(Alpha, p => p["state"] = "closed");
        Qualifying(Alpha, p =>
        {
            p["state"] = "closed";
            p["merged"] = true;
        });
        Qualifying(Alpha, p => p["base"]!["ref"] = "develop");
        Qualifying(Alpha, _ => { }, behind: 0);
        Qualifying(Alpha, p => p["head"]!["ref"] = "feature/someone-elses");
        Qualifying(Alpha, p => p["head"]!["repo"]!["full_name"] = "someone/repo");
        foreach (string notANumber in new[] { "abc", "0", "-3", "+4", "1.5" })
        {
            core.Parcel(Alpha, notANumber, ["repo"]);
        }

        Qualifying(Alpha, _ => { }, resolution: "abandoned");
        Qualifying(Alpha, _ => { }, repos: ["elsewhere"]);
        Qualifying(Alpha, _ => { }, repos: ["repo", "repo"]);
        Qualifying(Beta, _ => { }, repos: []);
        Qualifying(Beta, _ => { }, declaresRepos: false);
        Qualifying(Gamma, _ => { });
        await using BaseMoves moves = Moves();

        foreach (string project in new[] { Alpha, Beta, Gamma })
        {
            await moves.CheckAsync(project, None);
        }

        Assert.Empty(core.Sent);
        Assert.DoesNotContain(github.Requests, r => r.Uri.AbsolutePath.EndsWith("/pulls/99", StringComparison.Ordinal));
        Assert.Empty(github.Unexpected);
        Assert.DoesNotContain(log.Entries, e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task A_parcel_whose_check_or_event_fails_is_logged_and_the_parcels_beside_it_are_still_reported()
    {
        core.Project(Alpha);
        core.Project(Gamma, primary: null);
        CoreParcel refusedByGitHub = core.Parcel(Alpha, "21", ["repo"]);
        github.Refuse(r => r.Uri.AbsolutePath.EndsWith("/pulls/21", StringComparison.Ordinal), HttpStatusCode.BadGateway, "GitHub is down");
        CoreParcel refusedByCore = Qualifying(Alpha, _ => { });
        core.RefuseEventsOn(refusedByCore.Id);
        CoreParcel recorded = Qualifying(Alpha, _ => { });
        // no primary branch is set and the remote's default cannot be read, as no clone is there
        CoreParcel noBranch = Qualifying(Gamma, _ => { });
        await using BaseMoves moves = Moves();

        await moves.CheckAsync(Alpha, None);
        await moves.CheckAsync(Gamma, None);

        Assert.Equal([refusedByCore.Id, recorded.Id], core.Sent.Select(e => e.ParcelId));
        foreach ((CoreParcel failed, string project) in new[] { (refusedByGitHub, Alpha), (refusedByCore, Alpha), (noBranch, Gamma) })
        {
            Assert.Contains(log.Entries, e => e.Level == LogLevel.Error
                && e.Message.Contains(ShortId.Of(failed.Id), StringComparison.Ordinal)
                && e.Message.Contains($"project {project}", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task A_token_that_cannot_be_read_fails_each_parcel_needing_it_and_is_read_once_per_check()
    {
        core.Project(Alpha);
        CoreParcel first = Qualifying(Alpha, _ => { });
        CoreParcel second = Qualifying(Alpha, _ => { });
        runner.On(c => c is { Program: "gh", Arguments: ["auth", "token", ..] }, ScriptedCommandRunner.Fails(1, "not logged in"));
        await using BaseMoves moves = Moves();

        await moves.CheckAsync(Alpha, None);

        Assert.Empty(core.Sent);
        Assert.Empty(github.Requests);
        Assert.Single(runner.Commands, c => c.Program == "gh");
        Assert.All(new[] { first, second }, failed => Assert.Contains(log.Entries, e => e.Level == LogLevel.Error && e.Message.Contains(ShortId.Of(failed.Id), StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_project_whose_parcels_cannot_be_listed_is_logged_and_checked_again_while_the_other_project_is_still_reported()
    {
        core.Project(Alpha);
        core.Project(Gamma);
        core.RefuseList(Alpha);
        CoreParcel alpha = Qualifying(Alpha, _ => { });
        CoreParcel gamma = Qualifying(Gamma, _ => { });
        await using BaseMoves moves = Moves(Short);

        await moves.WatchAsync(Watching(Alpha), None);
        await moves.WatchAsync(Watching(Gamma), None);

        await FlowRunDriver.UntilAsync(() => core.Sent.Any(e => e.ParcelId == gamma.Id), "the other project's event is recorded");
        await FlowRunDriver.UntilAsync(
            () => log.Entries.Any(e => e.Level == LogLevel.Error && e.Message.Contains($"project {Alpha}", StringComparison.Ordinal)),
            "the failing list is logged");
        Assert.DoesNotContain(core.Sent, e => e.ParcelId == alpha.Id);

        core.AllowList(Alpha);
        await FlowRunDriver.UntilAsync(() => core.Sent.Any(e => e.ParcelId == alpha.Id), "the project's next check reports its parcel");
    }

    [Fact]
    public async Task Once_disposed_no_check_starts()
    {
        core.Project(Alpha);
        Qualifying(Alpha, _ => { });
        BaseMoves moves = Moves(Short);
        await moves.WatchAsync(Watching(Alpha), None);
        await FlowRunDriver.UntilAsync(() => core.Sent.Count >= 2, "two checks have run");

        await moves.DisposeAsync();
        int read = github.Requests.Count;
        await Task.Delay(Short * 10, None);

        Assert.Equal(read, github.Requests.Count);
    }

    private static WatchRequest Watching(string project) => new(project, [new Watch(BaseMoves.Kind, [])]);

    private BaseMoves Moves(TimeSpan? interval = null)
    {
        var loggers = new LoggerFactory([log]);
        return new BaseMoves(
            core.Client,
            github.Client,
            new GitHubToken(runner, temp.Home.Path, temp.Home.ModuleAreaOf("software")),
            new ProjectClones(temp.Home.Path, runner, loggers.CreateLogger<ProjectClones>()),
            TimeProvider.System,
            interval ?? TimeSpan.FromHours(1),
            loggers.CreateLogger<BaseMoves>());
    }

    /// <summary>
    /// A parcel in <paramref name="project"/> whose pull request, a new number, would qualify but for what
    /// <paramref name="change"/> does to GitHub's answer and the parcel's own settings given.
    /// </summary>
    private CoreParcel Qualifying(
        string project, Action<JsonObject> change, int behind = 2, string? resolution = null, string[]? repos = null, bool declaresRepos = true)
    {
        int number = Interlocked.Increment(ref numbers);
        CoreParcel parcel = core.Parcel(project, number.ToString(System.Globalization.CultureInfo.InvariantCulture), repos ?? (project == Beta ? ["one"] : ["repo"]), declaresRepos, resolution);
        JsonObject pullRequest = PullRequest(number, parcel, project == Beta ? "example/one" : "example/repo");
        change(pullRequest);
        Script(number, pullRequest, behind, Base);
        return parcel;
    }

    /// <summary>A pull request as GitHub reads it: open on main from the parcel's own branch in <paramref name="repository"/>.</summary>
    private static JsonObject PullRequest(int number, CoreParcel parcel, string repository = "example/repo") => new()
    {
        ["number"] = number,
        ["state"] = "open",
        ["merged"] = false,
        ["mergeable"] = true,
        ["base"] = new JsonObject { ["ref"] = "main", ["sha"] = "0000000000000000000000000000000000000000" },
        ["head"] = new JsonObject
        {
            ["ref"] = ProjectClones.BranchOf(parcel.Id),
            ["sha"] = HeadOf(number),
            ["repo"] = new JsonObject { ["full_name"] = repository },
        },
    };

    private static string HeadOf(int number) => $"{number:D4}".PadRight(40, 'a');

    /// <summary>Answers the read of pull request <paramref name="number"/> and the comparison of its head.</summary>
    private void Script(int number, JsonObject pullRequest, int behind, string baseCommit)
    {
        string head = HeadOf(number);
        github.On(r => r.IsPullRequestRead && r.Segments[4] == number.ToString(System.Globalization.CultureInfo.InvariantCulture), _ => FakeGitHub.Json(HttpStatusCode.OK, pullRequest.DeepClone()));
        github.On(
            r => r.IsCompare && r.Uri.AbsolutePath.EndsWith($"...{head}", StringComparison.Ordinal),
            _ => FakeGitHub.Json(HttpStatusCode.OK, new JsonObject
            {
                ["behind_by"] = behind,
                ["ahead_by"] = 1,
                ["base_commit"] = new JsonObject { ["sha"] = baseCommit },
                ["merge_base_commit"] = new JsonObject { ["sha"] = "3333333333333333333333333333333333333333" },
            }));
    }
}
