using Clinical.Api.Http;
using Clinical.Application.Features.Metrics;
using Microsoft.AspNetCore.Mvc;

namespace Clinical.Api.Endpoints;

internal static class MetricsEndpoints
{
    public static void MapMetricsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/v1/metrics/clinic/encounters", async (
                [FromQuery] string? fromDateGmt6,
                [FromQuery] string? toDateGmt6,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                GetClinicEncountersMetricHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) => Results.Ok(await handler.HandleAsync(
                    auth,
                    fromDateGmt6,
                    toDateGmt6,
                    token)),
                ct))
            .WithTags("Metrics")
            .RequireAuthorization()
            .WithName("GetClinicEncountersMetric")
            .WithSummary("Get completed clinical encounters count and specialist breakdown for BI within optional GMT-6 date range")
            .WithDescription(
                "Restricted to AdminClinica within the authenticated tenant. Counts finalized encounters (Status=FINALIZADA) " +
                "filtered by EndedAtUtc in half-open GMT-6 bounds [from 06:00:00Z, to+1d 06:00:00Z), grouped by historical " +
                "SpecialistAccountId without decrypting or exposing sensitive clinical data, and writes an audit event.")
            .Produces<ClinicalKpiEnvelopeView>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);
    }
}
