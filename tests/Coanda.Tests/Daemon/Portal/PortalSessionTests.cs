using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Coanda.Cli;
using Coanda.Cli.Commands;
using Coanda.Core;
using Coanda.Core.FlowRuns.Events;
using Coanda.Core.Flows;
using Coanda.Daemon;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Api.Portal;
using Coanda.Daemon.Executors;
using Coanda.Daemon.Modules;
using Coanda.Modules.Software;
using Coanda.Tests.Daemon.FlowRuns;
using Fisher;
using JasperFx.Events;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Coanda.Tests.Daemon.Portal;

/// <summary>The one-time code, the portal session it is exchanged for, their lifetimes, and who may mint and close them.</summary>
public sealed partial class PortalSessionTests
{
    private const string Project = "alpha";
    private const string NoToken = "The call carried no valid daemon token.";
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task A_code_is_128_bits_exchanged_once_within_its_minute_and_a_second_presentation_is_refused_and_logged()
    {
        using var temp = new TemporaryHome();
        var clock = new PortalClock();
        var log = new RecordingLogger();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { PortalPath = PortalCalls.Fixture, PortalClock = clock, LoggerProvider = log }, None);

        string code = await PortalCalls.MintAsync(daemon);
        Assert.Matches("^[0-9a-f]{32}$", code);
        Assert.NotEqual(code, await PortalCalls.MintAsync(daemon));

        // A code presented within its minute is exchanged, once.
        clock.Now += TimeSpan.FromSeconds(59);
        using (HttpResponseMessage exchanged = await PortalCalls.ExchangeAsync(daemon, code))
        {
            Assert.Equal(HttpStatusCode.OK, exchanged.StatusCode);
            Assert.Equal("no-store", exchanged.Headers.CacheControl?.ToString());
            PortalSessionView? session = await exchanged.Content.ReadFromJsonAsync<PortalSessionView>(None);
            Assert.NotNull(session);
            Assert.Matches("^[0-9a-f]{64}$", session.Session);
            Assert.Equal(clock.Now + TimeSpan.FromHours(12), session.ExpiresAt);
        }

