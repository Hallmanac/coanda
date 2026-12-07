using Coanda.Daemon.Definitions;
using Coanda.Daemon.Executors;
using Coanda.Daemon.Windows;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Coanda.Daemon.Api.Endpoints;

/// <summary>A project's window: attaching one, showing it, and the recipe it is launched from. The project is named in the query or the body.</summary>
public static class WindowEndpoints
{
    public const string Path = "/window";

    /// <summary>The path that attaches a window.</summary>
    public const string AttachPath = Path + "/attach";

    /// <summary>The path that shows <paramref name="project"/>'s window.</summary>
    public static string ShowPathOf(string project) => $"{Path}?project={Uri.EscapeDataString(project)}";

    /// <summary>The path that answers <paramref name="project"/>'s window recipe.</summary>
    public static string RecipePathOf(string project) => $"{Path}/recipe?project={Uri.EscapeDataString(project)}";

    public static IEndpointRouteBuilder MapWindowEndpoints(this IEndpointRouteBuilder routes)
    {
        RouteGroupBuilder group = routes.MapGroup(Path);

        group.MapGet("", async (HttpContext context, WindowService windows, string project, CancellationToken cancellationToken) =>
                Results.Ok(WindowView.From(await windows.ShowAsync(RequestPrincipal.PrincipalOf(context), project, cancellationToken))))
            .Produces<WindowView>();

        group.MapGet("/recipe", async (
                HttpContext context, WindowService windows, DefinitionService definitions, IAgentExecutor executor, string project, CancellationToken cancellationToken) =>
            {
                WindowRecipe recipe = await windows.RecipeAsync(RequestPrincipal.PrincipalOf(context), project, definitions, cancellationToken);
                return Results.Ok(WindowRecipeView.From(recipe, WindowLaunch.ExecutableOf(executor)));
            })
            .Produces<WindowRecipeView>();

        group.MapPost("/attach", async (HttpContext context, WindowService windows, WindowAttachRequest request, CancellationToken cancellationToken) =>
                Results.Ok(WindowAttachedView.From(await windows.AttachAsync(
                    RequestPrincipal.PrincipalOf(context), request.Project, request.Address, request.Token, cancellationToken))))
            .Produces<WindowAttachedView>();

        return routes;
    }
}
