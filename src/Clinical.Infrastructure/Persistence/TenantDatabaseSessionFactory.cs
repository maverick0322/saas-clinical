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
    ClinicalDbContext dbContext) : IAsyncDisposable
{
    public Guid TenantId { get; } = tenantId;
    public NpgsqlConnection Connection { get; } = connection;
    public ClinicalDbContext DbContext { get; } = dbContext;

    public async ValueTask DisposeAsync()
    {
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
        var connectionString = connectionResolver.ResolveConnectionString(tenantId);
        var connection = new NpgsqlConnection(connectionString);

        try
        {
            await OpenConnectionAsync(connection, tenantId, cancellationToken);
            await VerifyTenantMetadataAsync(connection, tenantId, cancellationToken);

            var optionsBuilder = new DbContextOptionsBuilder<ClinicalDbContext>();
            optionsBuilder.UseNpgsql(
                connection,
                npgsqlOptions => npgsqlOptions.MigrationsHistoryTable(
                    ClinicalDbContext.MigrationsHistoryTableName,
                    ClinicalDbContext.SchemaName));

            var dbContext = new ClinicalDbContext(optionsBuilder.Options);
            return new TenantDatabaseSession(tenantId, connection, dbContext);
        }
        catch
        {
            await SafeDisposeConnectionAsync(connection, tenantId);
            throw;
        }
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

    private async Task SafeDisposeConnectionAsync(NpgsqlConnection connection, Guid tenantId)
    {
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
        CancellationToken cancellationToken)
    {
        const string sql = $"SELECT tenant_id FROM {ClinicalDbContext.SchemaName}.tenant_metadata WHERE singleton_id = 1;";

        object? scalar;
        try
        {
            await using var command = new NpgsqlCommand(sql, connection);
            scalar = await command.ExecuteScalarAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UndefinedTable)
        {
            logger.LogWarning(
                "Tenant database metadata table is missing for TenantId={TenantId} (SqlState={SqlState}).",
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

        if (scalar is null or DBNull)
        {
            logger.LogWarning("Tenant metadata marker is absent for TenantId={TenantId}.", expectedTenantId);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantDatabaseNotInitialized,
                "Tenant database identity metadata is not initialized.");
        }

        if (scalar is not Guid actualTenantId || actualTenantId == Guid.Empty)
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
}
