using Coanda.Core.Registry;
using Coanda.Daemon.Attention;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Coanda.Daemon.Api.Endpoints;

public static class AttentionEndpoints
{
    public static IEndpointRouteBuilder MapAttentionEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/attention", async (HttpContext context, AttentionService attention, string? project, CancellationToken cancellationToken) =>
            {
                IReadOnlyList<AttentionEntry> paused = await attention.ListAsync(RequestPrincipal.PrincipalOf(context), Named(context, project), cancellationToken);
                List<AttentionView> views = [.. paused.Select(AttentionView.From)];
                return Results.Ok(views);
            })
            .Produces<List<AttentionView>>();

        // The entries held apart from the paused flow runs, each naming its kind: the parcels held because a blocker
        // closed without releasing them, then the follows held in a parcel's follow queue after a failed start.
        routes.MapGet("/attention/held", async (HttpContext context, AttentionService attention, string? project, CancellationToken cancellationToken) =>
            {
                Principal principal = RequestPrincipal.PrincipalOf(context);
                string? named = Named(context, project);
                IReadOnlyList<HeldParcelEntry> parcels = await attention.HeldParcelsAsync(principal, named, cancellationToken);
                IReadOnlyList<HeldFollow> follows = await attention.HeldFollowsAsync(principal, named, cancellationToken);
                List<HeldView> views = [.. parcels.Select(HeldView.From), .. follows.Select(HeldView.From)];
                return Results.Ok(views);
            })
            .Produces<List<HeldView>>();

        return routes;
    }

    /// <summary>
    /// The project the query names: a project named with an empty value reaches the service's refusal as empty,
    /// rather than as though no project were named.
    /// </summary>
    private static string? Named(HttpContext context, string? project) =>
        context.Request.Query.ContainsKey(nameof(project))
            ? project ?? string.Empty
            : null;
}
