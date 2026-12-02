using Clinical.Api.Http;
using Clinical.Application.Features.Notes;
using Microsoft.AspNetCore.Mvc;

namespace Clinical.Api.Endpoints;

public sealed record CreateClinicalNoteDraftHttpRequest(
    string? Subjective = null,
    string? Objective = null,
    string? Assessment = null,
    string? Plan = null);

public sealed record UpdateClinicalNoteDraftHttpRequest(
    Guid ExpectedConcurrencyStamp,
    string? Subjective = null,
    string? Objective = null,
    string? Assessment = null,
    string? Plan = null);

public sealed record CloseClinicalNoteHttpRequest(Guid ExpectedConcurrencyStamp);

public sealed record AddClinicalNoteAddendumHttpRequest(
    string Reason,
    string Content);

internal static class ClinicalNoteEndpoints
{
    public static void MapClinicalNoteEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var encounterNotes = endpoints.MapGroup("/v1/encounters/{encounterId:guid}/notes")
            .WithTags("ClinicalNotes")
            .RequireAuthorization();

        encounterNotes.MapPost("/", async (
                Guid encounterId,
                CreateClinicalNoteDraftHttpRequest request,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                ClinicalNoteHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) =>
                {
                    var created = await handler.CreateDraftAsync(
                        auth,
                        encounterId,
                        request.Subjective,
                        request.Objective,
                        request.Assessment,
                        request.Plan,
                        token);
                    return Results.Created($"/v1/clinical-notes/{created.Id:D}", created);
                },
                ct))
            .WithName("CreateClinicalNoteDraft")
            .WithSummary("Create a flexible SOAP draft note for an own encounter")
            .Produces<ClinicalNoteView>(StatusCodes.Status201Created)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);

        encounterNotes.MapGet("/", async (
                Guid encounterId,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                ClinicalNoteHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) => Results.Ok(await handler.ListByEncounterAsync(auth, encounterId, token)),
                ct))
            .WithName("ListEncounterNotes")
            .WithSummary("List closed notes and own drafts for an encounter")
            .Produces<IReadOnlyList<ClinicalNoteView>>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);

        var noteGroup = endpoints.MapGroup("/v1/clinical-notes")
            .WithTags("ClinicalNotes")
            .RequireAuthorization();

        noteGroup.MapGet("/open", async (
                int? page,
                int? pageSize,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                ClinicalNoteHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) => Results.Ok(await handler.ListOpenDraftsAsync(
                    auth,
                    page ?? 1,
                    pageSize ?? 20,
                    token)),
                ct))
            .WithName("ListOpenClinicalNotes")
            .WithSummary("List paginated open draft notes authored by the current specialist within active scope")
            .Produces<OpenClinicalNotesPageView>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);

        noteGroup.MapGet("/{noteId:guid}", async (
                Guid noteId,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                ClinicalNoteHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) => Results.Ok(await handler.GetByIdAsync(auth, noteId, token)),
                ct))
            .WithName("GetClinicalNote")
            .WithSummary("Get a closed clinical note or own draft with its addenda")
            .Produces<ClinicalNoteDetailsView>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);

        noteGroup.MapPut("/{noteId:guid}", async (
                Guid noteId,
                UpdateClinicalNoteDraftHttpRequest request,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                ClinicalNoteHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) => Results.Ok(await handler.UpdateDraftAsync(
                    auth,
                    noteId,
                    request.ExpectedConcurrencyStamp,
                    request.Subjective,
                    request.Objective,
                    request.Assessment,
                    request.Plan,
                    token)),
                ct))
            .WithName("UpdateClinicalNoteDraft")
            .WithSummary("Update an own draft clinical note")
            .Produces<ClinicalNoteView>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status409Conflict)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);

        noteGroup.MapPost("/{noteId:guid}/close", async (
                Guid noteId,
                CloseClinicalNoteHttpRequest request,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                ClinicalNoteHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) => Results.Ok(await handler.CloseAsync(
                    auth,
                    noteId,
                    request.ExpectedConcurrencyStamp,
                    token)),
                ct))
            .WithName("CloseClinicalNote")
            .WithSummary("Close an own draft clinical note (immutable after closing)")
            .Produces<ClinicalNoteView>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status409Conflict)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);

        noteGroup.MapPost("/{noteId:guid}/addenda", async (
                Guid noteId,
                AddClinicalNoteAddendumHttpRequest request,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                ClinicalNoteHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) =>
                {
                    var created = await handler.AddAddendumAsync(auth, noteId, request.Reason, request.Content, token);
                    return Results.Created($"/v1/clinical-notes/{noteId:D}/addenda/{created.Id:D}", created);
                },
                ct))
            .WithName("AddClinicalNoteAddendum")
            .WithSummary("Add an addendum to an own closed clinical note")
            .Produces<ClinicalNoteAddendumView>(StatusCodes.Status201Created)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status409Conflict)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);
    }
}
