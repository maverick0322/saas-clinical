using Clinical.Application.Common;
using Clinical.Infrastructure.Multitenancy;
using Clinical.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Clinical.Infrastructure.Persistence;

internal sealed class TenantDatabaseSession(
    Guid tenantId,
    NpgsqlConnection connection,
    ClinicalDbContext dbContext,
    TenantKeyScope keyScope) : IAsyncDisposable
{
    public Guid TenantId { get; } = tenantId;
    public NpgsqlConnection Connection { get; } = connection;
    public ClinicalDbContext DbContext { get; } = dbContext;
    public TenantKeyScope KeyScope { get; } = keyScope;

    public async ValueTask DisposeAsync()
    {
        KeyScope.Dispose();
        await DbContext.DisposeAsync();
        await Connection.DisposeAsync();
    }
}

internal sealed class TenantKeyScope(ITenantKeyResolver keyResolver, Guid tenantId) : IDisposable
{
    private readonly Dictionary<uint, TenantKeyMaterial> _keys = new();

    public TenantKeyMaterial GetWriteKey() => GetKey(FileSystemTenantKeyResolver.CurrentWriteKeyVersion);

    public TenantKeyMaterial GetKey(uint keyVersion)
    {
        if (!_keys.TryGetValue(keyVersion, out var key))
        {
            key = keyResolver.ResolveKey(tenantId, keyVersion);
            _keys[keyVersion] = key;
        }

        return key;
    }

    public void Dispose()
    {
        foreach (var key in _keys.Values)
        {
            key.Dispose();
        }

        _keys.Clear();
    }
}

