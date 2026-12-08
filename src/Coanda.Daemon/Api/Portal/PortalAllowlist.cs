using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Coanda.Daemon.Api.Portal;

/// <summary>What one endpoint decides about a caller with no credential and about a portal session.</summary>
public enum PortalReach
{
    /// <summary>Answers a call with no credential at all, so it never reads one: <c>/health</c>, the portal's files, and the code exchange.</summary>
    Open,

    /// <summary>Needs a credential, and a portal session is one it accepts.</summary>
    Allowed,

    /// <summary>Needs a credential, and a portal session is not one it accepts.</summary>
    Refused,
}

/// <summary>The decision an endpoint carries in its metadata, which the token middleware reads from the matched endpoint.</summary>
public sealed record PortalAccess(PortalReach Reach);

/// <summary>
/// The one table that decides, for every endpoint the daemon maps, whether a call with no credential reaches it
/// and whether a portal session does, keyed by the endpoint's method and route pattern rather than by any request's
/// path. Every endpoint gets its decision as metadata when it is built (<see cref="Mark"/>), and one the table does
/// not name gets none, which the token middleware refuses to a portal session as it refuses a portal call that matches
/// no endpoint. A test fails while any mapped endpoint carries no decision. An entry that opens a route to a portal
/// session beyond the ones here needs its own ruling.
/// </summary>
public static class PortalAllowlist
{
    public static readonly IReadOnlyDictionary<string, PortalReach> Reaches = new Dictionary<string, PortalReach>(StringComparer.Ordinal)
    {
        // Open without a credential: the CLI's probe, the portal's files, and the code exchange.
        ["GET /health"] = PortalReach.Open,
        ["GET /portal/{**path}"] = PortalReach.Open,
        ["HEAD /portal/{**path}"] = PortalReach.Open,
        [$"POST {PortalEndpoints.ExchangePath}"] = PortalReach.Open,

        // What needs the owner: the attention list and the two acts on a paused flow run.
        ["GET /attention"] = PortalReach.Allowed,
        ["GET /attention/held"] = PortalReach.Allowed,
        ["POST /flow-runs/{id:guid}/resume"] = PortalReach.Allowed,
        ["POST /flow-runs/{id:guid}/stop"] = PortalReach.Allowed,

        // The fleet home and a project's flow runs: the daemon and node it lands on, the projects, a project's
        // flow run list, which also draws a flow run's view, and the pause of a running one.
        ["GET /status"] = PortalReach.Allowed,
        ["GET /node"] = PortalReach.Allowed,
        ["GET /projects"] = PortalReach.Allowed,
        ["GET /projects/{**name}"] = PortalReach.Allowed,
        ["GET /flow-runs"] = PortalReach.Allowed,
        ["POST /flow-runs/{id:guid}/pause"] = PortalReach.Allowed,

        // A project's parcels screen: the project's types, whose stages lay out its columns, and its parcel list, which
        // also draws each parcel's view. No act on a parcel and no single parcel's route is open to a portal session.
        ["GET /types"] = PortalReach.Allowed,
        ["GET /parcels"] = PortalReach.Allowed,

        // Minting a code and closing sessions answer only the daemon token itself.
        [$"POST {PortalEndpoints.CodePath}"] = PortalReach.Refused,
        [$"POST {PortalEndpoints.ClosePath}"] = PortalReach.Refused,

        ["POST /stop"] = PortalReach.Refused,
        ["GET /flows"] = PortalReach.Refused,
        ["GET /agents"] = PortalReach.Refused,
        ["GET /agents/overlays"] = PortalReach.Refused,
        ["POST /agents/overlay"] = PortalReach.Refused,
        ["POST /agents/overlay/clear"] = PortalReach.Refused,
        ["GET /definitions"] = PortalReach.Refused,
        ["GET /definitions/{id:guid}"] = PortalReach.Refused,
        ["POST /definitions"] = PortalReach.Refused,
        ["POST /definitions/publish"] = PortalReach.Refused,
        ["POST /definitions/retire"] = PortalReach.Refused,
        ["GET /flow-runs/{id:guid}"] = PortalReach.Refused,
        ["POST /flow-runs"] = PortalReach.Refused,
        ["POST /flow-runs/{id:guid}/outcome"] = PortalReach.Refused,
        ["GET /window"] = PortalReach.Refused,
        ["GET /window/recipe"] = PortalReach.Refused,
        ["POST /window/attach"] = PortalReach.Refused,
        ["POST /projects"] = PortalReach.Refused,
        ["POST /projects/profile"] = PortalReach.Refused,
        ["GET /project-modules"] = PortalReach.Refused,
        ["POST /project-modules/settings"] = PortalReach.Refused,
        ["POST /project-modules/profile"] = PortalReach.Refused,
        ["POST /project-modules/on"] = PortalReach.Refused,
        ["POST /project-modules/off"] = PortalReach.Refused,
        ["GET /parcels/{id:guid}"] = PortalReach.Refused,
        ["POST /parcels"] = PortalReach.Refused,
        ["POST /parcels/move"] = PortalReach.Refused,
        ["POST /parcels/close"] = PortalReach.Refused,
        ["POST /parcels/migrate"] = PortalReach.Refused,
        ["POST /parcels/claim"] = PortalReach.Refused,
        ["POST /parcels/set-field"] = PortalReach.Refused,
        ["POST /parcels/relate"] = PortalReach.Refused,
        ["POST /events"] = PortalReach.Refused,
        ["POST /node/vouch"] = PortalReach.Refused,
        ["POST /join"] = PortalReach.Refused,
        ["GET /openapi/{documentName}.json"] = PortalReach.Refused,
    };

    /// <summary>
    /// The convention every mapped endpoint is built through: it carries the table's decision for its method and
    /// route pattern, or none unless the table names it, with one decision, under every method it answers.
    /// </summary>
    public static void Mark(EndpointBuilder endpoint)
    {
        if (endpoint is not RouteEndpointBuilder route)
        {
            return;
        }

        IReadOnlyList<string> methods = endpoint.Metadata.OfType<IHttpMethodMetadata>().LastOrDefault()?.HttpMethods ?? [];
        string[] keys = [.. methods.Select(m => KeyOf(m, route.RoutePattern.RawText))];
        if (keys.Length == 0 || !keys.All(Reaches.ContainsKey))
        {
            return;
        }

        if (keys.Select(k => Reaches[k]).Distinct().ToArray() is [PortalReach reach])
        {
            endpoint.Metadata.Add(new PortalAccess(reach));
        }
    }

    /// <summary>
    /// The key an endpoint answering <paramref name="method"/> at <paramref name="pattern"/> is found by in the table. A
    /// group's own route, mapped with an empty pattern, has a trailing slash in its pattern's text, which the key drops.
    /// </summary>
    public static string KeyOf(string method, string? pattern) =>
        pattern is { Length: > 1 } && pattern.EndsWith('/')
            ? $"{method} {pattern[..^1]}"
            : $"{method} {pattern}";
}
