using Coanda.Daemon.Modules;
using Coanda.Daemon.Projects;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Coanda.Daemon.Api.Endpoints;

/// <summary>
/// A module in a project: whether it is switched on, and its settings. The project and the module are named in
/// the query or the body, never in a path segment of the module's own, so no route names a module. A switch
/// answers with the project's modules as they stand after it, and every other call with the module's settings
/// as they stand after it.
/// </summary>
public static class ProjectModuleEndpoints
{
    public const string Path = "/project-modules";

    /// <summary>The path that shows the module's settings in the project.</summary>
    public static string ShowPathOf(string project, string module) =>
        $"{Path}?project={Uri.EscapeDataString(project)}&module={Uri.EscapeDataString(module)}";

    public static IEndpointRouteBuilder MapProjectModuleEndpoints(this IEndpointRouteBuilder routes)
    {
        RouteGroupBuilder group = routes.MapGroup(Path);

        group.MapGet("", async (HttpContext context, ModuleSettingsService modules, string project, string module, CancellationToken cancellationToken) =>
                Results.Ok(await modules.ShowAsync(RequestPrincipal.PrincipalOf(context), project, module, cancellationToken)))
            .Produces<ModuleSettingsShown>();

        group.MapPost("/settings", async (HttpContext context, ModuleSettingsService modules, ProjectModuleSetRequest request, CancellationToken cancellationToken) =>
                Results.Ok(await modules.SetAsync(
                    RequestPrincipal.PrincipalOf(context), request.Project, request.Module, request.Name, request.Value, cancellationToken)))
            .Produces<ModuleSettingsShown>();

        group.MapPost("/profile", async (HttpContext context, ModuleSettingsService modules, ProjectModuleSelectProfileRequest request, CancellationToken cancellationToken) =>
                Results.Ok(await modules.SelectProfileAsync(
                    RequestPrincipal.PrincipalOf(context), request.Project, request.Module, request.Profile, cancellationToken)))
            .Produces<ModuleSettingsShown>();

        group.MapPost("/on", async (HttpContext context, ProjectService projects, HostedModules hosted, ProjectModuleSwitchRequest request, CancellationToken cancellationToken) =>
                Results.Ok(await projects.SwitchOnAsync(
                    RequestPrincipal.PrincipalOf(context), request.Project, request.Module, hosted.Names, cancellationToken)))
            .Produces<ProjectModuleSwitched>();

        group.MapPost("/off", async (HttpContext context, ProjectService projects, ProjectModuleSwitchRequest request, CancellationToken cancellationToken) =>
                Results.Ok(await projects.SwitchOffAsync(RequestPrincipal.PrincipalOf(context), request.Project, request.Module, cancellationToken)))
            .Produces<ProjectModuleSwitched>();

        return routes;
    }
}
