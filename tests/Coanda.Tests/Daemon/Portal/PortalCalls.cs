using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Coanda.Core;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Portal;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Daemon.Portal;

/// <summary>The calls a portal test makes: as the CLI makes them, as a browser holding a portal session makes them, and byte for byte.</summary>
internal static partial class PortalCalls
{
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>The portal directory a test serves, since the daemon mints no code while it serves none.</summary>
    public static string Fixture => Path.Combine(AppContext.BaseDirectory, "Daemon", "Portal", "Fixture");

    public static HttpClient Http(RunningDaemon daemon) => new() { BaseAddress = new Uri(daemon.Info.BaseAddress) };

    /// <summary>Sends <paramref name="method"/> to <paramref name="path"/> presenting <paramref name="token"/> in the token header, or no credential when it is null.</summary>
    public static async Task<HttpResponseMessage> SendAsync(
        RunningDaemon daemon, HttpMethod method, string path, string? token, object? body = null, Action<HttpRequestMessage>? configure = null)
    {
        using HttpClient http = Http(daemon);
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, body.GetType());
        }

        if (token is not null)
        {
            request.Headers.Add(DaemonHost.TokenHeader, token);
        }

        configure?.Invoke(request);
        HttpResponseMessage response = await http.SendAsync(request, None);
        await response.Content.LoadIntoBufferAsync(None);
        return response;
    }

    /// <summary>Mints a code as <c>coa portal open</c> does, holding the daemon token.</summary>
    public static async Task<string> MintAsync(RunningDaemon daemon)
    {
        using HttpResponseMessage response = await SendAsync(daemon, HttpMethod.Post, PortalEndpoints.CodePath, daemon.Info.Token, new { });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        PortalCodeView? code = await response.Content.ReadFromJsonAsync<PortalCodeView>(None);
        Assert.NotNull(code);
        return code.Code;
    }

    /// <summary>Presents <paramref name="code"/> to the exchange with no credential, as the page does.</summary>
    public static Task<HttpResponseMessage> ExchangeAsync(RunningDaemon daemon, string code) =>
        SendAsync(daemon, HttpMethod.Post, PortalEndpoints.ExchangePath, null, new PortalExchangeRequest(code));

    /// <summary>Mints a code and exchanges it, giving the portal session.</summary>
    public static async Task<string> SessionAsync(RunningDaemon daemon)
    {
        using HttpResponseMessage response = await ExchangeAsync(daemon, await MintAsync(daemon));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        PortalSessionView? session = await response.Content.ReadFromJsonAsync<PortalSessionView>(None);
        Assert.NotNull(session);
        return session.Session;
    }

    /// <summary>
    /// Sends <paramref name="target"/> exactly as written, with no client normalizing its dot segments or escapes,
    /// and gives the status and the whole answer as text.
    /// </summary>
    public static async Task<(int Status, string Answer)> RawAsync(RunningDaemon daemon, string method, string target, string? token = null)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, daemon.Info.Port, None);
        await using NetworkStream stream = tcp.GetStream();
        string credential = token is null ? string.Empty : $"{DaemonHost.TokenHeader}: {token}\r\n";
        byte[] request = Encoding.ASCII.GetBytes($"{method} {target} HTTP/1.1\r\nHost: 127.0.0.1:{daemon.Info.Port}\r\n{credential}Connection: close\r\n\r\n");
        await stream.WriteAsync(request, None);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        string answer = await reader.ReadToEndAsync(None);
        Match status = StatusLine().Match(answer);
        Assert.True(status.Success, $"No status line in: {answer}");
        return (int.Parse(status.Groups[1].Value), answer);
    }

    /// <summary>Every endpoint the daemon maps, with the methods it answers.</summary>
    public static IReadOnlyList<RouteEndpoint> Endpoints(RunningDaemon daemon) =>
        [.. daemon.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()];

    public static IReadOnlyList<string> MethodsOf(RouteEndpoint endpoint) =>
        endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [];

    /// <summary>A path that <paramref name="endpoint"/>'s route matches, each parameter filled with a value its constraint accepts.</summary>
    public static string SamplePath(RouteEndpoint endpoint) =>
        Parameter().Replace(endpoint.RoutePattern.RawText ?? string.Empty, m => m.Groups["name"].Value switch
        {
            "id" => Ids.New().ToString(),
            "path" => "index.html",
            "documentName" => "v1",
            _ => "alpha",
        });

    [GeneratedRegex(@"^HTTP/1\.1 (\d{3})")]
    private static partial Regex StatusLine();

    [GeneratedRegex(@"\{\**(?<name>[A-Za-z]+)(:[a-z]+)?\}")]
    private static partial Regex Parameter();
}

/// <summary>A clock that reads what the test last set, given to the portal alone.</summary>
internal sealed class PortalClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;
}
