using System.Collections.Concurrent;
using System.Data;
using Clinical.Application.Common;
using Clinical.Domain.Common;
using Clinical.Infrastructure.Multitenancy;
using Clinical.Infrastructure.Persistence;
using Clinical.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using Xunit;

namespace Clinical.UnitTests;

public sealed class QualityAndErrorHandlingTests
{
    private static readonly Guid TenantA = Guid.Parse("10000000-0000-7000-8000-000000000001");

    [Fact]
    public void TranslateDbUpdateException_MapsExpectedConflictsToWarning_AndUnexpectedFailuresToSafeErrorLog()
    {
        var logger = new RecordingLogger();
        const string sensitiveToken = "SYNTH_CLINICAL_ALLERGY_PENICILLINA_999";
        const string sensitiveDsn = "Host=pg-prod;Password=SynthSecretPass_999";

        // UniqueViolation (23505) -> ConcurrencyConflict + Warning + zero Exception object passed
        var uniqueEx = new DbUpdateException(
            $"Failed updating row for {sensitiveToken}",
            new PostgresException($"duplicate key {sensitiveToken}", "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation, constraintName: "ux_patients_patient_code"));
        var translatedUnique = ClinicalPersistenceExceptionTranslator.TranslateDbUpdateException(uniqueEx, TenantA, "test unique", logger);
        Assert.Equal(ClinicalErrorCode.ConcurrencyConflict, translatedUnique.ErrorCode);
        Assert.Null(translatedUnique.InnerException);

        // ForeignKeyViolation (23503) -> BusinessRuleConflict + Warning
        var fkEx = new DbUpdateException(
            "FK violation",
            new PostgresException("fk details", "ERROR", "ERROR", PostgresErrorCodes.ForeignKeyViolation, constraintName: "fk_allergies_record"));
        var translatedFk = ClinicalPersistenceExceptionTranslator.TranslateDbUpdateException(fkEx, TenantA, "test fk", logger);
        Assert.Equal(ClinicalErrorCode.BusinessRuleConflict, translatedFk.ErrorCode);

        // CheckViolation (23514) -> ValidationFailed + Warning
        var checkEx = new DbUpdateException(
            "Check violation",
            new PostgresException("check details", "ERROR", "ERROR", PostgresErrorCodes.CheckViolation, constraintName: "ck_valid"));
        var translatedCheck = ClinicalPersistenceExceptionTranslator.TranslateDbUpdateException(checkEx, TenantA, "test check", logger);
        Assert.Equal(ClinicalErrorCode.ValidationFailed, translatedCheck.ErrorCode);

        // Unexpected PostgresException (XX000) -> PersistenceFailure + Error
        var pgInternalEx = new DbUpdateException(
            $"Internal error {sensitiveDsn}",
            new PostgresException($"Crash {sensitiveToken} with {sensitiveDsn}", "ERROR", "ERROR", PostgresErrorCodes.InternalError));
        var translatedInternal = ClinicalPersistenceExceptionTranslator.TranslateDbUpdateException(pgInternalEx, TenantA, "test internal", logger);
        Assert.Equal(ClinicalErrorCode.PersistenceFailure, translatedInternal.ErrorCode);
        Assert.Null(translatedInternal.InnerException);
        Assert.DoesNotContain(sensitiveToken, translatedInternal.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(sensitiveDsn, translatedInternal.ToString(), StringComparison.Ordinal);

        // Unexpected non-Postgres DbUpdateException -> PersistenceFailure + Error
        var nonPgEx = new DbUpdateException(
            $"Outer wrapper {sensitiveDsn}",
            new InvalidOperationException($"Inner cause {sensitiveToken}"));
        var translatedNonPg = ClinicalPersistenceExceptionTranslator.TranslateDbUpdateException(nonPgEx, TenantA, "test non-pg", logger);
        Assert.Equal(ClinicalErrorCode.PersistenceFailure, translatedNonPg.ErrorCode);
        Assert.Null(translatedNonPg.InnerException);
        Assert.DoesNotContain(sensitiveToken, translatedNonPg.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(sensitiveDsn, translatedNonPg.ToString(), StringComparison.Ordinal);

        var entries = logger.Entries.ToArray();
        Assert.Equal(5, entries.Length);
        Assert.Equal(3, entries.Count(e => e.Level == LogLevel.Warning));
        Assert.Equal(2, entries.Count(e => e.Level == LogLevel.Error));
        Assert.DoesNotContain(entries, e => e.Level == LogLevel.Critical);
        Assert.All(entries, e => Assert.Null(e.Exception));
        Assert.All(entries, e => Assert.DoesNotContain(sensitiveToken, e.Message, StringComparison.Ordinal));
        Assert.All(entries, e => Assert.DoesNotContain(sensitiveDsn, e.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void FileSystemResolvers_OnIoFailure_LogErrorSafelyWithoutExposingFilePathsOrInnerException()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"clinical-io-fail-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            // Creating directories where files are expected causes IOException/UnauthorizedAccessException in File.ReadAllText
            var connCollisionDir = Path.Combine(tempDir, $"{TenantA:D}.connection");
            var keyCollisionDir = Path.Combine(tempDir, $"{TenantA:D}.v1.key");
            Directory.CreateDirectory(connCollisionDir);
            Directory.CreateDirectory(keyCollisionDir);

            // Force File.Exists to false if directory? Wait: File.Exists returns false for a directory!
            // To trigger a real IOException on an existing file, hold an exclusive FileShare.None lock on it.
            Directory.Delete(connCollisionDir);
            Directory.Delete(keyCollisionDir);

            using var connLock = new FileStream(connCollisionDir, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            using var keyLock = new FileStream(keyCollisionDir, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);

            var connLogger = new RecordingLogger<FileSystemTenantConnectionResolver>();
            var keyLogger = new RecordingLogger<FileSystemTenantKeyResolver>();

            var connResolver = new FileSystemTenantConnectionResolver(
                Options.Create(new TenantDatabasesOptions { SecretsDirectory = tempDir }),
                connLogger);
            var keyResolver = new FileSystemTenantKeyResolver(
                Options.Create(new TenantEncryptionOptions { KeysDirectory = tempDir }),
                keyLogger);

            var connEx = Assert.Throws<ClinicalApplicationException>(() => connResolver.ResolveConnectionString(TenantA));
            Assert.Equal(ClinicalErrorCode.TenantConnectionUnavailable, connEx.ErrorCode);
            Assert.Null(connEx.InnerException);
            Assert.DoesNotContain(tempDir, connEx.ToString(), StringComparison.OrdinalIgnoreCase);

            var keyEx = Assert.Throws<ClinicalApplicationException>(() => keyResolver.ResolveKey(TenantA, 1));
            Assert.Equal(ClinicalErrorCode.EncryptionKeyUnavailable, keyEx.ErrorCode);
            Assert.Null(keyEx.InnerException);
            Assert.DoesNotContain(tempDir, keyEx.ToString(), StringComparison.OrdinalIgnoreCase);

            var connLog = Assert.Single(connLogger.Entries);
            Assert.Equal(LogLevel.Error, connLog.Level);
            Assert.Null(connLog.Exception);
            Assert.DoesNotContain(tempDir, connLog.Message, StringComparison.OrdinalIgnoreCase);

            var keyLog = Assert.Single(keyLogger.Entries);
            Assert.Equal(LogLevel.Error, keyLog.Level);
            Assert.Null(keyLog.Exception);
            Assert.DoesNotContain(tempDir, keyLog.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteWriteTransactionAsync_RollbackFailureDoesNotMaskOriginalException_AndPreservesCancellation()
    {
        const string sensitiveRollbackDetail = "SYNTH_ROLLBACK_SECRET_DSN_001";
        const string sensitiveActionSecret = "SYNTH_ACTION_SECRET_CURP_002";

        // 1. Domain exception preserved when RollbackAsync itself fails; rollback runs with CancellationToken.None
        var domainLogger = new RecordingLogger();
        var failingRollbackTx = new StubDbContextTransaction(throwOnRollback: new IOException(sensitiveRollbackDetail));

        var domainEx = await Assert.ThrowsAsync<ClinicalDomainException>(() =>
            ClinicalTransactionExecutor.ExecuteWriteTransactionAsync<int>(
                _ => Task.FromResult<IDbContextTransaction>(failingRollbackTx),
                TenantA,
                "unit domain failure",
                "concurrency",
                "unexpected",
                domainLogger,
                _ => throw new ClinicalDomainException("TEST_DOMAIN", "Domain rule violated."),
                TestContext.Current.CancellationToken));

        Assert.Equal("TEST_DOMAIN", domainEx.Code);
        Assert.Equal(1, failingRollbackTx.RollbackCount);
        Assert.Equal(CancellationToken.None, failingRollbackTx.LastRollbackToken);
        var domainLog = Assert.Single(domainLogger.Entries);
        Assert.Equal(LogLevel.Error, domainLog.Level);
        Assert.Null(domainLog.Exception);
        Assert.DoesNotContain(sensitiveRollbackDetail, domainLog.Message, StringComparison.Ordinal);

        // 2. Cancellation propagates cleanly without Error logging and still rolls back with CancellationToken.None
        var cancelLogger = new RecordingLogger();
        var cancelTx = new StubDbContextTransaction();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ClinicalTransactionExecutor.ExecuteWriteTransactionAsync<int>(
                _ => Task.FromResult<IDbContextTransaction>(cancelTx),
                TenantA,
                "unit cancel",
                "concurrency",
                "unexpected",
                cancelLogger,
                ct =>
                {
                    ct.ThrowIfCancellationRequested();
                    return Task.FromResult(1);
                },
                cts.Token));

        Assert.Equal(1, cancelTx.RollbackCount);
        Assert.Equal(CancellationToken.None, cancelTx.LastRollbackToken);
        Assert.Empty(cancelLogger.Entries);

        // 3. Unexpected nested exception logs safely without Exception object or sensitive message
        var unexpectedLogger = new RecordingLogger();
        var unexpectedTx = new StubDbContextTransaction(throwOnDispose: new ObjectDisposedException(sensitiveRollbackDetail));

        var appEx = await Assert.ThrowsAsync<ClinicalApplicationException>(() =>
            ClinicalTransactionExecutor.ExecuteWriteTransactionAsync<int>(
                _ => Task.FromResult<IDbContextTransaction>(unexpectedTx),
                TenantA,
                "unit unexpected",
                "concurrency",
                "Controlled persistence error.",
                unexpectedLogger,
                _ => throw new InvalidOperationException(
                    $"Outer {sensitiveActionSecret}",
                    new NpgsqlException($"Inner {sensitiveRollbackDetail}")),
                TestContext.Current.CancellationToken));

        Assert.Equal(ClinicalErrorCode.PersistenceFailure, appEx.ErrorCode);
        Assert.Null(appEx.InnerException);
        Assert.DoesNotContain(sensitiveActionSecret, appEx.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(sensitiveRollbackDetail, appEx.ToString(), StringComparison.Ordinal);
        Assert.Contains(unexpectedLogger.Entries, e => e.Level == LogLevel.Error);
        Assert.All(unexpectedLogger.Entries, e => Assert.Null(e.Exception));
        Assert.All(unexpectedLogger.Entries, e => Assert.DoesNotContain(sensitiveActionSecret, e.Message, StringComparison.Ordinal));
        Assert.All(unexpectedLogger.Entries, e => Assert.DoesNotContain(sensitiveRollbackDetail, e.Message, StringComparison.Ordinal));
    }

    private sealed record RecordedLogEntry(LogLevel Level, string Message, Exception? Exception);

    private class RecordingLogger : ILogger
    {
        public ConcurrentQueue<RecordedLogEntry> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Enqueue(new RecordedLogEntry(logLevel, formatter(state, exception), exception));
        }
    }

    private sealed class RecordingLogger<T> : RecordingLogger, ILogger<T>;

    private sealed class StubDbContextTransaction(
        Exception? throwOnRollback = null,
        Exception? throwOnDispose = null) : IDbContextTransaction
    {
        public Guid TransactionId { get; } = Guid.NewGuid();
        public int RollbackCount { get; private set; }
        public CancellationToken LastRollbackToken { get; private set; }

        public void Commit()
        {
        }

        public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public void Rollback() => RollbackAsync(CancellationToken.None).GetAwaiter().GetResult();

        public Task RollbackAsync(CancellationToken cancellationToken = default)
        {
            RollbackCount++;
            LastRollbackToken = cancellationToken;
            if (throwOnRollback is not null)
            {
                return Task.FromException(throwOnRollback);
            }

            return Task.CompletedTask;
        }

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync()
        {
            if (throwOnDispose is not null)
            {
                return ValueTask.FromException(throwOnDispose);
            }

            return ValueTask.CompletedTask;
        }
    }
}
