using Clinical.Api.Http;
using Clinical.Application.Features.Encounters;
using Microsoft.AspNetCore.Mvc;

namespace Clinical.Api.Endpoints;

public sealed record StartEncounterHttpRequest(
    string Reason,
    Guid? AppointmentId = null,
    Guid? PreparationIdToReview = null,
    Guid? ExpectedPreparationConcurrencyStamp = null);

public sealed record FinalizeEncounterHttpRequest(Guid ExpectedConcurrencyStamp);

internal static class EncounterEndpoints
{
    public static void MapEncounterEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var recordGroup = endpoints.MapGroup("/v1/clinical-records/{recordId:guid}/encounters")
            .WithTags("Encounters")
            .RequireAuthorization();

        recordGroup.MapPost("/", async (
                Guid recordId,
                StartEncounterHttpRequest request,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                ClinicalEncounterHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) =>
                {
                    var started = await handler.StartAsync(
                        auth,
                        recordId,
                        request.AppointmentId,
                        request.PreparationIdToReview,
                        request.ExpectedPreparationConcurrencyStamp,
                        request.Reason,
                        token);
                    return Results.Created($"/v1/encounters/{started.Encounter.Id:D}", started);
                },
                ct))
            .WithName("StartClinicalEncounter")
            .WithSummary("Start a clinical encounter with optional atomic preparation review")
            .Produces<EncounterStartView>(StatusCodes.Status201Created)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status409Conflict)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);

        recordGroup.MapGet("/", async (
                Guid recordId,
                int? page,
                int? pageSize,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                ClinicalEncounterHandler handler,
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
            .WithName("ListClinicalEncounters")
            .WithSummary("List clinical encounters for a clinical record")
            .Produces<EncounterPageView>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);

        var encounterGroup = endpoints.MapGroup("/v1/encounters")
            .WithTags("Encounters")
            .RequireAuthorization();

        encounterGroup.MapGet("/billable", async (
                int? page,
                int? pageSize,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                ClinicalEncounterHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) => Results.Ok(await handler.ListBillableAsync(
                    auth,
                    page ?? 1,
                    pageSize ?? 50,
                    token)),
                ct))
            .WithName("ListBillableEncounters")
            .WithSummary("List finalized encounters available for administrative billing")
            .WithDescription("Returns administrative-only finalized encounter summaries within the actor's visible scope (AdminClinica or linked Auxiliar).")
            .Produces<Clinical.Application.Common.BillableEncounterPage>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);

        encounterGroup.MapGet("/{encounterId:guid}", async (
                Guid encounterId,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                ClinicalEncounterHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) => Results.Ok(await handler.GetByIdAsync(auth, encounterId, token)),
                ct))
            .WithName("GetClinicalEncounter")
            .WithSummary("Get clinical encounter details")
            .Produces<ClinicalEncounterView>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);

        encounterGroup.MapPost("/{encounterId:guid}/finalize", async (
                Guid encounterId,
                FinalizeEncounterHttpRequest request,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                ClinicalEncounterHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) => Results.Ok(await handler.FinalizeAsync(
                    auth,
                    encounterId,
                    request.ExpectedConcurrencyStamp,
                    token)),
                ct))
            .WithName("FinalizeClinicalEncounter")
            .WithSummary("Finalize an in-progress clinical encounter")
            .Produces<ClinicalEncounterView>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status409Conflict)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);
    }
}
