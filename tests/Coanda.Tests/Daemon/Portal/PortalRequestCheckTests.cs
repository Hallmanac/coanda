using System.Net;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Portal;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Coanda.Tests.Daemon.Portal;

/// <summary>The checks every call passes before any credential is read, and the surface that answers with none.</summary>
public sealed class PortalRequestCheckTests
{
    private const string NoToken = """{"error":"The call carried no valid daemon token."}""";
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task A_call_whose_host_is_not_exactly_the_loopback_address_and_bound_port_is_refused_even_with_the_daemon_token()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        int port = daemon.Info.Port;
        int otherPort = port == 65535 ? port - 1 : port + 1;

        foreach (string host in new[] { $"localhost:{port}", $"attacker.example:{port}", $"127.0.0.1:{otherPort}", "127.0.0.1" })
        {
            foreach (string path in new[] { "/health", "/status", "/portal/", PortalEndpoints.ExchangePath })
            {
                HttpMethod method = path == PortalEndpoints.ExchangePath ? HttpMethod.Post : HttpMethod.Get;
                using HttpResponseMessage refused = await PortalCalls.SendAsync(
                    daemon, method, path, daemon.Info.Token, method == HttpMethod.Post ? new PortalExchangeRequest("x") : null, r => r.Headers.Host = host);
                Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            }
        }

