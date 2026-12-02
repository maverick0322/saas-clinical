using Clinical.Api.Http;
using Clinical.Application.Features.Indications;
using Clinical.Domain.Indications;
using Microsoft.AspNetCore.Mvc;

namespace Clinical.Api.Endpoints;

public sealed record CreateClinicalIndicationHttpRequest(
    IndicationCategory Category,
    string Description);

internal static class IndicationEndpoints
{
    public static void MapIndicationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/v1/encounters/{encounterId:guid}/indications")
            .WithTags("Indications")
            .RequireAuthorization();

        group.MapPost("/", async (
                Guid encounterId,
                CreateClinicalIndicationHttpRequest request,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                ClinicalIndicationHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) =>
                {
                    var created = await handler.CreateAsync(
                        auth,
                        encounterId,
                        request.Category,
                        request.Description,
                        token);
                    return Results.Created($"/v1/encounters/{encounterId:D}/indications/{created.Id:D}", created);
                },
                ct))
            .WithName("CreateClinicalIndication")
            .WithSummary("Record a clinical indication for an own encounter")
            .Produces<ClinicalIndicationView>(StatusCodes.Status201Created)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/", async (
                Guid encounterId,
                HttpContext httpContext,
                ClinicalAuthorizationRequestExecutor executor,
                ClinicalIndicationHandler handler,
                CancellationToken ct) =>
            await executor.ExecuteAsync(
                httpContext,
                async (auth, token) => Results.Ok(await handler.ListByEncounterAsync(auth, encounterId, token)),
                ct))
            .WithName("ListClinicalIndications")
            .WithSummary("List clinical indications for an authorized encounter")
            .Produces<IReadOnlyList<ClinicalIndicationView>>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status401Unauthorized)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);
    }
}
