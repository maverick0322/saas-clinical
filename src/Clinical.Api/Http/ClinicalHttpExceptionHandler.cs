using Clinical.Application.Common;
using Clinical.Domain.Common;
using Microsoft.AspNetCore.Diagnostics;

namespace Clinical.Api.Http;

internal sealed class ClinicalHttpExceptionHandler(ILogger<ClinicalHttpExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (exception is OperationCanceledException && httpContext.RequestAborted.IsCancellationRequested)
        {
            return true;
        }

        if (exception is not ClinicalDomainException &&
            exception is not ClinicalApplicationException &&
            exception is not BadHttpRequestException)
        {
            logger.LogError(
                "Unhandled exception on HTTP {Method} {Path} (ExceptionType={ExceptionType}, TraceId={TraceId}).",
                httpContext.Request.Method,
                httpContext.Request.Path.Value,
                exception.GetType().Name,
                httpContext.TraceIdentifier);
        }

        var result = ClinicalHttpErrorMapper.ToProblemResult(exception, httpContext);
        await result.ExecuteAsync(httpContext);
        return true;
    }
}
