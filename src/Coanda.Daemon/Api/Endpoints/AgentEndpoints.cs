using Coanda.Core.Agents;
using Coanda.Core.Definitions;
using Coanda.Core.Registry;
using Coanda.Daemon.Definitions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Coanda.Daemon.Api.Endpoints;

public static class AgentEndpoints
{
    public static IEndpointRouteBuilder MapAgentEndpoints(this IEndpointRouteBuilder routes)
    {
        RouteGroupBuilder group = routes.MapGroup("/agents");

        group.MapGet("", async (HttpContext context, DefinitionService definitions, AgentOverlayService overlays, string project, CancellationToken cancellationToken) =>
            {
                Principal principal = RequestPrincipal.PrincipalOf(context);
                IReadOnlyList<Definition> agents = await definitions.ListAgentsAsync(principal, project, cancellationToken);
                IReadOnlyList<AgentOverlay> held = await overlays.OverlaysAsync(principal, project, cancellationToken);
                List<AgentView> views =
                [
                    .. agents.Select(a => AgentView.From(a, held.FirstOrDefault(o => DefinitionResolution.SameName(o.Agent, a.Name)))),
                ];
                return Results.Ok(views);
            })
            .Produces<List<AgentView>>();

        // Every overlay this node holds for the project, whether or not resolution still returns its agent.
        group.MapGet("/overlays", async (HttpContext context, AgentOverlayService overlays, string project, CancellationToken cancellationToken) =>
            {
                IReadOnlyList<AgentOverlay> held = await overlays.OverlaysAsync(RequestPrincipal.PrincipalOf(context), project, cancellationToken);
                List<AgentOverlayView> views = [.. held.Select(AgentOverlayView.From)];
                return Results.Ok(views);
            })
            .Produces<List<AgentOverlayView>>();

        group.MapPost("/overlay", async (HttpContext context, AgentOverlayService overlays, AgentOverlaySetRequest request, CancellationToken cancellationToken) =>
            {
                (AgentOverlay overlay, ModelSpec published) = await overlays.SetAsync(
                    RequestPrincipal.PrincipalOf(context), request.Project, request.Agent, request.Model, request.Effort, cancellationToken);
                return Results.Ok(new AgentOverlayChangeView(overlay.Project, overlay.Agent, published, overlay.Spec));
            })
            .Produces<AgentOverlayChangeView>();

        group.MapPost("/overlay/clear", async (HttpContext context, AgentOverlayService overlays, DefinitionService definitions, AgentOverlayClearRequest request, CancellationToken cancellationToken) =>
            {
                Principal principal = RequestPrincipal.PrincipalOf(context);
                AgentOverlay cleared = await overlays.ClearAsync(principal, request.Project, request.Agent, cancellationToken);
                Definition? published = await definitions.ResolveAgentAsync(principal, cleared.Project, cleared.Agent, cancellationToken);
                ModelSpec? model = published is null
                    ? null
                    : AgentDefinition.FromJson(published.Content).Model;
                return Results.Ok(new AgentOverlayChangeView(cleared.Project, cleared.Agent, model, cleared.Spec));
            })
            .Produces<AgentOverlayChangeView>();

        return routes;
    }
}
