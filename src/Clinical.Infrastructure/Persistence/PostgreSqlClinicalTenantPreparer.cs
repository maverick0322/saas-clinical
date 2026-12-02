using Clinical.Application.Common;
using Clinical.Application.Features.Tenants.EnsureClinicalTenantReady;
using Clinical.Infrastructure.Multitenancy;
using Clinical.Infrastructure.Persistence.Records;
using Clinical.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Clinical.Infrastructure.Persistence;

/// <summary>
/// Executes verifiable, fail-closed, idempotent tenant PostgreSQL preparation for Clinical.
/// </summary>
internal sealed class PostgreSqlClinicalTenantPreparer(
    ITenantConnectionResolver connectionResolver,
    ITenantKeyResolver keyResolver,
    IOptions<TenantDatabasesOptions> databaseOptions,
    TimeProvider timeProvider,
    ILogger<PostgreSqlClinicalTenantPreparer> logger) : IClinicalTenantPreparer
{
    private static readonly HashSet<string> ExpectedClinicalTables = new(StringComparer.Ordinal)
    {
        ClinicalDbContext.MigrationsHistoryTableName,
        "tenant_metadata",
        "patients",
        "clinical_records",
        "clinical_histories",
        "allergies",
        "medical_history_entries",
        "primary_specialist_assignments",
        "clinical_audit_events",
        "treating_specialist_assignments",
        "clinical_history_blood_type_changes",
        "patient_preparations",
        "patient_preparation_addenda",
        "clinical_encounters",
        "clinical_notes",
        "clinical_note_addenda",
        "clinical_indications"
    };

    public async Task<EnsureClinicalTenantReadyResult> EnsureReadyAsync(
        ValidatedTenantPreparationRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var resolvedConnection = connectionResolver.ResolveConnection(request.TenantId, request.InfrastructureRef);
        using var keyScope = new TenantKeyScope(keyResolver, request.TenantId);
        var loadedKey = keyScope.GetKey(request.EncryptionKeyVersion);
        var computedFingerprint = ClinicalEncryptionKeyFingerprint.Compute(
            request.TenantId,
            loadedKey.KeyVersion,
            loadedKey.KeyBytes);

        VerifyRequestedKeyFingerprint(request, computedFingerprint);

        return await ExecuteUnderPhysicalConnectionAsync(
            request,
            resolvedConnection,
            loadedKey.KeyVersion,
            computedFingerprint,
            cancellationToken);
    }

    private void VerifyRequestedKeyFingerprint(
        ValidatedTenantPreparationRequest request,
        byte[] computedFingerprint)
    {
        if (!ClinicalEncryptionKeyFingerprint.AreEqual(computedFingerprint, request.EncryptionKeyFingerprint))
        {
            logger.LogError(
                "Loaded tenant AES key fingerprint mismatched preparation request for TenantId={TenantId} (OperationId={OperationId}, KeyVersion={KeyVersion}).",
                request.TenantId,
                request.OperationId,
                request.EncryptionKeyVersion);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.PreconditionFailed,
                "Loaded tenant encryption key fingerprint does not match the request.",
                "CLINICAL_KEY_FINGERPRINT_MISMATCH");
        }
    }

    private async Task<EnsureClinicalTenantReadyResult> ExecuteUnderPhysicalConnectionAsync(
        ValidatedTenantPreparationRequest request,
        ResolvedTenantConnection resolvedConnection,
        uint keyVersion,
        byte[] computedFingerprint,
        CancellationToken cancellationToken)
    {
        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            request.TenantId,
            "prepare clinical tenant database",
            "Concurrent modification conflict occurred while preparing clinical tenant database.",
            "Failed to prepare clinical tenant database.",
            logger,
            async ct =>
            {
                await using var connection = new NpgsqlConnection(resolvedConnection.ConnectionString);
                await OpenConnectionWithClassificationAsync(connection, request.TenantId, ct);

                var lockBudget = TimeSpan.FromSeconds(
                    Math.Clamp(databaseOptions.Value.PreparationLockTimeoutSeconds, 1, 30));

                await using var advisoryLock = await ClinicalPreparationAdvisoryLock.AcquireAsync(
                    connection,
                    request.TenantId,
                    lockBudget,
                    logger,
                    ct);

                await using var dbContext = TenantDatabaseSessionFactory.CreateDbContext(connection);

                var migrationVersion = await InspectAndPrepareDatabaseAsync(
                    connection,
                    dbContext,
                    request,
                    keyVersion,
                    computedFingerprint,
                    ct);

                logger.LogInformation(
                    "Confirmed clinical tenant preparation READY for TenantId={TenantId}, OperationId={OperationId}, MigrationVersion={MigrationVersion}, KeyVersion={KeyVersion}.",
                    request.TenantId,
                    request.OperationId,
                    migrationVersion,
                    keyVersion);

                return new EnsureClinicalTenantReadyResult(
                    request.TenantId,
                    request.OperationId,
                    request.ProvisioningRequestId,
                    request.InfrastructureRef.RawValue,
                    migrationVersion,
                    keyVersion,
                    computedFingerprint);
            },
            cancellationToken);
    }

    private async Task OpenConnectionWithClassificationAsync(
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
                "open tenant database connection for preparation",
                logger);
        }
        catch (NpgsqlException ex)
        {
            throw ClinicalPersistenceExceptionTranslator.TranslateNpgsqlException(
                ex,
                tenantId,
                "open tenant database connection for preparation",
                logger,
                ClinicalErrorCode.TransientUnavailable,
                "Unable to open tenant database connection.",
                "CLINICAL_POSTGRES_UNAVAILABLE");
        }
    }

    private async Task<string> InspectAndPrepareDatabaseAsync(
        NpgsqlConnection connection,
        ClinicalDbContext dbContext,
        ValidatedTenantPreparationRequest request,
        uint keyVersion,
        byte[] computedFingerprint,
        CancellationToken cancellationToken)
    {
        var tables = await ListUserTablesAsync(connection, cancellationToken);
        ValidateNoForeignSchemasOrTables(tables, request.TenantId);

        if (tables.Count == 0)
        {
            await InitializeNewDatabaseTransactionallyAsync(
                connection,
                dbContext,
                request,
                keyVersion,
                computedFingerprint,
                cancellationToken);
        }
        else
        {
            await VerifyOrAdvanceExistingDatabaseAsync(
                connection,
                dbContext,
                tables,
                request,
                keyVersion,
                computedFingerprint,
                cancellationToken);
        }

        return await VerifyEffectivePostPreparationEvidenceAsync(
            connection,
            dbContext,
            request,
            keyVersion,
            computedFingerprint,
            cancellationToken);
    }

    private static async Task<List<(string Schema, string Name)>> ListUserTablesAsync(
        NpgsqlConnection connection,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT table_schema, table_name
            FROM information_schema.tables
            WHERE table_schema NOT IN ('pg_catalog', 'information_schema')
              AND table_type = 'BASE TABLE'
            ORDER BY table_schema, table_name;
            """;

        var tables = new List<(string Schema, string Name)>();
        await using var cmd = new NpgsqlCommand(sql, connection);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            tables.Add((reader.GetString(0), reader.GetString(1)));
        }

        return tables;
    }

    private void ValidateNoForeignSchemasOrTables(
        IReadOnlyCollection<(string Schema, string Name)> tables,
        Guid tenantId)
    {
        foreach (var (schema, name) in tables)
        {
            if (!string.Equals(schema, ClinicalDbContext.SchemaName, StringComparison.Ordinal)
                || !ExpectedClinicalTables.Contains(name))
            {
                logger.LogError(
                    "Unknown schema or table observed during preparation for TenantId={TenantId} (Schema={Schema}, Table={Table}).",
                    tenantId,
                    schema,
                    name);
                throw new ClinicalApplicationException(
                    ClinicalErrorCode.PreconditionFailed,
                    "Target database contains unexpected schema objects.",
                    "CLINICAL_UNKNOWN_DATABASE_SCHEMA");
            }
        }
    }

    private async Task InitializeNewDatabaseTransactionallyAsync(
        NpgsqlConnection connection,
        ClinicalDbContext dbContext,
        ValidatedTenantPreparationRequest request,
        uint keyVersion,
        byte[] computedFingerprint,
        CancellationToken cancellationToken)
    {
        var migrator = dbContext.GetService<IMigrator>();
        var migrationScript = migrator.GenerateScript(
            fromMigration: null,
            toMigration: null,
            options: MigrationsSqlGenerationOptions.NoTransactions);

        await ClinicalTransactionExecutor.ExecuteWriteTransactionAsync(
            dbContext,
            request.TenantId,
            "initialize clinical tenant database schema and metadata",
            "Concurrent conflict while initializing clinical tenant database.",
            "Failed to initialize clinical tenant database.",
            logger,
            async txCt =>
            {
                var npgsqlTx = (NpgsqlTransaction)dbContext.Database.CurrentTransaction!.GetDbTransaction();
                await using (var migrationCommand = new NpgsqlCommand(migrationScript, connection, npgsqlTx))
                {
                    await migrationCommand.ExecuteNonQueryAsync(txCt);
                }

                var initializedAtUtc = timeProvider.GetUtcNow();
                dbContext.TenantMetadata.Add(new TenantMetadataRow
                {
                    SingletonId = 1,
                    TenantId = request.TenantId,
                    InitializedAtUtc = initializedAtUtc,
                    InfrastructureResourceRef = request.InfrastructureRef.RawValue,
                    InitialProvisioningOperationId = request.OperationId,
                    InitialProvisioningRequestId = request.ProvisioningRequestId,
                    EncryptionKeyVersion = keyVersion,
                    EncryptionKeyFingerprint = (byte[])computedFingerprint.Clone()
                });

                await dbContext.SaveChangesAsync(txCt);
                return true;
            },
            cancellationToken);
    }

    private async Task VerifyOrAdvanceExistingDatabaseAsync(
        NpgsqlConnection connection,
        ClinicalDbContext dbContext,
        IReadOnlyCollection<(string Schema, string Name)> tables,
        ValidatedTenantPreparationRequest request,
        uint keyVersion,
        byte[] computedFingerprint,
        CancellationToken cancellationToken)
    {
        var hasMetadataTable = tables.Any(t =>
            string.Equals(t.Schema, ClinicalDbContext.SchemaName, StringComparison.Ordinal)
            && string.Equals(t.Name, "tenant_metadata", StringComparison.Ordinal));

        if (!hasMetadataTable)
        {
            logger.LogError(
                "Partial clinical schema without tenant_metadata rejected for TenantId={TenantId}.",
                request.TenantId);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.PreconditionFailed,
                "Target database is in a partial unattributable state without tenant metadata.",
                "CLINICAL_PARTIAL_PREPARATION_STATE");
        }

        var existingRow = await ReadExistingMetadataAsync(connection, cancellationToken);
        if (existingRow is null)
        {
            logger.LogError(
                "Clinical schema exists with empty tenant_metadata table for TenantId={TenantId}; refusing to adopt.",
                request.TenantId);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.PreconditionFailed,
                "Target database has clinical tables without a bound tenant metadata row.",
                "CLINICAL_PARTIAL_PREPARATION_STATE");
        }

        ValidateBoundMetadataMatch(existingRow, request, keyVersion, computedFingerprint);

        var knownMigrations = dbContext.Database.GetMigrations().ToArray();
        var appliedMigrations = (await dbContext.Database.GetAppliedMigrationsAsync(cancellationToken)).ToArray();
        EnsureAppliedHistoryCompatibleWithKnownMigrations(knownMigrations, appliedMigrations, request.TenantId);

        var pending = (await dbContext.Database.GetPendingMigrationsAsync(cancellationToken)).ToArray();
        if (pending.Length > 0)
        {
            await dbContext.Database.MigrateAsync(cancellationToken);
        }
    }

    private void EnsureAppliedHistoryCompatibleWithKnownMigrations(
        IReadOnlyList<string> knownMigrations,
        IReadOnlyList<string> appliedMigrations,
        Guid tenantId)
    {
        if (IsValidOrderedPrefix(knownMigrations, appliedMigrations))
        {
            return;
        }

        logger.LogError(
            "Clinical tenant preparation rejected incompatible migration history for TenantId={TenantId} (AppliedCount={AppliedCount}, KnownCount={KnownCount}).",
            tenantId,
            appliedMigrations.Count,
            knownMigrations.Count);

        throw new ClinicalApplicationException(
            ClinicalErrorCode.PreconditionFailed,
            "Target database has an incompatible or unknown migration history for this Clinical version.",
            "CLINICAL_INCOMPATIBLE_MIGRATION_HISTORY");
    }

    private static bool IsValidOrderedPrefix(
        IReadOnlyList<string> knownMigrations,
        IReadOnlyList<string> appliedMigrations)
    {
        if (knownMigrations.Count == 0
            || appliedMigrations.Count == 0
            || appliedMigrations.Count > knownMigrations.Count)
        {
            return false;
        }

        for (var i = 0; i < appliedMigrations.Count; i++)
        {
            if (!string.Equals(appliedMigrations[i], knownMigrations[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private void ValidateBoundMetadataMatch(
        TenantMetadataRow existingRow,
        ValidatedTenantPreparationRequest request,
        uint keyVersion,
        byte[] computedFingerprint)
    {
        if (existingRow.TenantId != request.TenantId)
        {
            logger.LogError(
                "Database tenant_metadata belongs to another tenant: ExpectedTenantId={ExpectedTenantId}, ActualTenantId={ActualTenantId}.",
                request.TenantId,
                existingRow.TenantId);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.PreconditionFailed,
                "Target database is already bound to a different tenant.",
                "CLINICAL_TENANT_METADATA_CONFLICT");
        }

        if (!HasCompleteBindingEvidence(existingRow))
        {
            logger.LogError(
                "Existing tenant_metadata lacks required binding evidence for TenantId={TenantId}.",
                request.TenantId);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.PreconditionFailed,
                "Existing tenant database metadata is incomplete and cannot be adopted.",
                "CLINICAL_TENANT_METADATA_INCOMPLETE");
        }

        if (!HasMatchingEvidence(existingRow, request, keyVersion, computedFingerprint))
        {
            logger.LogError(
                "Existing tenant_metadata conflicts with preparation request evidence for TenantId={TenantId} (OperationId={OperationId}).",
                request.TenantId,
                request.OperationId);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.PreconditionFailed,
                "Existing tenant database metadata conflicts with the requested provisioning binding.",
                "CLINICAL_TENANT_METADATA_CONFLICT");
        }
    }

    private static bool HasCompleteBindingEvidence(TenantMetadataRow row) =>
        !string.IsNullOrWhiteSpace(row.InfrastructureResourceRef)
        && row.InitialProvisioningOperationId.HasValue
        && !string.IsNullOrWhiteSpace(row.InitialProvisioningRequestId)
        && row.EncryptionKeyVersion.HasValue
        && row.EncryptionKeyFingerprint is not null;

    private static bool HasMatchingEvidence(
        TenantMetadataRow row,
        ValidatedTenantPreparationRequest request,
        uint keyVersion,
        byte[] computedFingerprint) =>
        string.Equals(row.InfrastructureResourceRef, request.InfrastructureRef.RawValue, StringComparison.Ordinal)
        && row.InitialProvisioningOperationId!.Value == request.OperationId
        && string.Equals(row.InitialProvisioningRequestId, request.ProvisioningRequestId, StringComparison.Ordinal)
        && row.EncryptionKeyVersion!.Value == keyVersion
        && ClinicalEncryptionKeyFingerprint.AreEqual(row.EncryptionKeyFingerprint!, computedFingerprint);

    private async Task<string> VerifyEffectivePostPreparationEvidenceAsync(
        NpgsqlConnection connection,
        ClinicalDbContext dbContext,
        ValidatedTenantPreparationRequest request,
        uint keyVersion,
        byte[] computedFingerprint,
        CancellationToken cancellationToken)
    {
        var knownMigrations = dbContext.Database.GetMigrations().ToArray();
        var pendingMigrations = (await dbContext.Database.GetPendingMigrationsAsync(cancellationToken)).ToArray();
        var appliedMigrations = (await dbContext.Database.GetAppliedMigrationsAsync(cancellationToken)).ToArray();

        EnsureAppliedHistoryCompatibleWithKnownMigrations(knownMigrations, appliedMigrations, request.TenantId);

        if (pendingMigrations.Length > 0
            || knownMigrations.Length == 0
            || appliedMigrations.Length != knownMigrations.Length)
        {
            logger.LogError(
                "Clinical migration verification failed for TenantId={TenantId} (PendingCount={PendingCount}, AppliedCount={AppliedCount}, KnownCount={KnownCount}).",
                request.TenantId,
                pendingMigrations.Length,
                appliedMigrations.Length,
                knownMigrations.Length);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.PersistenceFailure,
                "Clinical migrations did not leave database in a verified up-to-date state.",
                "CLINICAL_MIGRATIONS_INCOMPLETE");
        }

        var finalTables = await ListUserTablesAsync(connection, cancellationToken);
        var presentNames = finalTables
            .Where(t => string.Equals(t.Schema, ClinicalDbContext.SchemaName, StringComparison.Ordinal))
            .Select(t => t.Name)
            .ToHashSet(StringComparer.Ordinal);

        if (!ExpectedClinicalTables.IsSubsetOf(presentNames))
        {
            logger.LogError(
                "Required clinical schema tables are missing after preparation for TenantId={TenantId}.",
                request.TenantId);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.PersistenceFailure,
                "Required clinical tables are missing after migration.",
                "CLINICAL_SCHEMA_VERIFICATION_FAILED");
        }

        var metadataRow = await ReadExistingMetadataAsync(connection, cancellationToken);
        if (metadataRow is null)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.PersistenceFailure,
                "Tenant metadata row is missing after preparation.",
                "CLINICAL_SCHEMA_VERIFICATION_FAILED");
        }

        ValidateBoundMetadataMatch(metadataRow, request, keyVersion, computedFingerprint);
        return knownMigrations[^1];
    }

    private static async Task<TenantMetadataRow?> ReadExistingMetadataAsync(
        NpgsqlConnection connection,
        CancellationToken cancellationToken)
    {
        const string sql = $"""
            SELECT
                singleton_id,
                tenant_id,
                initialized_at_utc,
                infrastructure_resource_ref,
                initial_provisioning_operation_id,
                initial_provisioning_request_id,
                encryption_key_version,
                encryption_key_fingerprint
            FROM {ClinicalDbContext.SchemaName}.tenant_metadata
            WHERE singleton_id = 1;
            """;

        await using var cmd = new NpgsqlCommand(sql, connection);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new TenantMetadataRow
        {
            SingletonId = reader.GetInt16(0),
            TenantId = reader.GetGuid(1),
            InitializedAtUtc = reader.GetFieldValue<DateTimeOffset>(2),
            InfrastructureResourceRef = reader.IsDBNull(3) ? null : reader.GetString(3),
            InitialProvisioningOperationId = reader.IsDBNull(4) ? null : reader.GetGuid(4),
            InitialProvisioningRequestId = reader.IsDBNull(5) ? null : reader.GetString(5),
            EncryptionKeyVersion = reader.IsDBNull(6) ? null : checked((uint)reader.GetInt64(6)),
            EncryptionKeyFingerprint = reader.IsDBNull(7) ? null : (byte[])reader.GetValue(7)
        };
    }
}
