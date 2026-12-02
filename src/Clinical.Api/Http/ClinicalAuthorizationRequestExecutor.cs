using Clinical.Api.Auth;
using Clinical.Application.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Clinical.Api.Http;

internal sealed class ClinicalAuthorizationRequestExecutor(
    EffectiveAuthorizationResolver authorizationResolver,
    ILogger<ClinicalAuthorizationRequestExecutor> logger)
{
    public async Task<IResult> ExecuteAsync(
        HttpContext httpContext,
        Func<ClinicalAuthorizationContext, CancellationToken, Task<IResult>> action,
        CancellationToken cancellationToken)
    {
        var identity = httpContext.User.TryExtractAuthenticatedIdentity(httpContext);
        if (identity is null)
        {
            logger.LogWarning(
                "Rejected HTTP {Method} {Path} due to missing or invalid clinical JWT claims (TraceId={TraceId}).",
                httpContext.Request.Method,
                httpContext.Request.Path.Value,
                httpContext.TraceIdentifier);

            var problem = new ProblemDetails
            {
                Status = StatusCodes.Status401Unauthorized,
                Title = "Unauthorized",
                Detail = "Valid RS256 Bearer authentication with clinical tenant context is required.",
                Instance = httpContext.Request.Path
            };
            problem.Extensions["code"] = "CLINICAL_UNAUTHORIZED";
            problem.Extensions["traceId"] = httpContext.TraceIdentifier;
            return Results.Problem(problem);
        }

        var authContext = await authorizationResolver.ResolveAsync(identity, cancellationToken);
        return await action(authContext, cancellationToken);
    }
}
