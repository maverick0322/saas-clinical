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

    public static ClinicalApplicationException TranslatePostgresException(
        PostgresException pgEx,
        Guid tenantId,
        string operation,
        ILogger logger)
    {
        switch (pgEx.SqlState)
        {
            case PostgresErrorCodes.UniqueViolation:
                logger.LogWarning(
                    "PostgreSQL uniqueness conflict during {Operation} for TenantId={TenantId} (SqlState={SqlState}, Constraint={Constraint}).",
                    operation,
                    tenantId,
                    pgEx.SqlState,
                    pgEx.ConstraintName ?? "unknown");
                return new ClinicalApplicationException(
                    ClinicalErrorCode.ConcurrencyConflict,
                    "A uniqueness or concurrent write conflict occurred.");

            case PostgresErrorCodes.ForeignKeyViolation:
                logger.LogWarning(
                    "PostgreSQL foreign key conflict during {Operation} for TenantId={TenantId} (SqlState={SqlState}, Constraint={Constraint}).",
                    operation,
                    tenantId,
                    pgEx.SqlState,
                    pgEx.ConstraintName ?? "unknown");
                return new ClinicalApplicationException(
                    ClinicalErrorCode.BusinessRuleConflict,
                    "Referenced parent clinical entity does not exist or cannot be removed.");

            case PostgresErrorCodes.CheckViolation:
                logger.LogWarning(
                    "PostgreSQL check constraint violation during {Operation} for TenantId={TenantId} (SqlState={SqlState}, Constraint={Constraint}).",
                    operation,
                    tenantId,
                    pgEx.SqlState,
                    pgEx.ConstraintName ?? "unknown");
                return new ClinicalApplicationException(
                    ClinicalErrorCode.ValidationFailed,
                    "Persisted entity violated database integrity constraints.");

            default:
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
    }

    public static ClinicalApplicationException TranslateNpgsqlException(
        NpgsqlException ex,
        Guid tenantId,
        string operation,
        ILogger logger,
        ClinicalErrorCode errorCode = ClinicalErrorCode.PersistenceFailure,
        string message = "Database operation failed.")
    {
        logger.LogError(
            "PostgreSQL provider failure during {Operation} for TenantId={TenantId} (ErrorCode={ErrorCode}, SqlState={SqlState}, ExceptionType={ExceptionType}).",
            operation,
            tenantId,
            errorCode,
            ex.SqlState ?? "none",
            ex.GetType().Name);

        return new ClinicalApplicationException(errorCode, message);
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
}
