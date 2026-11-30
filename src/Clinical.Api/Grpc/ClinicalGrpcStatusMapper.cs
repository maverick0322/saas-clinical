using Clinical.Application.Common;
using Grpc.Core;

namespace Clinical.Api.Grpc;

/// <summary>
/// Translates controlled Clinical errors and cancellations into Platform-compatible gRPC status codes
/// without exposing raw exceptions, connection strings, cryptographic keys, or clinical data.
/// </summary>
internal static class ClinicalGrpcStatusMapper
{
    private static readonly IReadOnlyDictionary<ClinicalErrorCode, (StatusCode StatusCode, string FallbackStableCode)> ErrorMappings =
        new Dictionary<ClinicalErrorCode, (StatusCode, string)>
        {
            [ClinicalErrorCode.ValidationFailed] = (StatusCode.InvalidArgument, "CLINICAL_INVALID_ARGUMENT"),
            [ClinicalErrorCode.PreparationContention] = (StatusCode.Aborted, "CLINICAL_PREPARATION_BUSY"),
            [ClinicalErrorCode.ResourceExhausted] = (StatusCode.ResourceExhausted, "CLINICAL_POSTGRES_RESOURCE_EXHAUSTED"),
            [ClinicalErrorCode.OperationTimeout] = (StatusCode.DeadlineExceeded, "CLINICAL_TIMEOUT_EXCEEDED"),
            [ClinicalErrorCode.TransientUnavailable] = (StatusCode.Unavailable, "CLINICAL_TRANSIENT_UNAVAILABLE"),
            [ClinicalErrorCode.PermissionDenied] = (StatusCode.PermissionDenied, "CLINICAL_PERMISSION_DENIED"),
            [ClinicalErrorCode.PreconditionFailed] = (StatusCode.FailedPrecondition, "CLINICAL_FAILED_PRECONDITION"),
            [ClinicalErrorCode.TenantIdentityMismatch] = (StatusCode.FailedPrecondition, "CLINICAL_TENANT_IDENTITY_MISMATCH"),
            [ClinicalErrorCode.CryptographicIntegrityFailure] = (StatusCode.FailedPrecondition, "CLINICAL_CRYPTOGRAPHIC_INTEGRITY_FAILURE"),
            [ClinicalErrorCode.TenantDatabaseNotInitialized] = (StatusCode.FailedPrecondition, "CLINICAL_TENANT_DATABASE_NOT_INITIALIZED"),
            [ClinicalErrorCode.BusinessRuleConflict] = (StatusCode.FailedPrecondition, "CLINICAL_BUSINESS_RULE_CONFLICT"),
            [ClinicalErrorCode.ConcurrencyConflict] = (StatusCode.FailedPrecondition, "CLINICAL_CONCURRENCY_CONFLICT"),
            [ClinicalErrorCode.NotFound] = (StatusCode.FailedPrecondition, "CLINICAL_NOT_FOUND"),
            [ClinicalErrorCode.PersistenceFailure] = (StatusCode.Internal, "CLINICAL_PERSISTENCE_FAILURE")
        };

    public static RpcException ToRpcException(
        Exception exception,
        ILogger logger,
        CancellationToken callCancellationToken)
    {
        if (exception is RpcException rpcEx)
        {
            return rpcEx;
        }

        if (exception is OperationCanceledException)
        {
            var code = callCancellationToken.IsCancellationRequested
                ? StatusCode.Cancelled
                : StatusCode.DeadlineExceeded;
            var stable = code == StatusCode.Cancelled ? "CLINICAL_CALL_CANCELLED" : "CLINICAL_TIMEOUT_EXCEEDED";
            return new RpcException(new Status(code, $"[{stable}] Tenant preparation request did not complete before cancellation or deadline."));
        }

        if (exception is ClinicalApplicationException appEx)
        {
            var (statusCode, fallbackStableCode) = ResolveMappedStatus(appEx);
            var stableCode = string.IsNullOrWhiteSpace(appEx.StableErrorCode) ? fallbackStableCode : appEx.StableErrorCode;
            return new RpcException(new Status(statusCode, $"[{stableCode}] {appEx.Message}"));
        }

        logger.LogError(
            "Unexpected unhandled error at Clinical gRPC boundary (ExceptionType={ExceptionType}, InnerExceptionType={InnerExceptionType}).",
            exception.GetType().Name,
            exception.InnerException?.GetType().Name ?? "none");

        return new RpcException(new Status(
            StatusCode.Internal,
            "[CLINICAL_INTERNAL_ERROR] Unexpected internal error during clinical tenant preparation."));
    }

    private static (StatusCode Code, string FallbackStableCode) ResolveMappedStatus(ClinicalApplicationException ex)
    {
        if (ex.ErrorCode == ClinicalErrorCode.TenantConnectionUnavailable)
        {
            return string.Equals(ex.StableErrorCode, "CLINICAL_CONNECTION_FILE_NOT_PROJECTED", StringComparison.Ordinal)
                ? (StatusCode.Unavailable, "CLINICAL_CONNECTION_FILE_NOT_PROJECTED")
                : (StatusCode.FailedPrecondition, "CLINICAL_CONNECTION_UNAVAILABLE");
        }

        if (ex.ErrorCode == ClinicalErrorCode.EncryptionKeyUnavailable)
        {
            return string.Equals(ex.StableErrorCode, "CLINICAL_KEY_FILE_NOT_PROJECTED", StringComparison.Ordinal)
                ? (StatusCode.Unavailable, "CLINICAL_KEY_FILE_NOT_PROJECTED")
                : (StatusCode.FailedPrecondition, "CLINICAL_KEY_UNAVAILABLE");
        }

        return ErrorMappings.TryGetValue(ex.ErrorCode, out var mapped)
            ? mapped
            : (StatusCode.Internal, "CLINICAL_PERSISTENCE_FAILURE");
    }
}
