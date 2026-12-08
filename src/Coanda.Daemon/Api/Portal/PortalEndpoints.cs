using Coanda.Core.Registry;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Api.Middleware;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Coanda.Daemon.Api.Portal;

/// <summary>
/// The portal's routes: its files under <c>/portal/</c>, the code <c>coa portal open</c> mints, the exchange of that
/// code for a portal session, and <c>coa portal close</c>'s end of every session and every code not yet presented. The
/// mint and the close answer only a call holding the daemon token itself, never an agent session token, a module token,
/// or a portal session, and the mint refuses while the portal is not installed.
/// </summary>
public static class PortalEndpoints
{
    public const string FilesPrefix = "/portal";

    public const string CodePath = "/portal-codes";

    public const string ExchangePath = "/portal-sessions";

    public const string ClosePath = "/portal-sessions/close";

    /// <summary>
    /// The exchange's one refusal. A code spent before the owner's own exchange may mean someone else holds a session, so
    /// the owner closes every session before opening the portal again.
    /// </summary>
    public const string ExchangeRefused =
        "The code is not one this daemon minted, has been exchanged already, or is more than a minute old. "
        + "Someone else may have exchanged it first: run coa portal close to end every portal session, then coa portal open.";

    public static IEndpointRouteBuilder MapPortalEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapMethods($"{FilesPrefix}/{{**path}}", [HttpMethods.Get, HttpMethods.Head], (HttpContext context, PortalFiles files) => files.Answer(context))
            .ExcludeFromDescription();

        // The daemon token is checked before the portal's directory, so a refused caller learns nothing of the install.
        routes.MapPost(CodePath, (HttpContext context, PortalSessions portal, PortalFiles files) =>
            {
                if (DaemonTokenRefusal(context, "portal.open") is { } refused)
                {
                    return refused;
                }

                return files.Installed
                    ? Results.Ok(new PortalCodeView(portal.MintCode()))
                    : Results.Json(new ErrorView(PortalFiles.NotInstalled), statusCode: StatusCodes.Status422UnprocessableEntity);
            })
            .Produces<PortalCodeView>()
            .Produces<ErrorView>(StatusCodes.Status403Forbidden)
            .Produces<ErrorView>(StatusCodes.Status422UnprocessableEntity);

        // Open without a credential: the browser holds nothing else yet. Every refusal reads the same, so an answer
        // never says whether a code was minted here.
        routes.MapPost(ExchangePath, (HttpContext context, PortalSessions portal, PortalExchangeRequest request) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return portal.Exchange(request.Code) is { } session
                    ? Results.Ok(new PortalSessionView(session.Session, session.ExpiresAt))
                    : Results.Json(
                        new ErrorView(ExchangeRefused),
                        statusCode: StatusCodes.Status401Unauthorized);
            })
            .Produces<PortalSessionView>()
            .Produces<ErrorView>(StatusCodes.Status401Unauthorized);

        routes.MapPost(ClosePath, (HttpContext context, PortalSessions portal) =>
            {
                if (DaemonTokenRefusal(context, "portal.close") is { } refused)
                {
                    return refused;
                }

                PortalClosed closed = portal.CloseAll();
                return Results.Ok(new PortalCloseView(closed.Sessions, closed.Codes));
            })
            .Produces<PortalCloseView>()
            .Produces<ErrorView>(StatusCodes.Status403Forbidden);

        return routes;
    }

    /// <summary>
    /// Null when the call holds the daemon token itself and its principal may call <paramref name="entry"/>, and a 403
    /// naming the rule otherwise: a portal session must not mint its own successor or outlive its close, and an agent
    /// step's session token must not trade the Agent role for an owner's browser session.
    /// </summary>
    private static IResult? DaemonTokenRefusal(HttpContext context, string entry)
    {
        if (!TokenMiddleware.HoldsDaemonToken(context))
        {
            return Results.Json(
                new ErrorView($"'{entry}' answers only a call holding the daemon token itself, never a session token, a module token, or a portal session."),
                statusCode: StatusCodes.Status403Forbidden);
        }

        CommandRegistry.Require(entry, RequestPrincipal.PrincipalOf(context));
        return null;
    }
}

/// <summary>A one-time code, exchanged at most once and within a minute of its mint.</summary>
public sealed record PortalCodeView(string Code);

/// <summary>The code a browser presents to the exchange, in the request's body.</summary>
public sealed record PortalExchangeRequest(string? Code);

/// <summary>A portal session, accepted only in the token header, and when it stops being accepted.</summary>
public sealed record PortalSessionView(string Session, DateTimeOffset ExpiresAt);

/// <summary>
/// How many live portal sessions a close ended, and how many codes it removed that were not yet presented and still within
/// their minute.
/// </summary>
public sealed record PortalCloseView(int Closed, int Withdrawn);
