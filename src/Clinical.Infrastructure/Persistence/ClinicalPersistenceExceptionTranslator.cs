using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using Clinical.Application.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Clinical.Infrastructure.Persistence;

/// <summary>
/// Translates PostgreSQL and EF Core persistence exceptions into controlled <see cref="ClinicalApplicationException"/>
/// instances while logging only non-sensitive diagnostic metadata.
/// </summary>
internal static class ClinicalPersistenceExceptionTranslator
{
    public static ClinicalApplicationException TranslateDbUpdateException(
        DbUpdateException ex,
        Guid tenantId,
        string operation,
        ILogger logger)
    {
        if (ex.InnerException is PostgresException pgEx)
        {
            return TranslatePostgresException(pgEx, tenantId, operation, logger);
        }

        var innerType = ex.InnerException?.GetType().Name ?? "none";
        logger.LogError(
            "Database update failed during {Operation} for TenantId={TenantId} (ErrorCode={ErrorCode}, ExceptionType={ExceptionType}, InnerExceptionType={InnerExceptionType}).",
            operation,
            tenantId,
            ClinicalErrorCode.PersistenceFailure,
            ex.GetType().Name,
            innerType);

        return new ClinicalApplicationException(ClinicalErrorCode.PersistenceFailure, "Database operation failed.");
    }

    private static readonly IReadOnlyDictionary<string, (ClinicalErrorCode ErrorCode, string? StableCode, string Message, bool IsConstraintWarning)> PostgresSqlStateMappings =
        new Dictionary<string, (ClinicalErrorCode, string?, string, bool)>(StringComparer.Ordinal)
        {
            [PostgresErrorCodes.UniqueViolation] = (
                ClinicalErrorCode.ConcurrencyConflict,
                null,
                "A uniqueness or concurrent write conflict occurred.",
                true),
            [PostgresErrorCodes.ForeignKeyViolation] = (
                ClinicalErrorCode.BusinessRuleConflict,
                null,
                "Referenced parent clinical entity does not exist or cannot be removed.",
                true),
            [PostgresErrorCodes.CheckViolation] = (
                ClinicalErrorCode.ValidationFailed,
                null,
                "Persisted entity violated database integrity constraints.",
                true),
            [PostgresErrorCodes.InvalidAuthorizationSpecification] = (
                ClinicalErrorCode.PermissionDenied,
                "CLINICAL_POSTGRES_PERMISSION_DENIED",
                "PostgreSQL authorization failed for tenant database operation.",
                false),
            [PostgresErrorCodes.InvalidPassword] = (
                ClinicalErrorCode.PermissionDenied,
                "CLINICAL_POSTGRES_PERMISSION_DENIED",
                "PostgreSQL authorization failed for tenant database operation.",
                false),
            [PostgresErrorCodes.InsufficientPrivilege] = (
                ClinicalErrorCode.PermissionDenied,
                "CLINICAL_POSTGRES_PERMISSION_DENIED",
                "PostgreSQL authorization failed for tenant database operation.",
                false),
            [PostgresErrorCodes.DiskFull] = (
                ClinicalErrorCode.ResourceExhausted,
                "CLINICAL_POSTGRES_RESOURCE_EXHAUSTED",
                "PostgreSQL reported temporary resource exhaustion.",
                false),
            [PostgresErrorCodes.OutOfMemory] = (
                ClinicalErrorCode.ResourceExhausted,
                "CLINICAL_POSTGRES_RESOURCE_EXHAUSTED",
                "PostgreSQL reported temporary resource exhaustion.",
                false),
            [PostgresErrorCodes.TooManyConnections] = (
                ClinicalErrorCode.ResourceExhausted,
                "CLINICAL_POSTGRES_RESOURCE_EXHAUSTED",
                "PostgreSQL reported temporary resource exhaustion.",
                false),
            [PostgresErrorCodes.AdminShutdown] = (
                ClinicalErrorCode.TransientUnavailable,
                "CLINICAL_POSTGRES_UNAVAILABLE",
                "Tenant PostgreSQL instance is temporarily unavailable.",
                false),
            [PostgresErrorCodes.CrashShutdown] = (
                ClinicalErrorCode.TransientUnavailable,
                "CLINICAL_POSTGRES_UNAVAILABLE",
                "Tenant PostgreSQL instance is temporarily unavailable.",
                false),
            [PostgresErrorCodes.CannotConnectNow] = (
                ClinicalErrorCode.TransientUnavailable,
                "CLINICAL_POSTGRES_UNAVAILABLE",
                "Tenant PostgreSQL instance is temporarily unavailable.",
                false)
        };

