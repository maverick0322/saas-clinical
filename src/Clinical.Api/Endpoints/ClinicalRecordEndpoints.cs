using Clinical.Api.Http;
using Clinical.Application.Features.ClinicalRecords.GetClinicalRecordHeader;
using Clinical.Application.Features.PrimaryAssignments.AssignInitialPrimarySpecialist;
using Clinical.Application.Features.PrimaryAssignments.GetAssignmentHistory;
using Clinical.Application.Features.PrimaryAssignments.ReassignPrimarySpecialist;
using Microsoft.AspNetCore.Mvc;

namespace Clinical.Api.Endpoints;

internal static class ClinicalRecordEndpoints
{
    public static void MapClinicalRecordEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/v1/clinical-records")
            .WithTags("ClinicalRecords")
            .RequireAuthorization();

        group.MapGet("/{recordId:guid}", async (
                Guid recordId,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                GetClinicalRecordHeaderHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) =>
                {
                    var header = await handler.HandleAsync(auth, recordId, token);
                    var response = new ClinicalRecordHeaderHttpResponse(
                        header.ClinicalRecordId,
                        header.PatientId,
                        header.PatientCode,
                        header.PatientFullName,
                        header.CreatedAtUtc,
                        header.CreatedBy,
                        header.ActivePrimaryAssignment is null
                            ? null
                            : PrimarySpecialistAssignmentHttpResponse.FromView(header.ActivePrimaryAssignment));

                    return Results.Ok(response);
                },
                ct))
            .WithName("GetClinicalRecordHeader")
            .WithSummary("Get administrative clinical record header and active primary assignment")
            .WithDescription("Returns only header and active primary specialist assignment; never exposes clinical history or notes.")
            .Produces<ClinicalRecordHeaderHttpResponse>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/{recordId:guid}/primary-assignment", async (
                Guid recordId,
                AssignPrimarySpecialistHttpRequest request,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                AssignInitialPrimarySpecialistHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) =>
                {
                    var assigned = await handler.HandleAsync(
                        auth,
                        new AssignInitialPrimarySpecialistCommand(recordId, request.SpecialistAccountId),
                        token);

                    var response = PrimarySpecialistAssignmentHttpResponse.FromView(assigned);
                    return Results.Created($"/v1/clinical-records/{recordId:D}/primary-assignment", response);
                },
                ct))
            .WithName("AssignInitialPrimarySpecialist")
            .WithSummary("Assign initial primary specialist to an unassigned clinical record")
            .WithDescription("Validates specialist via IdentityDirectoryService and enforces single active assignment under concurrency.")
            .Produces<PrimarySpecialistAssignmentHttpResponse>(StatusCodes.Status201Created)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status409Conflict)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);

        group.MapPut("/{recordId:guid}/primary-assignment", async (
                Guid recordId,
                ReassignPrimarySpecialistHttpRequest request,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                ReassignPrimarySpecialistHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) =>
                {
                    var reassigned = await handler.HandleAsync(
                        auth,
                        new ReassignPrimarySpecialistCommand(
                            recordId,
                            request.SpecialistAccountId,
                            request.ExpectedActiveAssignmentId),
                        token);

                    return Results.Ok(PrimarySpecialistAssignmentHttpResponse.FromView(reassigned));
                },
                ct))
            .WithName("ReassignPrimarySpecialist")
            .WithSummary("Reassign primary specialist atomically while preserving history")
            .WithDescription("Reserved to ADMIN_CLINICA; requires ExpectedActiveAssignmentId optimistic precondition, closes previous assignment and creates new active assignment in one transaction.")
            .Produces<PrimarySpecialistAssignmentHttpResponse>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status409Conflict)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/{recordId:guid}/assignment-history", async (
                Guid recordId,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                GetAssignmentHistoryHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) =>
                {
                    var history = await handler.HandleAsync(auth, recordId, token);
                    var response = new AssignmentHistoryHttpResponse(
                        history.ClinicalRecordId,
                        history.Assignments.Select(PrimarySpecialistAssignmentHttpResponse.FromView).ToArray());

                    return Results.Ok(response);
                },
                ct))
            .WithName("GetPrimaryAssignmentHistory")
            .WithSummary("Get primary specialist assignment history for a clinical record")
            .WithDescription("Accessible to ADMIN_CLINICA and the currently active primary ESPECIALISTA; denied to AUXILIAR.")
            .Produces<AssignmentHistoryHttpResponse>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);
    }
}
