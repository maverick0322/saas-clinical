using Clinical.Api.Http;
using Clinical.Application.Common;
using Clinical.Application.Features.Patients.CheckDuplicatePatients;
using Clinical.Application.Features.Patients.GetPatient;
using Clinical.Application.Features.Patients.RegisterPatient;
using Clinical.Application.Features.Patients.SearchPatients;
using Clinical.Application.Features.Patients.UpdatePatientAdministrative;
using Microsoft.AspNetCore.Mvc;

namespace Clinical.Api.Endpoints;

internal static class PatientEndpoints
{
    public static void MapPatientEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/v1/patients")
            .WithTags("Patients")
            .RequireAuthorization();

        group.MapPost("/", async (
                RegisterPatientHttpRequest request,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                RegisterPatientHandler handler,
                IClinicalAuditWriter auditWriter,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) =>
                {
                    var command = new RegisterPatientCommand(
                        request.GivenNames,
                        request.FirstSurname,
                        request.SecondSurname,
                        request.BirthDate,
                        request.Curp,
                        request.Sex,
                        request.Gender,
                        request.MaritalStatus,
                        request.Occupation,
                        request.Phone,
                        request.Email,
                        request.Address?.ToInput(),
                        request.EmergencyContact?.ToInput());

                    var created = await handler.HandleAuthorizedAsync(auth, command, auditWriter, token);
                    var response = new RegisterPatientHttpResponse(
                        created.PatientId,
                        created.ClinicalRecordId,
                        created.PatientCode,
                        created.FullName,
                        created.CreatedAtUtc,
                        created.ConcurrencyStamp);

                    return Results.Created($"/v1/patients/{response.PatientId:D}", response);
                },
                ct))
            .WithName("RegisterPatient")
            .WithSummary("Register a patient and clinical record atomically")
            .WithDescription("Creates a patient and an unassigned clinical record within the tenant database.")
            .Produces<RegisterPatientHttpResponse>(StatusCodes.Status201Created)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/", async (
                string? q,
                int? page,
                int? pageSize,
                Guid? specialistId,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                SearchPatientsHandler handler,
                IClinicalAuditWriter auditWriter,
                TimeProvider timeProvider,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) =>
                {
                    var result = await handler.ListVisibleAsync(
                        auth,
                        q,
                        page ?? 1,
                        pageSize ?? 10,
                        auditWriter,
                        timeProvider,
                        token,
                        specialistId);

                    var response = new SearchPatientsHttpResponse(
                        result.Items.Select(x => new PatientSearchItemHttpDto(
                            x.PatientId,
                            x.ClinicalRecordId,
                            x.PatientCode,
                            x.FullName,
                            x.BirthYear)).ToArray(),
                        result.TotalCount,
                        result.Page,
                        result.PageSize);

                    return Results.Ok(response);
                },
                ct))
            .WithName("ListVisiblePatients")
            .WithSummary("List visible patients with optional live filter")
            .WithDescription("Returns paginated visible patients for the authenticated actor's scope without requiring a 4-character minimum.")
            .Produces<SearchPatientsHttpResponse>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/search", async (
                SearchPatientsHttpRequest request,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                SearchPatientsHandler handler,
                IClinicalAuditWriter auditWriter,
                TimeProvider timeProvider,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) =>
                {
                    var page = await handler.HandleAuthorizedAsync(
                        auth,
                        new SearchPatientsQuery(request.SearchTerm, request.Page, request.PageSize),
                        auditWriter,
                        timeProvider,
                        token);

                    var response = new SearchPatientsHttpResponse(
                        page.Items.Select(x => new PatientSearchItemHttpDto(
                            x.PatientId,
                            x.ClinicalRecordId,
                            x.PatientCode,
                            x.FullName,
                            x.BirthYear)).ToArray(),
                        page.TotalCount,
                        page.Page,
                        page.PageSize);

                    return Results.Ok(response);
                },
                ct))
            .WithName("SearchPatients")
            .WithSummary("Search visible patients by code or normalized name")
            .WithDescription("Applies authorization scope in SQL before counting and paginating (max 50 per page; min 4 chars for name).")
            .Produces<SearchPatientsHttpResponse>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/duplicate-check", async (
                CheckDuplicatePatientsHttpRequest request,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                CheckDuplicatePatientsHandler handler,
                IClinicalAuditWriter auditWriter,
                TimeProvider timeProvider,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) =>
                {
                    var result = await handler.HandleAuthorizedAsync(
                        auth,
                        new CheckDuplicatePatientsQuery(
                            request.GivenNames,
                            request.FirstSurname,
                            request.SecondSurname,
                            request.BirthDate,
                            request.MaxCandidates),
                        auditWriter,
                        timeProvider,
                        token);

                    var response = new CheckDuplicatePatientsHttpResponse(
                        result.Matches.Select(m => new DuplicateCandidateHttpDto(
                            m.PatientId,
                            m.ClinicalRecordId,
                            m.PatientCode,
                            m.FullName,
                            m.BirthDate)).ToArray(),
                        result.HasPossibleDuplicates,
                        result.IsInconclusive,
                        "Advisory check scoped exclusively to patients visible to the authenticated actor.");

                    return Results.Ok(response);
                },
                ct))
            .WithName("CheckDuplicatePatients")
            .WithSummary("Advisory duplicate patient check within authorized scope")
            .WithDescription("Returns advisory matches on normalized name and birth date restricted to the actor's visible scope.")
            .Produces<CheckDuplicatePatientsHttpResponse>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/{patientId:guid}", async (
                Guid patientId,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                GetPatientHandler handler,
                IClinicalAuditWriter auditWriter,
                TimeProvider timeProvider,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) =>
                {
                    var view = await handler.GetByIdAuthorizedAsync(
                        auth,
                        patientId,
                        auditWriter,
                        timeProvider,
                        token);

                    return Results.Ok(PatientAdministrativeHttpResponse.FromView(view));
                },
                ct))
            .WithName("GetPatientAdministrative")
            .WithSummary("Get administrative patient sheet")
            .WithDescription("Returns administrative patient data only; never exposes clinical history, allergies, or notes.")
            .Produces<PatientAdministrativeHttpResponse>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);

        group.MapPut("/{patientId:guid}", async (
                Guid patientId,
                UpdatePatientAdministrativeHttpRequest request,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                UpdatePatientAdministrativeHandler handler,
                IClinicalAuditWriter auditWriter,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) =>
                {
                    var command = new UpdatePatientAdministrativeCommand(
                        patientId,
                        request.ExpectedConcurrencyStamp,
                        request.GivenNames,
                        request.FirstSurname,
                        request.SecondSurname,
                        request.BirthDate,
                        request.Curp,
                        request.Sex,
                        request.Gender,
                        request.MaritalStatus,
                        request.Occupation,
                        request.Phone,
                        request.Email,
                        request.Address?.ToInput(),
                        request.EmergencyContact?.ToInput());

                    var updated = await handler.HandleAuthorizedAsync(
                        auth,
                        command,
                        auditWriter,
                        token);

                    return Results.Ok(PatientAdministrativeHttpResponse.FromView(updated));
                },
                ct))
            .WithName("UpdatePatientAdministrative")
            .WithSummary("Update administrative patient sheet with optimistic concurrency")
            .WithDescription("Updates mutable administrative fields while preserving PatientCode, creation audit, and clinical data.")
            .Produces<PatientAdministrativeHttpResponse>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status409Conflict)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);
    }
}
