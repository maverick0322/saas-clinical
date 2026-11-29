using Clinical.Application.Common;
using Clinical.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Clinical.Infrastructure.Persistence;

/// <summary>
/// Centralizes database transaction lifecycle, non-masking rollback/disposal, and ordered exception translation.
/// </summary>
internal static class ClinicalTransactionExecutor
{
    public static Task<T> ExecuteWriteTransactionAsync<T>(
        ClinicalDbContext dbContext,
        Guid tenantId,
        string operation,
        string concurrencyMessage,
        string unexpectedFailureMessage,
        ILogger logger,
        Func<CancellationToken, Task<T>> action,
        CancellationToken cancellationToken) =>
        ExecuteWriteTransactionAsync(
            ct => dbContext.Database.BeginTransactionAsync(ct),
            tenantId,
            operation,
            concurrencyMessage,
            unexpectedFailureMessage,
            logger,
            action,
            cancellationToken);

    internal static async Task<T> ExecuteWriteTransactionAsync<T>(
        Func<CancellationToken, Task<IDbContextTransaction>> beginTransaction,
        Guid tenantId,
        string operation,
        string concurrencyMessage,
        string unexpectedFailureMessage,
        ILogger logger,
        Func<CancellationToken, Task<T>> action,
        CancellationToken cancellationToken)
    {
        IDbContextTransaction? transaction = null;
        try
        {
            transaction = await beginTransaction(cancellationToken);
            var result = await action(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch (OperationCanceledException)
        {
            await SafeRollbackAsync(transaction, tenantId, operation, logger);
            throw;
        }
        catch (ClinicalDomainException)
        {
            await SafeRollbackAsync(transaction, tenantId, operation, logger);
            throw;
        }
        catch (ClinicalApplicationException)
        {
            await SafeRollbackAsync(transaction, tenantId, operation, logger);
            throw;
        }
        catch (DbUpdateConcurrencyException)
        {
            await SafeRollbackAsync(transaction, tenantId, operation, logger);
            logger.LogWarning(
                "Optimistic concurrency conflict during {Operation} for TenantId={TenantId}.",
                operation,
                tenantId);
            throw new ClinicalApplicationException(ClinicalErrorCode.ConcurrencyConflict, concurrencyMessage);
        }
        catch (DbUpdateException ex)
        {
            await SafeRollbackAsync(transaction, tenantId, operation, logger);
            throw ClinicalPersistenceExceptionTranslator.TranslateDbUpdateException(ex, tenantId, operation, logger);
        }
        catch (PostgresException ex)
        {
            await SafeRollbackAsync(transaction, tenantId, operation, logger);
            throw ClinicalPersistenceExceptionTranslator.TranslatePostgresException(ex, tenantId, operation, logger);
        }
        catch (NpgsqlException ex)
        {
            await SafeRollbackAsync(transaction, tenantId, operation, logger);
            throw ClinicalPersistenceExceptionTranslator.TranslateNpgsqlException(ex, tenantId, operation, logger);
        }
        catch (Exception ex)
        {
            await SafeRollbackAsync(transaction, tenantId, operation, logger);
            throw ClinicalPersistenceExceptionTranslator.TranslateUnexpectedException(ex, tenantId, operation, logger, unexpectedFailureMessage);
        }
        finally
        {
            await SafeDisposeTransactionAsync(transaction, tenantId, operation, logger);
        }
    }

    public static async Task<T> ExecuteOperationAsync<T>(
        Guid tenantId,
        string operation,
        string concurrencyMessage,
        string unexpectedFailureMessage,
        ILogger logger,
        Func<CancellationToken, Task<T>> action,
        CancellationToken cancellationToken)
    {
        try
        {
            return await action(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ClinicalDomainException)
        {
            throw;
        }
        catch (ClinicalApplicationException)
        {
            throw;
        }
        catch (DbUpdateConcurrencyException)
        {
            logger.LogWarning(
                "Optimistic concurrency conflict during {Operation} for TenantId={TenantId}.",
                operation,
                tenantId);
            throw new ClinicalApplicationException(ClinicalErrorCode.ConcurrencyConflict, concurrencyMessage);
        }
        catch (DbUpdateException ex)
        {
            throw ClinicalPersistenceExceptionTranslator.TranslateDbUpdateException(ex, tenantId, operation, logger);
        }
        catch (PostgresException ex)
        {
            throw ClinicalPersistenceExceptionTranslator.TranslatePostgresException(ex, tenantId, operation, logger);
        }
        catch (NpgsqlException ex)
        {
            throw ClinicalPersistenceExceptionTranslator.TranslateNpgsqlException(ex, tenantId, operation, logger);
        }
        catch (Exception ex)
        {
            throw ClinicalPersistenceExceptionTranslator.TranslateUnexpectedException(ex, tenantId, operation, logger, unexpectedFailureMessage);
        }
    }

    internal static async Task SafeRollbackAsync(
        IDbContextTransaction? transaction,
        Guid tenantId,
        string operation,
        ILogger logger)
    {
        if (transaction is null)
        {
            return;
        }

        try
        {
            await transaction.RollbackAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(
                "Failed to roll back transaction after {Operation} failure for TenantId={TenantId} (ExceptionType={ExceptionType}).",
                operation,
                tenantId,
                ex.GetType().Name);
        }
    }

    internal static async Task SafeDisposeTransactionAsync(
        IDbContextTransaction? transaction,
        Guid tenantId,
        string operation,
        ILogger logger)
    {
        if (transaction is null)
        {
            return;
        }

        try
        {
            await transaction.DisposeAsync();
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "Failed to dispose database transaction during {Operation} for TenantId={TenantId} (ExceptionType={ExceptionType}).",
                operation,
                tenantId,
                ex.GetType().Name);
        }
    }
}
