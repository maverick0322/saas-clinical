using Clinical.Application.Common;
using Clinical.Domain.Common;
using Microsoft.AspNetCore.Mvc;

namespace Clinical.Api.Http;

internal static class ClinicalHttpErrorMapper
{
    public static IResult ToProblemResult(Exception exception, HttpContext httpContext)
    {
        var (status, code, title, detail) = Classify(exception);
        var problem = new ProblemDetails
        {
            Status = status,
            Title = title,
            Detail = detail,
            Instance = httpContext.Request.Path
        };
        problem.Extensions["code"] = code;
        problem.Extensions["traceId"] = httpContext.TraceIdentifier;

        return Results.Problem(problem);
    }

    public static (int StatusCode, string Code, string Title, string Detail) Classify(Exception exception)
    {
        return exception switch
        {
            ClinicalDomainException domainEx when domainEx.Code is
                "PREPARATION_ALREADY_REVIEWED" or
                "ENCOUNTER_ALREADY_FINALIZED" or
                "CLINICAL_NOTE_ALREADY_CLOSED" => (
                StatusCodes.Status409Conflict,
                domainEx.Code,
                "Conflict",
                domainEx.Message),

            ClinicalDomainException domainEx => (
                StatusCodes.Status400BadRequest,
                domainEx.Code,
                "Validation failed",
                domainEx.Message),

            ClinicalApplicationException appEx => MapApplicationException(appEx),

            BadHttpRequestException => (
                StatusCodes.Status400BadRequest,
                "CLINICAL_INVALID_REQUEST_BODY",
                "Invalid request payload",
                "The request body is malformed or contains invalid field formats."),

            _ => (
                StatusCodes.Status500InternalServerError,
                "CLINICAL_INTERNAL_ERROR",
                "Internal server error",
                "An unexpected error occurred while processing the request.")
        };
    }

    private static (int StatusCode, string Code, string Title, string Detail) MapApplicationException(
        ClinicalApplicationException ex)
    {
        var code = ex.StableErrorCode ?? ex.ErrorCode.ToString().ToUpperInvariant();
        return ex.ErrorCode switch
        {
            ClinicalErrorCode.ValidationFailed => (StatusCodes.Status400BadRequest, code, "Validation failed", ex.Message),
            ClinicalErrorCode.PermissionDenied => (StatusCodes.Status403Forbidden, code, "Forbidden", ex.Message),
            ClinicalErrorCode.NotFound => (StatusCodes.Status404NotFound, code, "Resource not found", ex.Message),
            ClinicalErrorCode.ConcurrencyConflict or ClinicalErrorCode.BusinessRuleConflict => (
                StatusCodes.Status409Conflict,
                code,
                "Conflict",
                ex.Message),
            ClinicalErrorCode.PreconditionFailed => (
                StatusCodes.Status409Conflict,
                code,
                "Precondition failed",
                ex.Message),
            ClinicalErrorCode.ResourceExhausted => (
                StatusCodes.Status429TooManyRequests,
                code,
                "Too many requests",
                ex.Message),
            _ => (
                StatusCodes.Status503ServiceUnavailable,
                code,
                "Service unavailable",
                ex.Message)
        };
    }
}
