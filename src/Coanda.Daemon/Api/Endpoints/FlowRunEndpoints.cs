using Coanda.Core;
using Coanda.Core.Agents;
using Coanda.Core.Definitions;
using Coanda.Core.FlowRuns;
using Coanda.Core.Flows;
using Coanda.Core.Registry;
using Coanda.Daemon.Definitions;
using Coanda.Daemon.FlowRuns;
using Coanda.Daemon.SystemSteps;
using Coanda.Sdk.Contract;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Coanda.Daemon.Api.Endpoints;

public static class FlowRunEndpoints
{
    public static IEndpointRouteBuilder MapFlowRunEndpoints(this IEndpointRouteBuilder routes)
    {
        RouteGroupBuilder group = routes.MapGroup("/flow-runs");

        group.MapGet("", async (HttpContext context, FlowRunService flowRuns, FlowRunWorkers workers, NodeHome home, string project, Guid? parcel, string? flowHash, string? agentHash, CancellationToken cancellationToken) =>
            {
                // A hash the query names with an empty value reaches the service's refusal as empty,
                // rather than as though it were not given, whatever the binding made of it.
                IReadOnlyList<FlowRun> list = await flowRuns.ListAsync(
                    RequestPrincipal.PrincipalOf(context), project, parcel,
                    Given(context, nameof(flowHash), flowHash), Given(context, nameof(agentHash), agentHash), cancellationToken);
                List<FlowRunView> views = [.. list.Select(f => FlowRunView.From(project.Trim(), f, workers, home))];
                return Results.Ok(views);
            })
            .Produces<List<FlowRunView>>();

        // The show alone carries, for each agent step launch, the model spec of the agent definition its recorded hash
        // resolves to on this node, so a launch that ran on another model spec, through a node-local overlay, reads as one.
        group.MapGet("/{id:guid}", async (HttpContext context, FlowRunService flowRuns, DefinitionService definitions, FlowRunWorkers workers, NodeHome home, Guid id, string project, CancellationToken cancellationToken) =>
            {
                Principal principal = RequestPrincipal.PrincipalOf(context);
                FlowRun? flowRun = await flowRuns.ShowAsync(principal, project, id, cancellationToken);
                if (flowRun is null)
                {
                    return Results.NotFound(new ErrorView($"No flow run {Ids.Short(id)} in project '{project}'."));
                }

                Dictionary<string, PublishedModelView> published = new(StringComparer.Ordinal);
                foreach (string hash in flowRun.Steps.Select(s => s.AgentHash).OfType<string>().Distinct(StringComparer.Ordinal))
                {
                    Definition? agent = await definitions.ResolveAgentByHashAsync(principal, project, hash, cancellationToken);
                    published[hash] = new PublishedModelView(agent is null ? null : AgentDefinition.FromJson(agent.Content).Model);
                }

                FlowRunView view = FlowRunView.From(project.Trim(), flowRun, workers, home);
                return Results.Ok(view with
                {
                    Steps = [.. view.Steps.Select(s => s.AgentHash is { } hash ? s with { Published = published[hash] } : s)],
                });
            })
            .Produces<FlowRunView>()
            .Produces<ErrorView>(StatusCodes.Status404NotFound);

        group.MapPost("", async (HttpContext context, FlowRunService flowRuns, FlowRunWorkers workers, NodeHome home, IFlowRunAdvancer advancer, FlowRunStartRequest request, CancellationToken cancellationToken) =>
            {
                string project = request.Project.Trim();
                FlowRun flowRun = await flowRuns.StartAsync(RequestPrincipal.PrincipalOf(context), project, request.ParcelId, request.Flow, cancellationToken);

                // The flow run advances on the daemon's own workers; the start answers without waiting for it.
                _ = advancer.RequestAdvance(project, flowRun.Id);
                return Results.Created($"/flow-runs/{flowRun.Id}", FlowRunView.From(project, flowRun, workers, home));
            })
            .Produces<FlowRunView>(StatusCodes.Status201Created);

        group.MapPost("/{id:guid}/pause", async (HttpContext context, FlowRunService flowRuns, FlowRunWorkers workers, NodeHome home, Guid id, FlowRunPauseRequest request, CancellationToken cancellationToken) =>
            {
                // The service computes no lever, and a resume performs the current step again, so the
                // lever names that step. An id the project does not hold reads as no flow run; the pause
                // itself then refuses it with the service's own rule.
                string project = request.Project.Trim();
                Principal principal = RequestPrincipal.PrincipalOf(context);
                FlowRun? current = await flowRuns.ShowAsync(principal, project, id, cancellationToken);
                string lever = FlowRunLevers.PerformAgain(current?.CurrentStep ?? string.Empty);
                FlowRun flowRun = await flowRuns.PauseAsync(principal, project, id, request.Reason, lever, cancellationToken);
                return Results.Ok(FlowRunView.From(project, flowRun, workers, home));
            })
            .Produces<FlowRunView>();

        group.MapPost("/{id:guid}/stop", async (HttpContext context, FlowRunService flowRuns, FlowRunWorkers workers, NodeHome home, Guid id, FlowRunStopRequest request, CancellationToken cancellationToken) =>
            {
                string project = request.Project.Trim();
                FlowRun flowRun = await flowRuns.StopAsync(RequestPrincipal.PrincipalOf(context), project, id, request.Reason, cancellationToken);
                return Results.Ok(FlowRunView.From(project, flowRun, workers, home));
            })
            .Produces<FlowRunView>();

        group.MapPost("/{id:guid}/outcome", async (HttpContext context, FlowRunService flowRuns, FlowSystemSteps systemSteps, FlowRunWorkers workers, NodeHome home, Guid id, FlowRunOutcomeRequest request, CancellationToken cancellationToken) =>
            {
                // A done result is recorded as the same result answered at the dispatch would be: checked
                // against the step's result schema, against the visit the service records it on. The
                // service hands the flow run to the daemon's workers; the record answers without waiting. The
                // request's JSON binding lets a result through with no verdict, which no result may record.
                string project = request.Project.Trim();
                Func<FlowStep, SystemStepAnswer> outcomeOf = request.Outcome switch
                {
                    DispatchAnswer.Done { Result: { Verdict: not null } result } => step => systemSteps.RecordedDone(step, result),
                    DispatchAnswer.Done { Result: not null } => throw new DomainException(
                        $"Dispatch {Ids.Short(request.DispatchId)} is recorded done with its result's verdict; the request's result gives none."),
                    DispatchAnswer.Done => throw new DomainException(
                        $"Dispatch {Ids.Short(request.DispatchId)} is recorded done with its result document; the request gives none."),
                    DispatchAnswer.Paused paused => _ => new SystemStepAnswer.Paused(paused.Reason, paused.Lever),
                    _ => throw new DomainException(
                        $"Dispatch {Ids.Short(request.DispatchId)} is recorded with its outcome, a result or a pause; the request carries neither."),
                };
                FlowRun flowRun = await flowRuns.RecordOutcomeAsync(
                    RequestPrincipal.PrincipalOf(context), project, id, request.DispatchId, outcomeOf, cancellationToken);
                return Results.Ok(FlowRunView.From(project, flowRun, workers, home));
            })
            .Produces<FlowRunView>()
            .Produces<ErrorView>(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/{id:guid}/resume", async (HttpContext context, FlowRunService flowRuns, FlowRunWorkers workers, NodeHome home, Guid id, FlowRunResumeRequest request, CancellationToken cancellationToken) =>
            {
                // The service hands a resumed flow run to the daemon's workers; the resume answers without waiting for it.
                string project = request.Project.Trim();
                FlowRun flowRun = await flowRuns.ResumeAsync(
                    RequestPrincipal.PrincipalOf(context), project, id, request.Note, request.Answer, cancellationToken);
                return Results.Ok(FlowRunView.From(project, flowRun, workers, home));
            })
            .Produces<FlowRunView>();

        return routes;
    }

    /// <summary>The bound <paramref name="value"/> of the query parameter <paramref name="name"/>, empty when the query names it with no value, or null when the query does not name it.</summary>
    private static string? Given(HttpContext context, string name, string? value) =>
        context.Request.Query.ContainsKey(name)
            ? value ?? string.Empty
            : null;
}
