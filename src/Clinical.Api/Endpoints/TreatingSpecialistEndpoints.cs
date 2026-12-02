using Clinical.Api.Http;
using Clinical.Application.Features.TreatingAssignments;
using Microsoft.AspNetCore.Mvc;

namespace Clinical.Api.Endpoints;

internal static class TreatingSpecialistEndpoints
{
    public static void MapTreatingSpecialistEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/v1/clinical-records/{recordId:guid}/treating-specialists")
            .WithTags("TreatingSpecialists")
            .RequireAuthorization();

        group.MapGet("/", async (
                Guid recordId,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                ListTreatingSpecialistsHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) =>
                {
                    var result = await handler.HandleAsync(auth, recordId, token);
                    return Results.Ok(result);
                },
                ct))
            .WithName("ListTreatingSpecialists")
            .WithSummary("List treating specialist assignments for a clinical record")
            .Produces<TreatingSpecialistsListView>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/", async (
                Guid recordId,
                AssignPrimarySpecialistHttpRequest request,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                AssignTreatingSpecialistHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) =>
                {
                    var created = await handler.HandleAsync(
                        auth,
                        new AssignTreatingSpecialistCommand(recordId, request.SpecialistAccountId),
                        token);
                    return Results.Created(
                        $"/v1/clinical-records/{recordId:D}/treating-specialists/{created.Id:D}",
                        created);
                },
                ct))
            .WithName("AssignTreatingSpecialist")
            .WithSummary("Assign an additional treating specialist to a clinical record")
            .Produces<TreatingSpecialistAssignmentView>(StatusCodes.Status201Created)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status409Conflict)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/{assignmentId:guid}/end", async (
                Guid recordId,
                Guid assignmentId,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                EndTreatingSpecialistHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) =>
                {
                    var ended = await handler.HandleAsync(
                        auth,
                        new EndTreatingSpecialistCommand(recordId, assignmentId),
                        token);
                    return Results.Ok(ended);
                },
                ct))
            .WithName("EndTreatingSpecialist")
            .WithSummary("End an active treating specialist assignment preserving history")
            .Produces<TreatingSpecialistAssignmentView>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status409Conflict)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);
    }
}