        using HttpResponseMessage answered = await PortalCalls.SendAsync(daemon, HttpMethod.Get, "/status", daemon.Info.Token);
        Assert.Equal(HttpStatusCode.OK, answered.StatusCode);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_foreign_or_null_origin_and_any_preflight_are_refused_and_no_answer_carries_a_cross_origin_header()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { PortalPath = PortalCalls.Fixture }, None);
        string own = $"http://127.0.0.1:{daemon.Info.Port}";

        foreach (string origin in new[] { "https://attacker.example", "null", $"http://localhost:{daemon.Info.Port}", $"https://127.0.0.1:{daemon.Info.Port}", $"{own}/" })
        {
            using HttpResponseMessage refused = await PortalCalls.SendAsync(daemon, HttpMethod.Get, "/status", daemon.Info.Token, configure: r => r.Headers.Add("Origin", origin));
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            AssertNoCrossOriginHeader(refused);
        }

        using HttpResponseMessage preflight = await PortalCalls.SendAsync(daemon, HttpMethod.Options, "/attention", null, configure: r =>
        {
            r.Headers.Add("Origin", own);
            r.Headers.Add("Access-Control-Request-Method", "GET");
            r.Headers.Add("Access-Control-Request-Headers", DaemonHost.TokenHeader);
        });
        Assert.Equal(HttpStatusCode.Forbidden, preflight.StatusCode);
        AssertNoCrossOriginHeader(preflight);

        using HttpResponseMessage foreignPreflight = await PortalCalls.SendAsync(daemon, HttpMethod.Options, "/attention", daemon.Info.Token, configure: r => r.Headers.Add("Origin", "https://attacker.example"));
        Assert.Equal(HttpStatusCode.Forbidden, foreignPreflight.StatusCode);
        AssertNoCrossOriginHeader(foreignPreflight);

        // The page's own origin is answered, and the answer allows nothing across origins either.
        using HttpResponseMessage allowed = await PortalCalls.SendAsync(daemon, HttpMethod.Get, "/status", daemon.Info.Token, configure: r => r.Headers.Add("Origin", own));
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        AssertNoCrossOriginHeader(allowed);

        string session = await PortalCalls.SessionAsync(daemon);
        using HttpResponseMessage portal = await PortalCalls.SendAsync(daemon, HttpMethod.Get, "/attention", session, configure: r => r.Headers.Add("Origin", own));
        Assert.Equal(HttpStatusCode.OK, portal.StatusCode);
        AssertNoCrossOriginHeader(portal);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task Without_a_credential_only_health_the_portal_files_and_the_code_exchange_answer_and_every_other_endpoint_answers_401()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        List<string> open = [];
        List<string> refused = [];

        foreach (RouteEndpoint endpoint in PortalCalls.Endpoints(daemon))
        {
            foreach (string method in PortalCalls.MethodsOf(endpoint))
            {
                string path = PortalCalls.SamplePath(endpoint);
                object? body = HttpMethods.IsPost(method) ? new { } : null;
                using HttpResponseMessage response = await PortalCalls.SendAsync(daemon, new HttpMethod(method), path, null, body);
                string key = PortalAllowlist.KeyOf(method, endpoint.RoutePattern.RawText);

                // The exchange answers a code it never minted with 401 too, in its own words; only the token check's
                // refusal counts as not answering.
                bool tokenRefused = await response.Content.ReadAsStringAsync(None) == NoToken;
                (tokenRefused ? refused : open).Add(key);
                if (tokenRefused)
                {
                    Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
                }
            }
        }

        Assert.Equal(
            ["GET /health", "GET /portal/{**path}", "HEAD /portal/{**path}", $"POST {PortalEndpoints.ExchangePath}"],
            open.Order(StringComparer.Ordinal));
        Assert.True(refused.Count > 40, $"Only {refused.Count} endpoints were walked.");
        Assert.Contains("POST /stop", refused);
        Assert.Contains($"POST {PortalEndpoints.CodePath}", refused);
        Assert.Contains("GET /openapi/{documentName}.json", refused);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task Every_endpoint_the_daemon_maps_carries_a_portal_decision_and_the_table_names_no_endpoint_that_is_not_mapped()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        IReadOnlyList<RouteEndpoint> endpoints = PortalCalls.Endpoints(daemon);

        string[] undecided = [.. endpoints.Where(e => e.Metadata.GetMetadata<PortalAccess>() is null).Select(e => $"{string.Join(",", PortalCalls.MethodsOf(e))} {e.RoutePattern.RawText}")];
        Assert.Empty(undecided);

        string[] mapped = [.. endpoints.SelectMany(e => PortalCalls.MethodsOf(e).Select(m => PortalAllowlist.KeyOf(m, e.RoutePattern.RawText)))];
        Assert.Empty(PortalAllowlist.Reaches.Keys.Except(mapped));

        // A portal session reaches exactly the needs-you routes, the fleet home's, a project's flow runs and their pause,
        // and a project's types and parcel list.
        Assert.Equal(
            [
                "GET /attention",
                "GET /attention/held",
                "GET /flow-runs",
                "GET /node",
                "GET /parcels",
                "GET /projects",
                "GET /projects/{**name}",
                "GET /status",
                "GET /types",
                "POST /flow-runs/{id:guid}/pause",
                "POST /flow-runs/{id:guid}/resume",
                "POST /flow-runs/{id:guid}/stop",
            ],
            PortalAllowlist.Reaches.Where(d => d.Value == PortalReach.Allowed).Select(d => d.Key).Order(StringComparer.Ordinal));

        // Every route the foundation refused that this table does not open by name stays refused: the single flow run,
        // the single parcel, and every act on a parcel among them.
        string[] stillRefused =
        [
            "POST /stop", "GET /flows", "GET /agents", "GET /definitions", "GET /definitions/{id:guid}", "POST /definitions",
            "POST /definitions/publish", "POST /definitions/retire", "GET /flow-runs/{id:guid}", "POST /flow-runs",
            "POST /flow-runs/{id:guid}/outcome", "GET /window", "GET /window/recipe", "POST /window/attach", "POST /projects",
            "POST /projects/profile", "GET /project-modules", "POST /project-modules/settings", "POST /project-modules/profile",
            "POST /project-modules/on", "POST /project-modules/off", "GET /parcels/{id:guid}", "POST /parcels",
            "POST /parcels/move", "POST /parcels/close", "POST /parcels/migrate", "POST /parcels/claim", "POST /parcels/set-field",
            "POST /parcels/relate", "POST /events", "POST /node/vouch", "POST /join", "GET /openapi/{documentName}.json",
            $"POST {PortalEndpoints.CodePath}", $"POST {PortalEndpoints.ClosePath}",
        ];
        Assert.All(stillRefused, key => Assert.Equal(PortalReach.Refused, PortalAllowlist.Reaches[key]));

        await daemon.StopAsync(None);
    }

    [Fact]
    public void An_endpoint_the_table_does_not_name_under_every_method_it_answers_carries_no_decision()
    {
        RouteEndpointBuilder Built(string pattern, params string[] methods)
        {
            var builder = new RouteEndpointBuilder(_ => Task.CompletedTask, Microsoft.AspNetCore.Routing.Patterns.RoutePatternFactory.Parse(pattern), 0);
            builder.Metadata.Add(new HttpMethodMetadata(methods));
            PortalAllowlist.Mark(builder);
            return builder;
        }

        Assert.Empty(Built("/never-decided", "GET").Metadata.OfType<PortalAccess>());
        Assert.Empty(Built("/attention", "GET", "POST").Metadata.OfType<PortalAccess>());
        Assert.Equal(PortalReach.Allowed, Assert.Single(Built("/attention", "GET").Metadata.OfType<PortalAccess>()).Reach);
    }

    private static void AssertNoCrossOriginHeader(HttpResponseMessage response) =>
        Assert.DoesNotContain(
            response.Headers.Select(h => h.Key).Concat(response.Content.Headers.Select(h => h.Key)),
            name => name.StartsWith("Access-Control-", StringComparison.OrdinalIgnoreCase));
}
