using Clinical.Api.Http;
using Clinical.Application.Features.ClinicalHistory;
using Clinical.Domain.ClinicalHistory;
using Microsoft.AspNetCore.Mvc;

namespace Clinical.Api.Endpoints;

public sealed record RecordBloodTypeHttpRequest(
    BloodType? BloodType,
    ClinicalInformationSource Source = ClinicalInformationSource.PatientOrRepresentativeDeclared,
    string? ChangeReason = null,
    Guid? ExpectedConcurrencyStamp = null);

public sealed record DeclareNoKnownAllergiesHttpRequest(Guid? ExpectedConcurrencyStamp = null);

public sealed record AddAllergyHttpRequest(
    string Allergen,
    string? Reaction = null,
    AllergySeverity? Severity = null,
    ClinicalInformationSource Source = ClinicalInformationSource.PatientOrRepresentativeDeclared,
    Guid? ExpectedHistoryConcurrencyStamp = null);

public sealed record AddMedicalHistoryEntryHttpRequest(
    MedicalHistoryCategory Category,
    string Description,
    ClinicalInformationSource Source = ClinicalInformationSource.PatientOrRepresentativeDeclared);

public sealed record CorrectAllergyHttpRequest(
    string Allergen,
    string? Reaction,
    AllergySeverity? Severity,
    ClinicalInformationSource Source,
    string CorrectionReason);

public sealed record CorrectMedicalHistoryEntryHttpRequest(
    MedicalHistoryCategory Category,
    string Description,
    ClinicalInformationSource Source,
    string CorrectionReason);

internal static class ClinicalHistoryEndpoints
{
    public static void MapClinicalHistoryEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/v1/clinical-records/{recordId:guid}/history")
            .WithTags("ClinicalHistory")
            .RequireAuthorization();

        group.MapGet("/", async (
                Guid recordId,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                AuthorizedClinicalHistoryHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) => Results.Ok(await handler.GetAsync(auth, recordId, token)),
                ct))
            .WithName("GetClinicalHistory")
            .WithSummary("Get common clinical history with role-based projection")
            .Produces<ClinicalHistoryResponse>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);

        group.MapPut("/blood-type", async (
                Guid recordId,
                RecordBloodTypeHttpRequest request,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                AuthorizedClinicalHistoryHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) => Results.Ok(await handler.RecordBloodTypeAsync(
                    auth,
                    recordId,
                    request.BloodType,
                    request.Source,
                    request.ChangeReason,
                    request.ExpectedConcurrencyStamp,
                    token)),
                ct))
            .WithName("RecordBloodType")
            .WithSummary("Record or correct blood type with traceable change log")
            .Produces<ClinicalHistoryHeaderMutationResponse>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status409Conflict)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);

        group.MapPut("/no-known-allergies", async (
                Guid recordId,
                DeclareNoKnownAllergiesHttpRequest? request,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                AuthorizedClinicalHistoryHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) => Results.Ok(await handler.DeclareNoKnownAllergiesAsync(
                    auth,
                    recordId,
                    request?.ExpectedConcurrencyStamp,
                    token)),
                ct))
            .WithName("DeclareNoKnownAllergies")
            .WithSummary("Explicitly declare no known allergies")
            .Produces<ClinicalHistoryHeaderMutationResponse>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status409Conflict)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/allergies", async (
                Guid recordId,
                AddAllergyHttpRequest request,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                AuthorizedClinicalHistoryHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) =>
                {
                    var created = await handler.AddAllergyAsync(
                        auth,
                        recordId,
                        request.Allergen,
                        request.Reaction,
                        request.Severity,
                        request.Source,
                        request.ExpectedHistoryConcurrencyStamp,
                        token);
                    return Results.Created($"/v1/clinical-records/{recordId:D}/history/allergies/{created.Id:D}", created);
                },
                ct))
            .WithName("AddAllergy")
            .WithSummary("Record a new allergy in common clinical history")
            .Produces<AllergyDto>(StatusCodes.Status201Created)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status409Conflict)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/medical-entries", async (
                Guid recordId,
                AddMedicalHistoryEntryHttpRequest request,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                AuthorizedClinicalHistoryHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) =>
                {
                    var created = await handler.AddMedicalEntryAsync(
                        auth,
                        recordId,
                        request.Category,
                        request.Description,
                        request.Source,
                        token);
                    return Results.Created($"/v1/clinical-records/{recordId:D}/history/medical-entries/{created.Id:D}", created);
                },
                ct))
            .WithName("AddMedicalHistoryEntry")
            .WithSummary("Record a medical history or usual medication entry")
            .Produces<MedicalHistoryEntryDto>(StatusCodes.Status201Created)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/allergies/{allergyId:guid}/corrections", async (
                Guid recordId,
                Guid allergyId,
                CorrectAllergyHttpRequest request,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                AuthorizedClinicalHistoryHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) =>
                {
                    var replacement = await handler.CorrectAllergyAsync(
                        auth,
                        recordId,
                        allergyId,
                        request.Allergen,
                        request.Reaction,
                        request.Severity,
                        request.Source,
                        request.CorrectionReason,
                        token);
                    return Results.Created($"/v1/clinical-records/{recordId:D}/history/allergies/{replacement.Id:D}", replacement);
                },
                ct))
            .WithName("CorrectAllergy")
            .WithSummary("Correct an allergy entry preserving the original record")
            .Produces<AllergyDto>(StatusCodes.Status201Created)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status409Conflict)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/medical-entries/{entryId:guid}/corrections", async (
                Guid recordId,
                Guid entryId,
                CorrectMedicalHistoryEntryHttpRequest request,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                AuthorizedClinicalHistoryHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) =>
                {
                    var replacement = await handler.CorrectMedicalEntryAsync(
                        auth,
                        recordId,
                        entryId,
                        request.Category,
                        request.Description,
                        request.Source,
                        request.CorrectionReason,
                        token);
                    return Results.Created($"/v1/clinical-records/{recordId:D}/history/medical-entries/{replacement.Id:D}", replacement);
                },
                ct))
            .WithName("CorrectMedicalHistoryEntry")
            .WithSummary("Correct a medical history entry preserving the original record")
            .Produces<MedicalHistoryEntryDto>(StatusCodes.Status201Created)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status409Conflict)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);
    }
}
