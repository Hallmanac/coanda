using System.Security.Cryptography;
using System.Text;
using Coanda.Core.Registry;
using Coanda.Daemon.Api.Portal;
using Coanda.Daemon.FlowRuns;
using Coanda.Daemon.Modules;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;

namespace Coanda.Daemon.Api.Middleware;

/// <summary>
/// The checks every call passes before anything else reads it. First, before any credential is read, a call is
/// refused unless its Host header is exactly 127.0.0.1 and the port the daemon is bound to, unless any Origin it
/// carries is exactly that address over http, unless it is something other than a preflight, and unless its path
/// names no dot segment or backslash. Then an endpoint open without a credential (<see cref="PortalReach.Open"/>)
/// answers at once, and every other call must carry, in the token header, the daemon's token, compared in constant
/// time, or a portal session, or a session or module token the daemon issued and still resolves. A call presenting a
/// session token acts as that session's principal, one presenting a module token as that module's principal, and one
/// presenting a portal session as the node's owner, whatever principal header it carries. A portal session reaches only
/// an endpoint whose decision allows it (<see cref="PortalAllowlist"/>), its answers are never cached, and each of its
/// calls whose method is not GET writes one line to the node's log. No answer carries a cross-origin header or sets a cookie.
/// </summary>
public static class TokenMiddleware
{
    private const string TokenPrincipalKey = "coanda.token-principal";

    private const string DaemonTokenKey = "coanda.daemon-token";

    /// <summary>The headers every answer under <c>/portal/</c> carries.</summary>
    public static readonly IReadOnlyList<KeyValuePair<string, string>> PortalHeaders =
    [
        new(HeaderNames.ContentSecurityPolicy,
            "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self'; font-src 'self'; connect-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'"),
        new(HeaderNames.XContentTypeOptions, "nosniff"),
        new("Referrer-Policy", "no-referrer"),
        new("Cross-Origin-Resource-Policy", "same-origin"),
    ];

