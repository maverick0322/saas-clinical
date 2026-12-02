using Clinical.Api.Http;
using Clinical.Application.Features.Timeline;
using Microsoft.AspNetCore.Mvc;

namespace Clinical.Api.Endpoints;

internal static class TimelineEndpoints
{
    public static void MapTimelineEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/v1/clinical-records/{recordId:guid}/timeline", async (
                Guid recordId,
                [FromQuery] string? fromDateGmt6,
                [FromQuery] string? toDateGmt6,
                [FromQuery] int? page,
                [FromQuery] int? pageSize,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                GetClinicalTimelineHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) => Results.Ok(await handler.HandleAsync(
                    auth,
                    recordId,
                    fromDateGmt6,
                    toDateGmt6,
                    page ?? 1,
                    pageSize ?? 20,
                    token)),
                ct))
            .WithTags("Timeline")
            .RequireAuthorization()
            .WithName("GetClinicalRecordTimeline")
            .WithSummary("Get chronological clinical timeline for an authorized specialist")
            .Produces<ClinicalTimelinePageView>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);
    }
}
