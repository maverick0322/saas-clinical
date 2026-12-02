using Clinical.Api.Http;
using Clinical.Application.Features.Preparations;
using Clinical.Domain.Preparations;
using Microsoft.AspNetCore.Mvc;

namespace Clinical.Api.Endpoints;

public sealed record PreparationMeasurementsHttpDto(
    decimal? WeightKg = null,
    decimal? HeightCm = null,
    decimal? TemperatureCelsius = null,
    int? SystolicBloodPressureMmHg = null,
    int? DiastolicBloodPressureMmHg = null,
    int? HeartRateBpm = null,
    int? RespiratoryRateRpm = null,
    decimal? OxygenSaturationPercent = null,
    decimal? CapillaryGlucoseMgDl = null)
{
    internal PreparationMeasurements ToDomain() =>
        new(
            WeightKg,
            HeightCm,
            TemperatureCelsius,
            SystolicBloodPressureMmHg,
            DiastolicBloodPressureMmHg,
            HeartRateBpm,
            RespiratoryRateRpm,
            OxygenSaturationPercent,
            CapillaryGlucoseMgDl);
}

public sealed record CreatePreparationHttpRequest(
    string? PreliminaryNotes = null,
    PreparationMeasurementsHttpDto? Measurements = null);

public sealed record UpdatePreparationHttpRequest(
    Guid ExpectedConcurrencyStamp,
    string? PreliminaryNotes = null,
    PreparationMeasurementsHttpDto? Measurements = null);

public sealed record ReviewPreparationHttpRequest(
    Guid EncounterId,
    Guid ExpectedConcurrencyStamp);

public sealed record AddPreparationAddendumHttpRequest(
    string Reason,
    string Content);

internal static class PreparationEndpoints
{
    public static void MapPreparationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var recordGroup = endpoints.MapGroup("/v1/clinical-records/{recordId:guid}/preparations")
            .WithTags("Preparations")
            .RequireAuthorization();

        recordGroup.MapPost("/", async (
                Guid recordId,
                CreatePreparationHttpRequest request,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                PatientPreparationHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) =>
                {
                    var created = await handler.CreateAsync(
                        auth,
                        recordId,
                        request.PreliminaryNotes,
                        request.Measurements?.ToDomain(),
                        token);
                    return Results.Created($"/v1/preparations/{created.Id:D}", created);
                },
                ct))
            .WithName("CreatePatientPreparation")
            .WithSummary("Create a preliminary patient preparation with optional measurements")
            .Produces<PatientPreparationView>(StatusCodes.Status201Created)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);

        recordGroup.MapGet("/", async (
                Guid recordId,
                int? page,
                int? pageSize,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                PatientPreparationHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) => Results.Ok(await handler.ListByRecordAsync(
                    auth,
                    recordId,
                    page ?? 1,
                    pageSize ?? 20,
                    token)),
                ct))
            .WithName("ListPatientPreparations")
            .WithSummary("List patient preparations for a clinical record")
            .Produces<PatientPreparationPageView>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);

        var prepGroup = endpoints.MapGroup("/v1/preparations")
            .WithTags("Preparations")
            .RequireAuthorization();

        prepGroup.MapGet("/{preparationId:guid}", async (
                Guid preparationId,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                PatientPreparationHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) => Results.Ok(await handler.GetByIdAsync(auth, preparationId, token)),
                ct))
            .WithName("GetPatientPreparation")
            .WithSummary("Get a patient preparation and its addenda")
            .Produces<PatientPreparationDetailsView>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);

        prepGroup.MapPut("/{preparationId:guid}", async (
                Guid preparationId,
                UpdatePreparationHttpRequest request,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                PatientPreparationHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) => Results.Ok(await handler.UpdatePendingAsync(
                    auth,
                    preparationId,
                    request.ExpectedConcurrencyStamp,
                    request.PreliminaryNotes,
                    request.Measurements?.ToDomain(),
                    token)),
                ct))
            .WithName("UpdatePendingPatientPreparation")
            .WithSummary("Update a pending patient preparation")
            .Produces<PatientPreparationView>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status409Conflict)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);

        prepGroup.MapPost("/{preparationId:guid}/review", async (
                Guid preparationId,
                ReviewPreparationHttpRequest request,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                PatientPreparationHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) => Results.Ok(await handler.ReviewAsync(
                    auth,
                    preparationId,
                    request.EncounterId,
                    request.ExpectedConcurrencyStamp,
                    token)),
                ct))
            .WithName("ReviewPatientPreparation")
            .WithSummary("Explicitly review a pending patient preparation and link it to an in-progress encounter")
            .Produces<PatientPreparationView>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status409Conflict)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);

        prepGroup.MapPost("/{preparationId:guid}/addenda", async (
                Guid preparationId,
                AddPreparationAddendumHttpRequest request,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                PatientPreparationHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) =>
                {
                    var created = await handler.AddAddendumAsync(auth, preparationId, request.Reason, request.Content, token);
                    return Results.Created($"/v1/preparations/{preparationId:D}/addenda/{created.Id:D}", created);
                },
                ct))
            .WithName("AddPreparationAddendum")
            .WithSummary("Add a professional addendum to a reviewed preparation")
            .Produces<PatientPreparationAddendumView>(StatusCodes.Status201Created)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status409Conflict)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);
    }
}
