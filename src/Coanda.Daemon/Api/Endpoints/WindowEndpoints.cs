using Coanda.Daemon.Windows;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Coanda.Daemon.Api.Endpoints;

/// <summary>A project's window: attaching one, and showing it. The project is named in the query or the body.</summary>
public static class WindowEndpoints
{
    public const string Path = "/window";

    /// <summary>The path that attaches a window.</summary>
    public const string AttachPath = Path + "/attach";

    /// <summary>The path that shows <paramref name="project"/>'s window.</summary>
    public static string ShowPathOf(string project) => $"{Path}?project={Uri.EscapeDataString(project)}";

    public static IEndpointRouteBuilder MapWindowEndpoints(this IEndpointRouteBuilder routes)
    {
        RouteGroupBuilder group = routes.MapGroup(Path);

        group.MapGet("", async (HttpContext context, WindowService windows, string project, CancellationToken cancellationToken) =>
                Results.Ok(WindowView.From(await windows.ShowAsync(RequestPrincipal.PrincipalOf(context), project, cancellationToken))))
            .Produces<WindowView>();

        group.MapPost("/attach", async (HttpContext context, WindowService windows, WindowAttachRequest request, CancellationToken cancellationToken) =>
                Results.Ok(WindowAttachedView.From(await windows.AttachAsync(
                    RequestPrincipal.PrincipalOf(context), request.Project, request.Address, request.Token, cancellationToken))))
            .Produces<WindowAttachedView>();

        return routes;
    }
}
