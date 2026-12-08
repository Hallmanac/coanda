using System.Net;
using System.Net.Http.Json;
using Coanda.Cli;
using Coanda.Cli.Commands;
using Coanda.Core;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Portal;

namespace Coanda.Tests.Daemon.Portal;

/// <summary>A browser's whole path: the page, the code coa portal open hands it, the exchange, and one allowed and one refused call.</summary>
public sealed class PortalEndToEndTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task Coa_portal_open_hands_the_browser_the_page_with_a_code_in_the_fragment_alone()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { PortalPath = PortalCalls.Fixture }, None);
        using var client = new DaemonClient(temp.Home, sessionToken: null);
        var browser = new RecordingBrowser();

        string page = await PortalOpenCommand.OpenAsync(client, browser, None);

        Assert.Equal($"http://127.0.0.1:{daemon.Info.Port}/portal/", page);
        var address = new Uri(Assert.Single(browser.Opened));
        Assert.Equal("http", address.Scheme);
        Assert.Equal("127.0.0.1", address.Host);
        Assert.Equal(daemon.Info.Port, address.Port);
        Assert.Equal("/portal/", address.AbsolutePath);
        Assert.Equal(string.Empty, address.Query);
        Assert.Empty(address.UserInfo);
        Assert.Matches("^#code=[0-9a-f]{32}$", address.Fragment);
        string code = address.Fragment["#code=".Length..];
        Assert.Equal(1, browser.Opened[0].Split(code).Length - 1);
        Assert.EndsWith($"#code={code}", browser.Opened[0], StringComparison.Ordinal);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_browser_fetches_the_fixture_page_exchanges_the_code_coa_mints_reads_attention_and_is_refused_a_single_flow_run()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { PortalPath = PortalCalls.Fixture }, None);
        string own = $"http://127.0.0.1:{daemon.Info.Port}";

        using HttpResponseMessage page = await PortalCalls.SendAsync(daemon, HttpMethod.Get, "/portal/", null);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal(await File.ReadAllTextAsync(Path.Combine(PortalCalls.Fixture, "index.html"), None), await page.Content.ReadAsStringAsync(None));
        PortalFilesTests.AssertPortalHeaders(page);

        using HttpResponseMessage style = await PortalCalls.SendAsync(daemon, HttpMethod.Get, "/portal/style.css", null);
        Assert.Equal(HttpStatusCode.OK, style.StatusCode);
        PortalFilesTests.AssertPortalHeaders(style);

        using var client = new DaemonClient(temp.Home, sessionToken: null);
        var browser = new RecordingBrowser();
        await PortalOpenCommand.OpenAsync(client, browser, None);
        string code = new Uri(Assert.Single(browser.Opened)).Fragment["#code=".Length..];

        // The page posts the code from its own origin.
        using HttpResponseMessage exchanged = await PortalCalls.SendAsync(
            daemon, HttpMethod.Post, PortalEndpoints.ExchangePath, null, new PortalExchangeRequest(code), r => r.Headers.Add("Origin", own));
        Assert.Equal(HttpStatusCode.OK, exchanged.StatusCode);
        PortalSessionView? session = await exchanged.Content.ReadFromJsonAsync<PortalSessionView>(None);
        Assert.NotNull(session);

        using HttpResponseMessage attention = await PortalCalls.SendAsync(daemon, HttpMethod.Get, "/attention", session.Session, configure: r => r.Headers.Add("Origin", own));
        Assert.Equal(HttpStatusCode.OK, attention.StatusCode);
        Assert.Equal("no-store", attention.Headers.CacheControl?.ToString());
        Assert.Equal("[]", await attention.Content.ReadAsStringAsync(None));

        // A single flow run's own route stays outside the allowlist, though the list the portal reads carries the same view.
        using HttpResponseMessage single = await PortalCalls.SendAsync(
            daemon, HttpMethod.Get, $"/flow-runs/{Ids.New()}?project=alpha", session.Session, configure: r => r.Headers.Add("Origin", own));
        Assert.Equal(HttpStatusCode.Forbidden, single.StatusCode);
        Assert.Equal("""{"error":"A portal session may not call this route."}""", await single.Content.ReadAsStringAsync(None));
        Assert.Equal("no-store", single.Headers.CacheControl?.ToString());

        await daemon.StopAsync(None);
    }
}