internal sealed class TenantDatabaseSessionFactory(
    ITenantConnectionResolver connectionResolver,
    ITenantKeyResolver keyResolver,
    ILogger<TenantDatabaseSessionFactory> logger)
{
    public TenantKeyScope CreateKeyScope(Guid tenantId) => new(keyResolver, tenantId);

    public async Task<TenantDatabaseSession> OpenVerifiedSessionAsync(
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        var resolvedConnection = connectionResolver.ResolveConnection(tenantId);
        var keyScope = new TenantKeyScope(keyResolver, tenantId);
        NpgsqlConnection? connection = null;

        try
        {
            var writeKey = keyScope.GetWriteKey();
            var writeKeyFingerprint = ClinicalEncryptionKeyFingerprint.Compute(
                tenantId,
                writeKey.KeyVersion,
                writeKey.KeyBytes);

            connection = new NpgsqlConnection(resolvedConnection.ConnectionString);
            await OpenConnectionAsync(connection, tenantId, cancellationToken);
            await VerifyTenantMetadataAsync(
                connection,
                tenantId,
                resolvedConnection,
                writeKey.KeyVersion,
                writeKeyFingerprint,
                cancellationToken);

            var dbContext = CreateDbContext(connection);
            return new TenantDatabaseSession(tenantId, connection, dbContext, keyScope);
        }
        catch
        {
            keyScope.Dispose();
            await SafeDisposeConnectionAsync(connection, tenantId);
            throw;
        }
    }

    internal static ClinicalDbContext CreateDbContext(NpgsqlConnection connection)
    {
        var optionsBuilder = new DbContextOptionsBuilder<ClinicalDbContext>();
        optionsBuilder.UseNpgsql(
            connection,
            npgsqlOptions => npgsqlOptions.MigrationsHistoryTable(
                ClinicalDbContext.MigrationsHistoryTableName,
                ClinicalDbContext.SchemaName));

        return new ClinicalDbContext(optionsBuilder.Options);
    }

    private async Task OpenConnectionAsync(
        NpgsqlConnection connection,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        try
        {
            await connection.OpenAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (PostgresException ex)
        {
            throw ClinicalPersistenceExceptionTranslator.TranslatePostgresException(
                ex,
                tenantId,
                "open tenant database connection",
                logger);
        }
        catch (NpgsqlException ex)
        {
            throw ClinicalPersistenceExceptionTranslator.TranslateNpgsqlException(
                ex,
                tenantId,
                "open tenant database connection",
                logger,
                ClinicalErrorCode.TenantConnectionUnavailable,
                "Unable to open tenant database connection.");
        }
    }

    private async Task SafeDisposeConnectionAsync(NpgsqlConnection? connection, Guid tenantId)
    {
        if (connection is null)
        {
            return;
        }

        try
        {
            await connection.DisposeAsync();
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "Failed to dispose tenant database connection cleanly for TenantId={TenantId} (ExceptionType={ExceptionType}).",
                tenantId,
                ex.GetType().Name);
        }
    }

    private async Task VerifyTenantMetadataAsync(
        NpgsqlConnection connection,
        Guid expectedTenantId,
        ResolvedTenantConnection resolvedConnection,
        uint expectedKeyVersion,
        byte[] loadedKeyFingerprint,
        CancellationToken cancellationToken)
    {
        const string sql = $"""
            SELECT
                tenant_id,
                infrastructure_resource_ref,
                initial_provisioning_operation_id,
                initial_provisioning_request_id,
                encryption_key_version,
                encryption_key_fingerprint
            FROM {ClinicalDbContext.SchemaName}.tenant_metadata
            WHERE singleton_id = 1;
            """;

        try
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);

            if (!await reader.ReadAsync(cancellationToken))
            {
                logger.LogWarning("Tenant metadata marker is absent for TenantId={TenantId}.", expectedTenantId);
                throw new ClinicalApplicationException(
                    ClinicalErrorCode.TenantDatabaseNotInitialized,
                    "Tenant database identity metadata is not initialized.");
            }

            ValidateMetadataReader(
                reader,
                expectedTenantId,
                resolvedConnection,
                expectedKeyVersion,
                loadedKeyFingerprint);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ClinicalApplicationException)
        {
            throw;
        }
        catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.UndefinedColumn)
        {
            logger.LogWarning(
                "Tenant database metadata schema is incomplete or uninitialized for TenantId={TenantId} (SqlState={SqlState}).",
                expectedTenantId,
                ex.SqlState);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantDatabaseNotInitialized,
                "Tenant database schema or identity metadata is not initialized.");
        }
        catch (NpgsqlException ex)
        {
            throw ClinicalPersistenceExceptionTranslator.TranslateNpgsqlException(
                ex,
                expectedTenantId,
                "verify tenant database metadata",
                logger,
                ClinicalErrorCode.TenantConnectionUnavailable,
                "Unable to verify tenant database identity.");
        }
    }

    private void ValidateMetadataReader(
        NpgsqlDataReader reader,
        Guid expectedTenantId,
        ResolvedTenantConnection resolvedConnection,
        uint expectedKeyVersion,
        byte[] loadedKeyFingerprint)
    {
        ValidateTenantIdentityColumn(reader, expectedTenantId);

        if (HasMissingBindingColumns(reader))
        {
            logger.LogWarning("Tenant metadata binding evidence is incomplete for TenantId={TenantId}.", expectedTenantId);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantDatabaseNotInitialized,
                "Tenant database binding evidence is incomplete.",
                "CLINICAL_TENANT_METADATA_INCOMPLETE");
        }

        ValidateBindingEvidence(
            reader.GetString(1),
            reader.GetInt64(4),
            (byte[])reader.GetValue(5),
            expectedTenantId,
            resolvedConnection,
            expectedKeyVersion,
            loadedKeyFingerprint);
    }

    private void ValidateTenantIdentityColumn(NpgsqlDataReader reader, Guid expectedTenantId)
    {
        var actualTenantId = reader.IsDBNull(0) ? Guid.Empty : reader.GetGuid(0);
        if (actualTenantId == Guid.Empty)
        {
            logger.LogWarning("Tenant metadata marker is malformed for TenantId={TenantId}.", expectedTenantId);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantDatabaseNotInitialized,
                "Tenant database identity metadata is invalid.");
        }

        if (actualTenantId != expectedTenantId)
        {
            logger.LogError(
                "Tenant identity mismatch detected: ExpectedTenantId={ExpectedTenantId}, ActualTenantId={ActualTenantId}.",
                expectedTenantId,
                actualTenantId);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantIdentityMismatch,
                "Target database tenant identity does not match the requested tenant.");
        }
    }

    private static bool HasMissingBindingColumns(NpgsqlDataReader reader) =>
        reader.IsDBNull(1) || reader.IsDBNull(2) || reader.IsDBNull(3) || reader.IsDBNull(4) || reader.IsDBNull(5);

    private void ValidateBindingEvidence(
        string infraRef,
        long keyVersionLong,
        byte[] storedFingerprint,
        Guid expectedTenantId,
        ResolvedTenantConnection resolvedConnection,
        uint expectedKeyVersion,
        byte[] loadedKeyFingerprint)
    {
        if (resolvedConnection.UsedLegacyCa
            && !string.Equals(infraRef, resolvedConnection.ExpectedLegacyInfrastructureRef, StringComparison.Ordinal))
        {
            logger.LogError(
                "Legacy PostgreSQL CA exception mismatched bound infrastructure reference for TenantId={TenantId}.",
                expectedTenantId);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantIdentityMismatch,
                "Legacy PostgreSQL CA binding does not match tenant database infrastructure evidence.",
                "CLINICAL_LEGACY_TLS_INFRA_MISMATCH");
        }

        if (keyVersionLong != expectedKeyVersion
            || !ClinicalEncryptionKeyFingerprint.AreEqual(storedFingerprint, loadedKeyFingerprint))
        {
            logger.LogError(
                "Tenant AES key binding mismatch for TenantId={TenantId} (ExpectedKeyVersion={ExpectedKeyVersion}, ActualKeyVersion={ActualKeyVersion}).",
                expectedTenantId,
                expectedKeyVersion,
                keyVersionLong);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.CryptographicIntegrityFailure,
                "Loaded tenant AES encryption key does not match database key binding.",
                "CLINICAL_KEY_FINGERPRINT_MISMATCH");
        }
    }
}