        Assert.DoesNotContain(log.Entries, e => e.Message.Contains("second time", StringComparison.Ordinal));
        using (HttpResponseMessage again = await PortalCalls.ExchangeAsync(daemon, code))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, again.StatusCode);
            Assert.Null(SetCookie(again));
        }

        (LogLevel level, string message) = Assert.Single(log.Entries, e => e.Message.Contains("second time", StringComparison.Ordinal));
        Assert.Equal(LogLevel.Warning, level);
        Assert.Equal("A portal code was presented a second time and refused; a code is exchanged at most once.", message);

        // A code presented once its minute has passed is refused.
        string late = await PortalCalls.MintAsync(daemon);
        clock.Now += TimeSpan.FromMinutes(1);
        using (HttpResponseMessage expired = await PortalCalls.ExchangeAsync(daemon, late))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
        }

        // A code never minted, or none, is refused.
        foreach (string unknown in new[] { new string('0', 32), string.Empty })
        {
            using HttpResponseMessage refused = await PortalCalls.ExchangeAsync(daemon, unknown);
            Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        }

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_session_is_refused_twelve_hours_after_its_exchange_however_recently_it_was_used()
    {
        using var temp = new TemporaryHome();
        var clock = new PortalClock();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { PortalPath = PortalCalls.Fixture, PortalClock = clock }, None);
        string session = await PortalCalls.SessionAsync(daemon);

        foreach (TimeSpan step in new[] { TimeSpan.FromHours(6), TimeSpan.FromHours(5), TimeSpan.FromMinutes(59) })
        {
            clock.Now += step;
            Assert.Equal(HttpStatusCode.OK, await StatusAsync(daemon, session, HttpMethod.Get, "/attention"));
        }

        clock.Now += TimeSpan.FromMinutes(1);
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(daemon, session, HttpMethod.Get, "/attention"));

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task No_session_survives_a_restart_and_close_ends_every_live_session()
    {
        using var temp = new TemporaryHome();
        string before;
        await using (RunningDaemon first = await Daemons.StartAsync(temp.Home, new DaemonOptions { PortalPath = PortalCalls.Fixture }, None))
        {
            before = await PortalCalls.SessionAsync(first);
            Assert.Equal(HttpStatusCode.OK, await StatusAsync(first, before, HttpMethod.Get, "/attention"));
            await first.StopAsync(None);
        }

        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { PortalPath = PortalCalls.Fixture }, None);
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(daemon, before, HttpMethod.Get, "/attention"));

        string one = await PortalCalls.SessionAsync(daemon);
        string two = await PortalCalls.SessionAsync(daemon);
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(daemon, one, HttpMethod.Get, "/attention"));

        // coa portal close's route, as the CLI calls it.
        using var client = new DaemonClient(temp.Home, sessionToken: null);
        PortalCloseView closed = await client.PostAsync<PortalCloseView>(PortalEndpoints.ClosePath, new { }, None);
        Assert.Equal(2, closed.Closed);
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(daemon, one, HttpMethod.Get, "/attention"));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(daemon, two, HttpMethod.Get, "/attention/held"));

        // A session exchanged after the close is live.
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(daemon, await PortalCalls.SessionAsync(daemon), HttpMethod.Get, "/attention"));

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task Close_removes_every_code_not_yet_presented_so_its_exchange_is_refused_and_keeps_a_presented_one()
    {
        using var temp = new TemporaryHome();
        var log = new RecordingLogger();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { PortalPath = PortalCalls.Fixture, LoggerProvider = log }, None);
        using var client = new DaemonClient(temp.Home, sessionToken: null);

        // A code minted and never presented is removed by the close, and the close says so.
        string pending = await PortalCalls.MintAsync(daemon);
        PortalCloseView closed = await client.PostAsync<PortalCloseView>(PortalEndpoints.ClosePath, new { }, None);
        Assert.Equal(new PortalCloseView(0, 1), closed);
        Assert.Equal(
            "No portal session was live; removed the one code not yet exchanged, which can no longer open the portal.",
            PortalCloseCommand.Describe(closed));

        using (HttpResponseMessage refused = await PortalCalls.ExchangeAsync(daemon, pending))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
            ErrorView? error = await refused.Content.ReadFromJsonAsync<ErrorView>(None);
            Assert.Equal(PortalEndpoints.ExchangeRefused, error?.Error);
            Assert.Contains("coa portal close", error?.Error, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(log.Entries, e => e.Message.Contains("second time", StringComparison.Ordinal));

        // A code already presented is kept, so presenting it again after the close is still told apart and logged.
        string presented = await PortalCalls.MintAsync(daemon);
        using (HttpResponseMessage exchanged = await PortalCalls.ExchangeAsync(daemon, presented))
        {
            Assert.Equal(HttpStatusCode.OK, exchanged.StatusCode);
        }

        string waiting = await PortalCalls.MintAsync(daemon);
        closed = await client.PostAsync<PortalCloseView>(PortalEndpoints.ClosePath, new { }, None);
        Assert.Equal(new PortalCloseView(1, 1), closed);
        Assert.Equal(
            "Ended the one live portal session, and removed the one code not yet exchanged, which can no longer open the portal.",
            PortalCloseCommand.Describe(closed));

        using (HttpResponseMessage again = await PortalCalls.ExchangeAsync(daemon, presented))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, again.StatusCode);
        }

        Assert.Single(log.Entries, e => e.Message.Contains("second time", StringComparison.Ordinal));
        using (HttpResponseMessage removed = await PortalCalls.ExchangeAsync(daemon, waiting))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, removed.StatusCode);
        }

        Assert.Single(log.Entries, e => e.Message.Contains("second time", StringComparison.Ordinal));
        Assert.Equal(new PortalCloseView(0, 0), await client.PostAsync<PortalCloseView>(PortalEndpoints.ClosePath, new { }, None));
        await daemon.StopAsync(None);
    }

    [Fact]
    public void Close_says_what_it_ended_and_what_it_removed()
    {
        Assert.Equal("No portal session was live and no code was waiting to be exchanged; nothing was ended.", PortalCloseCommand.Describe(new PortalCloseView(0, 0)));
        Assert.Equal("Ended 2 live portal sessions.", PortalCloseCommand.Describe(new PortalCloseView(2, 0)));
        Assert.Equal("No portal session was live; removed 3 codes not yet exchanged, none of which can open the portal now.", PortalCloseCommand.Describe(new PortalCloseView(0, 3)));
        Assert.Equal("Ended 2 live portal sessions, and removed 3 codes not yet exchanged, none of which can open the portal now.", PortalCloseCommand.Describe(new PortalCloseView(2, 3)));
    }

    [Fact]
    public async Task With_no_portal_directory_the_mint_refuses_after_the_token_check_and_coa_portal_open_launches_no_browser()
    {
        using var temp = new TemporaryHome();
        var executor = new GatedExecutor(new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>> { ["build"] = [Scripts.Answer("done", 1)] }));
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, None);
        string agentSession = await AgentSessionTokenAsync(daemon, temp.Home, executor);
        string module = await daemon.Services.GetRequiredService<ModuleTokens>().MintAsync(SoftwareSteps.Module, None);

        // The token check comes first: a caller without the daemon token is refused as before, and learns nothing of the install.
        foreach (string token in new[] { agentSession, module })
        {
            using HttpResponseMessage refused = await PortalCalls.SendAsync(daemon, HttpMethod.Post, PortalEndpoints.CodePath, token, new { });
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.DoesNotContain(PortalFiles.NotInstalled, await refused.Content.ReadAsStringAsync(None), StringComparison.Ordinal);
        }

        using (HttpResponseMessage minted = await PortalCalls.SendAsync(daemon, HttpMethod.Post, PortalEndpoints.CodePath, daemon.Info.Token, new { }))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, minted.StatusCode);
            string body = await minted.Content.ReadAsStringAsync(None);
            Assert.Equal(PortalFiles.NotInstalled, JsonSerializer.Deserialize<ErrorView>(body, JsonSerializerOptions.Web)?.Error);
            Assert.DoesNotContain("\"code\"", body, StringComparison.Ordinal);
        }

        using var client = new DaemonClient(temp.Home, sessionToken: null);
        var browser = new RecordingBrowser();
        DomainException refusal = await Assert.ThrowsAsync<DomainException>(() => PortalOpenCommand.OpenAsync(client, browser, None));
        Assert.Equal(PortalFiles.NotInstalled, refusal.Message);
        Assert.Empty(browser.Opened);

        // Nothing was minted, so a close finds no code to remove.
        Assert.Equal(new PortalCloseView(0, 0), await client.PostAsync<PortalCloseView>(PortalEndpoints.ClosePath, new { }, None));
        executor.Open();
        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task With_a_portal_directory_that_does_not_exist_coa_portal_open_is_refused_and_launches_no_browser()
    {
        using var temp = new TemporaryHome();
        string missing = Path.Combine(temp.Home.Path, "no-portal-here");
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { PortalPath = missing }, None);
        using var client = new DaemonClient(temp.Home, sessionToken: null);
        var browser = new RecordingBrowser();

        DomainException refusal = await Assert.ThrowsAsync<DomainException>(() => PortalOpenCommand.OpenAsync(client, browser, None));

        Assert.Equal(PortalFiles.NotInstalled, refusal.Message);
        Assert.Empty(browser.Opened);
        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task The_mint_and_the_close_answer_only_the_daemon_token_itself_never_an_agent_session_a_module_or_a_portal_session()
    {
        using var temp = new TemporaryHome();
        var executor = new GatedExecutor(new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>> { ["build"] = [Scripts.Answer("done", 1)] }));
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { PortalPath = PortalCalls.Fixture, Executor = executor }, None);
        string agentSession = await AgentSessionTokenAsync(daemon, temp.Home, executor);
        string module = await daemon.Services.GetRequiredService<ModuleTokens>().MintAsync(SoftwareSteps.Module, None);
        string portal = await PortalCalls.SessionAsync(daemon);

        foreach (string path in new[] { PortalEndpoints.CodePath, PortalEndpoints.ClosePath })
        {
            foreach (string token in new[] { agentSession, module, portal })
            {
                using HttpResponseMessage refused = await PortalCalls.SendAsync(daemon, HttpMethod.Post, path, token, new { });
                Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
                string body = await refused.Content.ReadAsStringAsync(None);
                Assert.DoesNotContain("\"code\"", body, StringComparison.Ordinal);
                Assert.DoesNotContain("\"closed\"", body, StringComparison.Ordinal);
            }

            using HttpResponseMessage none = await PortalCalls.SendAsync(daemon, HttpMethod.Post, path, null, new { });
            Assert.Equal(HttpStatusCode.Unauthorized, none.StatusCode);
        }

        // Nothing was closed by the refused calls: the portal session still answers.
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(daemon, portal, HttpMethod.Get, "/attention"));
        executor.Open();
        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_session_is_read_only_from_the_token_header_never_a_query_a_cookie_or_a_body_and_no_answer_sets_a_cookie()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { PortalPath = PortalCalls.Fixture }, None);
        string session = await PortalCalls.SessionAsync(daemon);
        string header = Uri.EscapeDataString(DaemonHost.TokenHeader);

        List<HttpResponseMessage> answers =
        [
            await PortalCalls.SendAsync(daemon, HttpMethod.Get, $"/attention?token={session}", null),
            await PortalCalls.SendAsync(daemon, HttpMethod.Get, $"/attention?{header}={session}", null),
            await PortalCalls.SendAsync(daemon, HttpMethod.Get, $"/attention?session={session}", null),
            await PortalCalls.SendAsync(daemon, HttpMethod.Get, "/attention", null, configure: r => r.Headers.Add("Cookie", $"{DaemonHost.TokenHeader}={session}; session={session}")),
            await PortalCalls.SendAsync(daemon, HttpMethod.Post, $"/flow-runs/{Ids.New()}/stop", null, new { project = Project, reason = "No.", token = session, session }),
        ];
        Assert.All(answers, a => Assert.Equal(HttpStatusCode.Unauthorized, a.StatusCode));

        answers.Add(await PortalCalls.SendAsync(daemon, HttpMethod.Get, "/attention", session));
        answers.Add(await PortalCalls.SendAsync(daemon, HttpMethod.Get, "/portal/", null));
        answers.Add(await PortalCalls.SendAsync(daemon, HttpMethod.Get, "/status", session));
        answers.Add(await PortalCalls.SendAsync(daemon, HttpMethod.Get, "/health", null));
        answers.Add(await PortalCalls.ExchangeAsync(daemon, await PortalCalls.MintAsync(daemon)));
        Assert.All(answers, a => Assert.Null(SetCookie(a)));
        foreach (HttpResponseMessage answer in answers)
        {
            answer.Dispose();
        }

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_session_reaches_only_its_allowlist_and_every_answer_to_it_is_never_cached()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { PortalPath = PortalCalls.Fixture }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        string session = await PortalCalls.SessionAsync(daemon);
        Guid id = Ids.New();

        (HttpMethod Method, string Path)[] refused =
        [
            (HttpMethod.Post, "/stop"),
            (HttpMethod.Post, "/node/vouch"),
            (HttpMethod.Post, "/join"),
            (HttpMethod.Post, "/events"),
            (HttpMethod.Post, "/definitions"),
            (HttpMethod.Post, "/definitions/publish"),
            (HttpMethod.Post, "/definitions/retire"),
            (HttpMethod.Post, "/window/attach"),
            (HttpMethod.Get, "/openapi/v1.json"),
            (HttpMethod.Post, PortalEndpoints.CodePath),
            (HttpMethod.Post, PortalEndpoints.ClosePath),
            (HttpMethod.Get, $"/parcels/{id}?project={Project}"),
            (HttpMethod.Get, $"/flow-runs/{id}?project={Project}"),
            (HttpMethod.Post, "/flow-runs"),
            (HttpMethod.Post, $"/flow-runs/{id}/outcome"),
            (HttpMethod.Post, "/projects"),
            (HttpMethod.Post, "/projects/profile"),
            (HttpMethod.Get, $"/project-modules?project={Project}"),
            (HttpMethod.Post, "/parcels"),
            (HttpMethod.Post, "/parcels/move"),
            (HttpMethod.Post, "/parcels/close"),
            (HttpMethod.Post, "/parcels/set-field"),
            (HttpMethod.Post, "/parcels/relate"),
            (HttpMethod.Post, "/parcels/migrate"),
            (HttpMethod.Post, "/parcels/claim"),
            (HttpMethod.Get, "/window"),
            (HttpMethod.Get, "/no-such-route"),
            (HttpMethod.Delete, "/attention"),
        ];
        foreach ((HttpMethod method, string path) in refused)
        {
            using HttpResponseMessage answer = await PortalCalls.SendAsync(daemon, method, path, session, method == HttpMethod.Post ? new { } : null);
            Assert.True(answer.StatusCode == HttpStatusCode.Forbidden, $"{method} {path} answered {(int)answer.StatusCode}.");
            Assert.Equal("""{"error":"A portal session may not call this route."}""", await answer.Content.ReadAsStringAsync(None));
            Assert.Equal("no-store", answer.Headers.CacheControl?.ToString());
        }

        // Still running: the refused stop did not stop the daemon.
        foreach (string path in new[] { "/attention", "/attention/held", $"/attention?project={Project}", "/status", "/node", "/projects", ProjectEndpoints.PathOf(Project), $"/flow-runs?project={Project}", $"/types?project={Project}", $"/parcels?project={Project}" })
        {
            using HttpResponseMessage answer = await PortalCalls.SendAsync(daemon, HttpMethod.Get, path, session);
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
            Assert.Equal("no-store", answer.Headers.CacheControl?.ToString());
        }

        // The allowed acts reach their services, which refuse a flow run the project does not hold in their own words.
        foreach (string act in new[] { "pause", "resume", "stop" })
        {
            using HttpResponseMessage answer = await PortalCalls.SendAsync(daemon, HttpMethod.Post, $"/flow-runs/{id}/{act}", session, new { project = Project, reason = "Unknown." });
            Assert.Equal(HttpStatusCode.UnprocessableEntity, answer.StatusCode);
            Assert.Equal("no-store", answer.Headers.CacheControl?.ToString());
        }

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_session_reads_a_projects_types_and_parcels_and_is_refused_a_move_which_leaves_the_parcel_where_it_was()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { PortalPath = PortalCalls.Fixture }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        using var shell = new DaemonClient(temp.Home, sessionToken: null);
        ParcelView added = await shell.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "task", "Read from the portal", null), None);
        TypeView task = (await shell.GetAsync<List<TypeView>>($"/types?project={Project}", None)).Single(t => t.Name == "task");
        string session = await PortalCalls.SessionAsync(daemon);

        using (HttpResponseMessage types = await PortalCalls.SendAsync(daemon, HttpMethod.Get, $"/types?project={Project}", session))
        {
            Assert.Equal(HttpStatusCode.OK, types.StatusCode);
            List<TypeView>? read = await types.Content.ReadFromJsonAsync<List<TypeView>>(None);
            Assert.Equal(task.Stages, Assert.Single(read ?? [], t => t.Name == "task").Stages);
        }

        using (HttpResponseMessage parcels = await PortalCalls.SendAsync(daemon, HttpMethod.Get, $"/parcels?project={Project}", session))
        {
            Assert.Equal(HttpStatusCode.OK, parcels.StatusCode);
            List<ParcelView>? read = await parcels.Content.ReadFromJsonAsync<List<ParcelView>>(None);
            ParcelView shown = Assert.Single(read ?? [], p => p.Id == added.Id);
            Assert.Equal(("Read from the portal", added.Stage), (shown.Title, shown.Stage));
        }

        string to = task.Stages.First(s => s != added.Stage);
        using (HttpResponseMessage move = await PortalCalls.SendAsync(daemon, HttpMethod.Post, "/parcels/move", session, new ParcelMoveRequest(Project, added.Id, to)))
        {
            Assert.Equal(HttpStatusCode.Forbidden, move.StatusCode);
            Assert.Equal("""{"error":"A portal session may not call this route."}""", await move.Content.ReadAsStringAsync(None));
        }

        Assert.Equal(added.Stage, (await shell.GetAsync<ParcelView>($"/parcels/{added.Id}?project={Project}", None)).Stage);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_resume_and_a_stop_through_a_session_record_what_the_daemon_token_records_as_the_owner_and_each_writes_a_log_line()
    {
        using var temp = new TemporaryHome();
        var log = new RecordingLogger();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { PortalPath = PortalCalls.Fixture, LoggerProvider = log }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        string ownerId = daemon.Services.GetRequiredService<NodeOwner>().Id;
        using var shell = new DaemonClient(temp.Home, sessionToken: null);
        string session = await PortalCalls.SessionAsync(daemon);

        // The stock executor holds no script, so each flow run pauses at its first agent step, and pauses there again after a resume.
        Guid byShell = await PausedAsync(shell, "Resumed from the shell");
        Guid byPortal = await PausedAsync(shell, "Resumed from the portal");
        int shellBefore = (await EventsAsync(daemon, byShell)).Count;
        int portalBefore = (await EventsAsync(daemon, byPortal)).Count;

        await FlowRunDriver.ResumeAsync(shell, Project, byShell, "Go on.");
        using (HttpResponseMessage resumed = await PortalCalls.SendAsync(
            daemon, HttpMethod.Post, $"/flow-runs/{byPortal}/resume", session, new FlowRunResumeRequest(Project, "Go on."),
            r => r.Headers.Add(DaemonHost.PrincipalHeader, "someone-else")))
        {
            Assert.Equal(HttpStatusCode.OK, resumed.StatusCode);
        }

        await FlowRunDriver.UntilAsync(shell, Project, byShell, "paused");
        await FlowRunDriver.UntilAsync(shell, Project, byPortal, "paused");
        await FlowRunDriver.UntilAsync(async () => (await EventsAsync(daemon, byPortal)).Count - portalBefore == (await EventsAsync(daemon, byShell)).Count - shellBefore, "both resumes have paused again");
        AssertSameEvents(ownerId, (await EventsAsync(daemon, byShell)).Skip(shellBefore), (await EventsAsync(daemon, byPortal)).Skip(portalBefore));

        shellBefore = (await EventsAsync(daemon, byShell)).Count;
        portalBefore = (await EventsAsync(daemon, byPortal)).Count;
        await FlowRunDriver.StopAsync(shell, Project, byShell, "Taking it by hand.");
        using (HttpResponseMessage stopped = await PortalCalls.SendAsync(
            daemon, HttpMethod.Post, $"/flow-runs/{byPortal}/stop", session, new FlowRunStopRequest(Project, "Taking it by hand."),
            r => r.Headers.Add(DaemonHost.PrincipalHeader, "someone-else")))
        {
            Assert.Equal(HttpStatusCode.OK, stopped.StatusCode);
        }

        AssertSameEvents(ownerId, (await EventsAsync(daemon, byShell)).Skip(shellBefore), (await EventsAsync(daemon, byPortal)).Skip(portalBefore));

        // One line for each write the session made, and none for the daemon token's or for a read.
        using (HttpResponseMessage read = await PortalCalls.SendAsync(daemon, HttpMethod.Get, "/attention", session))
        {
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        }

        Assert.Equal(
            [
                $"A portal session called POST /flow-runs/{{id:guid}}/resume for flow run {byPortal}.",
                $"A portal session called POST /flow-runs/{{id:guid}}/stop for flow run {byPortal}.",
            ],
            log.Entries.Where(e => e.Message.StartsWith("A portal session called", StringComparison.Ordinal)).Select(e => e.Message));

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_pause_through_a_session_records_what_the_daemon_token_records_as_the_owner_and_writes_a_log_line()
    {
        using var temp = new TemporaryHome();
        var log = new RecordingLogger();

        // The script is empty and the gate never opens, so each flow run stays running in its agent step until it is paused.
        var executor = new GatedExecutor(new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>()));
        await using RunningDaemon daemon = await Daemons.StartAsync(
            temp.Home, new DaemonOptions { PortalPath = PortalCalls.Fixture, LoggerProvider = log, Executor = executor }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        string ownerId = daemon.Services.GetRequiredService<NodeOwner>().Id;
        using var shell = new DaemonClient(temp.Home, sessionToken: null);
        string session = await PortalCalls.SessionAsync(daemon);
        Flow single = await Publishing.FlowAsync(daemon, Project, OneAgentStep);

        Guid byShell = await RunningAsync(shell, single, "Paused from the shell");
        Guid byPortal = await RunningAsync(shell, single, "Paused from the portal");
        await FlowRunDriver.UntilAsync(() => executor.CollectsBegun == 2, "both agent steps are collecting");
        int shellBefore = (await EventsAsync(daemon, byShell)).Count;
        int portalBefore = (await EventsAsync(daemon, byPortal)).Count;

        await FlowRunDriver.PauseAsync(shell, Project, byShell, "Waiting on the API owner.");
        using (HttpResponseMessage paused = await PortalCalls.SendAsync(
            daemon, HttpMethod.Post, $"/flow-runs/{byPortal}/pause", session, new FlowRunPauseRequest(Project, "Waiting on the API owner."),
            r => r.Headers.Add(DaemonHost.PrincipalHeader, "someone-else")))
        {
            Assert.Equal(HttpStatusCode.OK, paused.StatusCode);
        }

        // Each pause ends the agent step in progress, so both settle with no worker on them before their events are read.
        foreach (Guid id in new[] { byShell, byPortal })
        {
            await FlowRunDriver.UntilAsync(async () => await FlowRunDriver.ShowAsync(shell, Project, id) is { Status: "paused", Working: false }, "the pause has settled");
        }

        AssertSameEvents(ownerId, (await EventsAsync(daemon, byShell)).Skip(shellBefore), (await EventsAsync(daemon, byPortal)).Skip(portalBefore));

        Assert.Equal(
            [$"A portal session called POST /flow-runs/{{id:guid}}/pause for flow run {byPortal}."],
            log.Entries.Where(e => e.Message.StartsWith("A portal session called", StringComparison.Ordinal)).Select(e => e.Message));

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task Neither_a_code_nor_a_session_nor_the_hash_of_either_is_written_to_the_log_the_store_or_any_file()
    {
        using var temp = new TemporaryHome();
        var log = new RecordingLogger();
        List<string> secrets = [];
        await using (RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { PortalPath = PortalCalls.Fixture, LoggerProvider = log }, None))
        {
            await RegisteredProjects.AddAsync(daemon, Project, None);
            string code = await PortalCalls.MintAsync(daemon);
            using HttpResponseMessage exchanged = await PortalCalls.ExchangeAsync(daemon, code);
            string session = (await exchanged.Content.ReadFromJsonAsync<PortalSessionView>(None))?.Session ?? throw new InvalidOperationException("No session.");
            using HttpResponseMessage again = await PortalCalls.ExchangeAsync(daemon, code);
            using HttpResponseMessage read = await PortalCalls.SendAsync(daemon, HttpMethod.Get, "/attention", session);
            using HttpResponseMessage write = await PortalCalls.SendAsync(daemon, HttpMethod.Post, $"/flow-runs/{Ids.New()}/stop", session, new FlowRunStopRequest(Project, "No."));
            using HttpResponseMessage misplaced = await PortalCalls.SendAsync(daemon, HttpMethod.Get, $"/attention?token={session}", null);
            secrets.AddRange([code, session, Hash(code), Hash(session), Hash(code).ToUpperInvariant(), Hash(session).ToUpperInvariant()]);
            await daemon.StopAsync(None);
        }

        Assert.NotEmpty(log.Entries);
        foreach ((_, string message) in log.Entries)
        {
            Assert.False(secrets.Any(s => message.Contains(s, StringComparison.OrdinalIgnoreCase)), message);
        }

        foreach (string file in Directory.EnumerateFiles(temp.Home.Path, "*", SearchOption.AllDirectories))
        {
            byte[] bytes = await File.ReadAllBytesAsync(file, None);
            string asText = Encoding.UTF8.GetString(bytes);
            Assert.DoesNotContain(secrets, s => asText.Contains(s, StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(secrets, s => bytes.AsSpan().IndexOf(Convert.FromHexString(s)) >= 0);
        }
    }

    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static string? SetCookie(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? values) ? string.Join(";", values) : null;

    private static async Task<HttpStatusCode> StatusAsync(RunningDaemon daemon, string token, HttpMethod method, string path)
    {
        using HttpResponseMessage response = await PortalCalls.SendAsync(daemon, method, path, token);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            Assert.Contains(NoToken, await response.Content.ReadAsStringAsync(None), StringComparison.Ordinal);
        }

        return response.StatusCode;
    }

    private static async Task<Guid> PausedAsync(DaemonClient client, string title)
    {
        ParcelView parcel = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "task", title, null), None);
        FlowRunView started = await FlowRunDriver.StartAsync(client, Project, parcel.Id, "build");
        return (await FlowRunDriver.UntilAsync(client, Project, started.Id, "paused")).Id;
    }

    private static readonly Flow OneAgentStep = new()
    {
        Name = "one-agent-step",
        Accepts = ["task"],
        Outcome = "built",
        Budget = 10m,
        SpawnCap = 2,
        Steps =
        [
            new FlowStep
            {
                Name = "build",
                Agent = "build",
                AnswerSchema = "build",
                Transitions = [new FlowTransition { Field = "verdict", Value = FlowValue.Of("done"), VisitCap = 1, Target = Flow.End }],
            },
        ],
    };

    private static async Task<Guid> RunningAsync(DaemonClient client, Flow flow, string title)
    {
        ParcelView parcel = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "task", title, null), None);
        return (await FlowRunDriver.StartAsync(client, Project, parcel.Id, flow.Name)).Id;
    }

    private static async Task<IReadOnlyList<object>> EventsAsync(RunningDaemon daemon, Guid flowRunId)
    {
        await using IQuerySession session = daemon.Services.GetRequiredService<IDocumentStore>().QuerySession(Project);
        IReadOnlyList<IEvent> events = await session.Events.FetchStreamAsync(flowRunId, token: None);
        return [.. events.Select(e => e.Data)];
    }

    /// <summary>
    /// Asserts that two calls recorded events of the same types in the same order, each naming the owner wherever it names
    /// who acted, and the same values once the flow run's id and the times are set aside.
    /// </summary>
    private static void AssertSameEvents(string ownerId, IEnumerable<object> byShell, IEnumerable<object> byPortal)
    {
        object[] shell = [.. byShell];
        object[] portal = [.. byPortal];
        Assert.NotEmpty(shell);
        Assert.Equal(shell.Select(e => e.GetType()), portal.Select(e => e.GetType()));
        foreach ((object one, object other) in shell.Zip(portal))
        {
            Assert.Equal(Comparable(one), Comparable(other));
        }

        Assert.Contains(portal, e => e is FlowRunResumed { ResumedBy: var by } && by == ownerId
            || e is FlowRunPaused { PausedBy: var pauser } && pauser == ownerId
            || e is FlowRunStopped { StoppedBy: var stopper } && stopper == ownerId);
    }

    /// <summary>An event's values with every id and time set aside, since two flow runs never share them.</summary>
    private static string Comparable(object recorded) =>
        AnyId().Replace(string.Join(
            "|",
            recorded.GetType().GetProperties()
                .Where(p => p.PropertyType != typeof(Guid) && p.PropertyType != typeof(Guid?) && p.PropertyType != typeof(DateTimeOffset) && p.PropertyType != typeof(DateTimeOffset?))
                .Select(p => $"{p.Name}={JsonSerializer.Serialize(p.GetValue(recorded))}")), "<id>");

    [GeneratedRegex("[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}")]
    private static partial Regex AnyId();

    /// <summary>The session token an agent step's launch was spawned with, its collect held open so the token still resolves.</summary>
    private static async Task<string> AgentSessionTokenAsync(RunningDaemon daemon, NodeHome home, GatedExecutor executor)
    {
        await RegisteredProjects.AddAsync(daemon, Project, None);
        Flow single = await Publishing.FlowAsync(daemon, Project, new Flow
        {
            Name = "one-agent-step",
            Accepts = ["task"],
            Outcome = "built",
            Budget = 10m,
            SpawnCap = 2,
            Steps =
            [
                new FlowStep
                {
                    Name = "build",
                    Agent = "build",
                    AnswerSchema = "build",
                    Transitions = [new FlowTransition { Field = "verdict", Value = FlowValue.Of("done"), VisitCap = 1, Target = Flow.End }],
                },
            ],
        });
        using var owner = new DaemonClient(home, sessionToken: null);
        ParcelView parcel = await owner.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "task", "Holds a session", null), None);
        FlowRunView flowRun = await FlowRunDriver.StartAsync(owner, Project, parcel.Id, single.Name);
        await executor.Collecting.WaitAsync(TestPatience.Bound);
        SessionAccess? access = Assert.Single(executor.Inner.Spawns, s => s.WorkingDirectory.EndsWith(flowRun.Id.ToString(), StringComparison.Ordinal)).Access;
        Assert.NotNull(access);

        // The token resolves: a query the Agent role may make answers it.
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(daemon, access.Token, HttpMethod.Get, $"/flow-runs/{flowRun.Id}?project={Project}"));
        return access.Token;
    }
}