    public static ClinicalApplicationException TranslatePostgresException(
        PostgresException pgEx,
        Guid tenantId,
        string operation,
        ILogger logger)
    {
        if (!PostgresSqlStateMappings.TryGetValue(pgEx.SqlState, out var mapping))
        {
            logger.LogError(
                "PostgreSQL failure during {Operation} for TenantId={TenantId} (ErrorCode={ErrorCode}, SqlState={SqlState}, ExceptionType={ExceptionType}).",
                operation,
                tenantId,
                ClinicalErrorCode.PersistenceFailure,
                pgEx.SqlState,
                pgEx.GetType().Name);
            return new ClinicalApplicationException(
                ClinicalErrorCode.PersistenceFailure,
                "Database operation failed.");
        }

        LogMappedPostgresOutcome(pgEx, tenantId, operation, mapping, logger);
        return new ClinicalApplicationException(mapping.ErrorCode, mapping.Message, mapping.StableCode);
    }

    private static void LogMappedPostgresOutcome(
        PostgresException pgEx,
        Guid tenantId,
        string operation,
        (ClinicalErrorCode ErrorCode, string? StableCode, string Message, bool IsConstraintWarning) mapping,
        ILogger logger)
    {
        if (mapping.IsConstraintWarning)
        {
            logger.LogWarning(
                "PostgreSQL constraint error during {Operation} for TenantId={TenantId} (SqlState={SqlState}, Constraint={Constraint}).",
                operation,
                tenantId,
                pgEx.SqlState,
                pgEx.ConstraintName ?? "unknown");
            return;
        }

        if (mapping.ErrorCode == ClinicalErrorCode.PermissionDenied)
        {
            logger.LogError(
                "PostgreSQL authorization failure during {Operation} for TenantId={TenantId} (SqlState={SqlState}).",
                operation,
                tenantId,
                pgEx.SqlState);
            return;
        }

        logger.LogWarning(
            "PostgreSQL transient or capacity failure during {Operation} for TenantId={TenantId} (ErrorCode={ErrorCode}, SqlState={SqlState}).",
            operation,
            tenantId,
            mapping.ErrorCode,
            pgEx.SqlState);
    }

    public static ClinicalApplicationException TranslateNpgsqlException(
        NpgsqlException ex,
        Guid tenantId,
        string operation,
        ILogger logger,
        ClinicalErrorCode errorCode = ClinicalErrorCode.PersistenceFailure,
        string message = "Database operation failed.",
        string? stableErrorCode = null)
    {
        if (HasTlsOrAuthenticationCause(ex))
        {
            logger.LogError(
                "PostgreSQL TLS certificate or hostname verification failed during {Operation} for TenantId={TenantId} (ExceptionType={ExceptionType}, InnerExceptionType={InnerExceptionType}).",
                operation,
                tenantId,
                ex.GetType().Name,
                ex.InnerException?.GetType().Name ?? "none");
            return new ClinicalApplicationException(
                ClinicalErrorCode.PreconditionFailed,
                "PostgreSQL TLS verification failed.",
                "CLINICAL_POSTGRES_TLS_FAILED");
        }

        if (ex.InnerException is TimeoutException)
        {
            logger.LogWarning(
                "PostgreSQL operation timed out during {Operation} for TenantId={TenantId}.",
                operation,
                tenantId);
            return new ClinicalApplicationException(
                ClinicalErrorCode.OperationTimeout,
                "Tenant PostgreSQL operation timed out.",
                "CLINICAL_POSTGRES_TIMEOUT");
        }

        if (ex.InnerException is SocketException)
        {
            logger.LogWarning(
                "PostgreSQL network connection unavailable during {Operation} for TenantId={TenantId}.",
                operation,
                tenantId);
            return new ClinicalApplicationException(
                ClinicalErrorCode.TransientUnavailable,
                "Tenant PostgreSQL endpoint is temporarily unreachable.",
                "CLINICAL_POSTGRES_UNAVAILABLE");
        }

        logger.LogError(
            "PostgreSQL provider failure during {Operation} for TenantId={TenantId} (ErrorCode={ErrorCode}, SqlState={SqlState}, ExceptionType={ExceptionType}).",
            operation,
            tenantId,
            errorCode,
            ex.SqlState ?? "none",
            ex.GetType().Name);

        return new ClinicalApplicationException(errorCode, message, stableErrorCode);
    }

    public static ClinicalApplicationException TranslateUnexpectedException(
        Exception ex,
        Guid tenantId,
        string operation,
        ILogger logger,
        string message)
    {
        var innerType = ex.InnerException?.GetType().Name ?? "none";
        logger.LogError(
            "Unexpected persistence failure during {Operation} for TenantId={TenantId} (ErrorCode={ErrorCode}, ExceptionType={ExceptionType}, InnerExceptionType={InnerExceptionType}).",
            operation,
            tenantId,
            ClinicalErrorCode.PersistenceFailure,
            ex.GetType().Name,
            innerType);

        return new ClinicalApplicationException(ClinicalErrorCode.PersistenceFailure, message);
    }

    internal static bool HasTlsOrAuthenticationCause(Exception? exception)
    {
        var current = exception;
        while (current is not null)
        {
            if (current is AuthenticationException or CryptographicException)
            {
                return true;
            }

            current = current.InnerException;
        }

        return false;
    }
}