    public static IApplicationBuilder UseDaemonToken(
        this IApplicationBuilder app, string token, SessionTokens sessions, ModuleTokens modules, PortalSessions portal, NodeOwner owner, ILogger logger)
    {
        byte[] daemonToken = Encoding.UTF8.GetBytes(token);
        return app.Use(async (context, next) =>
        {
            if (UnderPortal(context))
            {
                foreach ((string name, string value) in PortalHeaders)
                {
                    context.Response.Headers[name] = value;
                }
            }

            string own = $"127.0.0.1:{context.Connection.LocalPort}";
            if (!string.Equals(context.Request.Headers.Host.ToString(), own, StringComparison.Ordinal))
            {
                await RefuseAsync(context, StatusCodes.Status400BadRequest, $"The daemon answers only calls addressed to {own}; the call's Host header named another address.");
                return;
            }

            if (context.Request.Headers.TryGetValue(HeaderNames.Origin, out var origin)
                && !string.Equals(origin.ToString(), $"http://{own}", StringComparison.Ordinal))
            {
                await RefuseAsync(context, StatusCodes.Status403Forbidden, "The daemon answers no page but its own; the call came from another origin.");
                return;
            }

            if (HttpMethods.IsOptions(context.Request.Method))
            {
                await RefuseAsync(context, StatusCodes.Status403Forbidden, "The daemon answers no preflight; it allows no call from another origin.");
                return;
            }

            if (NamesDotSegment(context))
            {
                await RefuseAsync(context, StatusCodes.Status400BadRequest, "The call's path names a dot segment or a backslash, which no route of the daemon holds.");
                return;
            }

            Endpoint? endpoint = context.GetEndpoint();
            PortalReach? reach = endpoint?.Metadata.GetMetadata<PortalAccess>()?.Reach;
            if (reach == PortalReach.Open)
            {
                await next(context);
                return;
            }

            string presented = context.Request.Headers.TryGetValue(DaemonHost.TokenHeader, out var header) ? header.ToString() : string.Empty;
            if (CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(presented), daemonToken))
            {
                context.Items[DaemonTokenKey] = true;
                await next(context);
                return;
            }

            if (portal.Resolves(presented))
            {
                context.Response.Headers.CacheControl = "no-store";
                if (reach != PortalReach.Allowed)
                {
                    await RefuseAsync(context, StatusCodes.Status403Forbidden, "A portal session may not call this route.");
                    return;
                }

                context.Items[TokenPrincipalKey] = owner.Principal;
                if (!HttpMethods.IsGet(context.Request.Method))
                {
                    LogPortalWrite(logger, context, endpoint);
                }

                await next(context);
                return;
            }

            Principal? resolved = await sessions.ResolveAsync(presented, context.RequestAborted)
                ?? await modules.ResolveAsync(presented, context.RequestAborted);
            if (resolved is null)
            {
                await RefuseAsync(context, StatusCodes.Status401Unauthorized, "The call carried no valid daemon token.");
                return;
            }

            context.Items[TokenPrincipalKey] = resolved;
            await next(context);
        });
    }

    /// <summary>
    /// The principal the call's token resolved to: a session's or a module's, or the node's owner for a portal session;
    /// null when it presented the daemon token itself.
    /// </summary>
    public static Principal? TokenPrincipalOf(HttpContext context) =>
        context.Items.TryGetValue(TokenPrincipalKey, out object? held) ? held as Principal : null;

    /// <summary>True only for a call that presented the daemon token itself.</summary>
    public static bool HoldsDaemonToken(HttpContext context) => context.Items.ContainsKey(DaemonTokenKey);

    /// <summary>True when the call's path, as sent or as the server normalized it, is <c>/portal</c> or below it.</summary>
    private static bool UnderPortal(HttpContext context)
    {
        string raw = RawPath(context);
        return context.Request.Path.StartsWithSegments(PortalEndpoints.FilesPrefix, StringComparison.OrdinalIgnoreCase)
            || string.Equals(raw, PortalEndpoints.FilesPrefix, StringComparison.OrdinalIgnoreCase)
            || raw.StartsWith($"{PortalEndpoints.FilesPrefix}/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// True when the path the call sent, before the server removed any dot segment, names one, whether written plainly
    /// or percent-encoded, or holds a backslash in either form.
    /// </summary>
    private static bool NamesDotSegment(HttpContext context)
    {
        string raw = RawPath(context);
        string decoded = Uri.UnescapeDataString(raw);
        return decoded.Contains('\\') || decoded.Split('/').Any(s => s is "." or "..");
    }

    /// <summary>The path portion of the request target as the call sent it.</summary>
    private static string RawPath(HttpContext context)
    {
        string raw = context.Features.Get<IHttpRequestFeature>()?.RawTarget ?? context.Request.Path.Value ?? string.Empty;
        int query = raw.IndexOf('?');
        return query < 0 ? raw : raw[..query];
    }

    /// <summary>
    /// Writes the node-local line every portal call that is not a GET leaves: the method and route, and the flow run when
    /// the route names one. It names neither the session nor anything derived from it.
    /// </summary>
    private static void LogPortalWrite(ILogger logger, HttpContext context, Endpoint? endpoint)
    {
        string route = (endpoint as RouteEndpoint)?.RoutePattern.RawText ?? context.Request.Path.Value ?? string.Empty;
        string flowRun = route.StartsWith("/flow-runs/", StringComparison.Ordinal) && context.Request.RouteValues.TryGetValue("id", out object? id)
            ? $" for flow run {id}"
            : string.Empty;
        logger.LogInformation("A portal session called {Method} {Route}{FlowRun}.", context.Request.Method, route, flowRun);
    }

    private static async Task RefuseAsync(HttpContext context, int status, string reason)
    {
        context.Response.StatusCode = status;
        await context.Response.WriteAsJsonAsync(new ErrorView(reason));
    }
}
