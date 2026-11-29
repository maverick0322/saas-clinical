using Clinical.Application.Common;
using Clinical.Domain.ClinicalHistory;
using Clinical.Domain.Common;
using Clinical.Infrastructure.Persistence.Records;
using Clinical.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Clinical.Infrastructure.Persistence;

internal sealed class EfClinicalHistoryPersistence(
    TenantDatabaseSessionFactory sessionFactory,
    AesGcmFieldEncryptor encryptor,
    ILogger<EfClinicalHistoryPersistence> logger) : IClinicalHistoryPersistence
{
    public async Task<bool> ClinicalRecordExistsAsync(
        TenantExecutionContext context,
        Guid clinicalRecordId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        await using var session = await sessionFactory.OpenVerifiedSessionAsync(context.TenantId, cancellationToken);
        return await session.DbContext.ClinicalRecords
            .AsNoTracking()
            .AnyAsync(r => r.Id == clinicalRecordId, cancellationToken);
    }

    public async Task<ClinicalHistoryDetails?> GetByClinicalRecordIdAsync(
        TenantExecutionContext context,
        Guid clinicalRecordId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        using var keyScope = sessionFactory.CreateKeyScope(context.TenantId);
        await using var session = await sessionFactory.OpenVerifiedSessionAsync(context.TenantId, cancellationToken);

        var historyRow = await session.DbContext.ClinicalHistories
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.ClinicalRecordId == clinicalRecordId, cancellationToken);

        if (historyRow is null)
        {
            return null;
        }

        var allergyRows = await session.DbContext.Allergies
            .AsNoTracking()
            .Where(x => x.ClinicalRecordId == clinicalRecordId)
            .OrderBy(x => x.RecordedAtUtc)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);

        var entryRows = await session.DbContext.MedicalHistoryEntries
            .AsNoTracking()
            .Where(x => x.ClinicalRecordId == clinicalRecordId)
            .OrderBy(x => x.RecordedAtUtc)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);

        var history = DecryptHistoryRow(context.TenantId, keyScope, historyRow);
        var allergies = allergyRows
            .Select(row => DecryptAllergyRow(context.TenantId, keyScope, row))
            .ToArray();
        var entries = entryRows
            .Select(row => DecryptMedicalHistoryEntryRow(context.TenantId, keyScope, row))
            .ToArray();

        return new ClinicalHistoryDetails(history, allergies, entries);
    }

    public async Task<Domain.ClinicalHistory.ClinicalHistory> RecordBloodTypeAsync(
        TenantExecutionContext context,
        Guid clinicalRecordId,
        Guid? expectedConcurrencyStamp,
        DateTimeOffset utcNow,
        Action<Domain.ClinicalHistory.ClinicalHistory> applyMutation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(applyMutation);

        using var keyScope = sessionFactory.CreateKeyScope(context.TenantId);
        var writeKey = keyScope.GetWriteKey();

        await using var session = await sessionFactory.OpenVerifiedSessionAsync(context.TenantId, cancellationToken);
        await using var transaction = await session.DbContext.Database.BeginTransactionAsync(cancellationToken);

        try
        {
            await LockClinicalRecordOrThrowNotFoundAsync(session.DbContext, clinicalRecordId, cancellationToken);

            var (historyRow, history, isNew) = await LoadOrCreateHistoryAsync(
                context,
                clinicalRecordId,
                expectedConcurrencyStamp,
                utcNow,
                keyScope,
                session.DbContext,
                cancellationToken);

            var previousBloodType = history.BloodType;
            applyMutation(history);

            SyncHistoryRow(
                context.TenantId,
                writeKey,
                history,
                historyRow,
                bloodTypeChanged: previousBloodType != history.BloodType,
                noKnownAllergiesChanged: false);

            if (isNew)
            {
                session.DbContext.ClinicalHistories.Add(historyRow);
            }

            await session.DbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return history;
        }
        catch (Exception ex) when (ex is ClinicalDomainException or ClinicalApplicationException)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.ConcurrencyConflict,
                "Clinical history was modified concurrently.");
        }
        catch (DbUpdateException ex)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw TranslateDbUpdateException(ex, context.TenantId, "record blood type");
        }
    }

    public async Task<Domain.ClinicalHistory.ClinicalHistory> DeclareNoKnownAllergiesAsync(
        TenantExecutionContext context,
        Guid clinicalRecordId,
        Guid? expectedConcurrencyStamp,
        DateTimeOffset utcNow,
        Action<Domain.ClinicalHistory.ClinicalHistory, int> applyMutation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(applyMutation);

        using var keyScope = sessionFactory.CreateKeyScope(context.TenantId);
        var writeKey = keyScope.GetWriteKey();

        await using var session = await sessionFactory.OpenVerifiedSessionAsync(context.TenantId, cancellationToken);
        await using var transaction = await session.DbContext.Database.BeginTransactionAsync(cancellationToken);

        try
        {
            await LockClinicalRecordOrThrowNotFoundAsync(session.DbContext, clinicalRecordId, cancellationToken);

            var (historyRow, history, isNew) = await LoadOrCreateHistoryAsync(
                context,
                clinicalRecordId,
                expectedConcurrencyStamp,
                utcNow,
                keyScope,
                session.DbContext,
                cancellationToken);

            var allergyCount = await session.DbContext.Allergies
                .CountAsync(x => x.ClinicalRecordId == clinicalRecordId, cancellationToken);

            var previousDeclaration = history.NoKnownAllergies;
            applyMutation(history, allergyCount);

            SyncHistoryRow(
                context.TenantId,
                writeKey,
                history,
                historyRow,
                bloodTypeChanged: false,
                noKnownAllergiesChanged: previousDeclaration != history.NoKnownAllergies);

            if (isNew)
            {
                session.DbContext.ClinicalHistories.Add(historyRow);
            }

            await session.DbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return history;
        }
        catch (Exception ex) when (ex is ClinicalDomainException or ClinicalApplicationException)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.ConcurrencyConflict,
                "Clinical history was modified concurrently.");
        }
        catch (DbUpdateException ex)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw TranslateDbUpdateException(ex, context.TenantId, "declare no known allergies");
        }
    }

    public async Task<(Domain.ClinicalHistory.ClinicalHistory History, Allergy Allergy, int AllergyCount)> AddAllergyAsync(
        TenantExecutionContext context,
        Guid clinicalRecordId,
        Guid? expectedHistoryConcurrencyStamp,
        DateTimeOffset utcNow,
        Func<Domain.ClinicalHistory.ClinicalHistory, Allergy> createAndTouchHistory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(createAndTouchHistory);

        using var keyScope = sessionFactory.CreateKeyScope(context.TenantId);
        var writeKey = keyScope.GetWriteKey();

        await using var session = await sessionFactory.OpenVerifiedSessionAsync(context.TenantId, cancellationToken);
        await using var transaction = await session.DbContext.Database.BeginTransactionAsync(cancellationToken);

        try
        {
            await LockClinicalRecordOrThrowNotFoundAsync(session.DbContext, clinicalRecordId, cancellationToken);

            var (historyRow, history, isNew) = await LoadOrCreateHistoryAsync(
                context,
                clinicalRecordId,
                expectedHistoryConcurrencyStamp,
                utcNow,
                keyScope,
                session.DbContext,
                cancellationToken);

            var previousDeclaration = history.NoKnownAllergies;
            var allergy = createAndTouchHistory(history);

            SyncHistoryRow(
                context.TenantId,
                writeKey,
                history,
                historyRow,
                bloodTypeChanged: false,
                noKnownAllergiesChanged: previousDeclaration != history.NoKnownAllergies);

            if (isNew)
            {
                session.DbContext.ClinicalHistories.Add(historyRow);
            }

            var allergyRow = EncryptAllergyForInsert(context.TenantId, writeKey, allergy);
            session.DbContext.Allergies.Add(allergyRow);

            await session.DbContext.SaveChangesAsync(cancellationToken);

            var totalAllergies = await session.DbContext.Allergies
                .CountAsync(x => x.ClinicalRecordId == clinicalRecordId, cancellationToken);

            await transaction.CommitAsync(cancellationToken);
            return (history, allergy, totalAllergies);
        }
        catch (Exception ex) when (ex is ClinicalDomainException or ClinicalApplicationException)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.ConcurrencyConflict,
                "Clinical history was modified concurrently.");
        }
        catch (DbUpdateException ex)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw TranslateDbUpdateException(ex, context.TenantId, "add allergy");
        }
    }

    public async Task<(Domain.ClinicalHistory.ClinicalHistory History, MedicalHistoryEntry Entry)> AddMedicalHistoryEntryAsync(
        TenantExecutionContext context,
        Guid clinicalRecordId,
        DateTimeOffset utcNow,
        Func<Domain.ClinicalHistory.ClinicalHistory, MedicalHistoryEntry> createEntry,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(createEntry);

        using var keyScope = sessionFactory.CreateKeyScope(context.TenantId);
        var writeKey = keyScope.GetWriteKey();

        await using var session = await sessionFactory.OpenVerifiedSessionAsync(context.TenantId, cancellationToken);
        await using var transaction = await session.DbContext.Database.BeginTransactionAsync(cancellationToken);

        try
        {
            await LockClinicalRecordOrThrowNotFoundAsync(session.DbContext, clinicalRecordId, cancellationToken);

            var (historyRow, history, isNew) = await LoadOrCreateHistoryAsync(
                context,
                clinicalRecordId,
                expectedConcurrencyStamp: null,
                utcNow,
                keyScope,
                session.DbContext,
                cancellationToken);

            var entry = createEntry(history);

            if (isNew)
            {
                SyncHistoryRow(
                    context.TenantId,
                    writeKey,
                    history,
                    historyRow,
                    bloodTypeChanged: false,
                    noKnownAllergiesChanged: false);
                session.DbContext.ClinicalHistories.Add(historyRow);
            }

            var entryRow = EncryptMedicalHistoryEntryForInsert(context.TenantId, writeKey, entry);
            session.DbContext.MedicalHistoryEntries.Add(entryRow);

            await session.DbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return (history, entry);
        }
        catch (Exception ex) when (ex is ClinicalDomainException or ClinicalApplicationException)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.ConcurrencyConflict,
                "Clinical history was modified concurrently.");
        }
        catch (DbUpdateException ex)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw TranslateDbUpdateException(ex, context.TenantId, "add medical history entry");
        }
    }

    private static async Task LockClinicalRecordOrThrowNotFoundAsync(
        ClinicalDbContext dbContext,
        Guid clinicalRecordId,
        CancellationToken cancellationToken)
    {
        var found = await dbContext.Database
            .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM clinical.clinical_records WHERE id = {clinicalRecordId} FOR UPDATE")
            .ToListAsync(cancellationToken);

        if (found.Count == 0)
        {
            throw new ClinicalApplicationException(ClinicalErrorCode.NotFound, "Clinical record was not found.");
        }
    }

    private async Task<(ClinicalHistoryRow Row, Domain.ClinicalHistory.ClinicalHistory History, bool IsNew)> LoadOrCreateHistoryAsync(
        TenantExecutionContext context,
        Guid clinicalRecordId,
        Guid? expectedConcurrencyStamp,
        DateTimeOffset utcNow,
        TenantKeyScope keyScope,
        ClinicalDbContext dbContext,
        CancellationToken cancellationToken)
    {
        var existingRow = await dbContext.ClinicalHistories
            .SingleOrDefaultAsync(x => x.ClinicalRecordId == clinicalRecordId, cancellationToken);

        if (existingRow is null)
        {
            if (expectedConcurrencyStamp.HasValue)
            {
                throw new ClinicalApplicationException(
                    ClinicalErrorCode.ConcurrencyConflict,
                    "Expected clinical history concurrency stamp does not match missing record.");
            }

            var initialStamp = Guid.CreateVersion7();
            var created = Domain.ClinicalHistory.ClinicalHistory.Create(
                clinicalRecordId,
                utcNow,
                context.ActorAccountId,
                initialStamp);

            var newRow = new ClinicalHistoryRow
            {
                ClinicalRecordId = created.ClinicalRecordId,
                CreatedAtUtc = created.CreatedAt,
                CreatedBy = created.CreatedBy,
                ConcurrencyStamp = created.ConcurrencyStamp
            };

            return (newRow, created, true);
        }

        if (expectedConcurrencyStamp.HasValue && existingRow.ConcurrencyStamp != expectedConcurrencyStamp.Value)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.ConcurrencyConflict,
                "Clinical history was modified concurrently.");
        }

        if (expectedConcurrencyStamp.HasValue)
        {
            dbContext.Entry(existingRow).Property(x => x.ConcurrencyStamp).OriginalValue = expectedConcurrencyStamp.Value;
        }

        var domain = DecryptHistoryRow(context.TenantId, keyScope, existingRow);
        return (existingRow, domain, false);
    }

    private void SyncHistoryRow(
        Guid tenantId,
        TenantKeyMaterial writeKey,
        Domain.ClinicalHistory.ClinicalHistory history,
        ClinicalHistoryRow row,
        bool bloodTypeChanged,
        bool noKnownAllergiesChanged)
    {
        var rowId = history.ClinicalRecordId;
        const string rt = ClinicalEncryptedFields.ClinicalHistoryRecordType;

        if (bloodTypeChanged)
        {
            row.BloodTypeCipher = history.BloodType is null
                ? null
                : encryptor.Encrypt(
                    writeKey,
                    tenantId,
                    rt,
                    rowId,
                    ClinicalEncryptedFields.ClinicalHistory.BloodType,
                    ClinicalFieldSerializer.SerializeBloodType(history.BloodType.Value));
        }

        row.BloodTypeRecordedAtUtc = history.BloodTypeRecordedAt;
        row.BloodTypeRecordedBy = history.BloodTypeRecordedBy;

        if (noKnownAllergiesChanged)
        {
            row.NoKnownAllergiesCipher = history.NoKnownAllergies == true
                ? encryptor.Encrypt(
                    writeKey,
                    tenantId,
                    rt,
                    rowId,
                    ClinicalEncryptedFields.ClinicalHistory.NoKnownAllergies,
                    ClinicalFieldSerializer.SerializeTrueFlag())
                : null;
        }

        row.NoKnownAllergiesRecordedAtUtc = history.NoKnownAllergiesRecordedAt;
        row.NoKnownAllergiesRecordedBy = history.NoKnownAllergiesRecordedBy;
        row.CreatedAtUtc = history.CreatedAt;
        row.CreatedBy = history.CreatedBy;
        row.UpdatedAtUtc = history.UpdatedAt;
        row.UpdatedBy = history.UpdatedBy;
        row.ConcurrencyStamp = history.ConcurrencyStamp;
    }

    private AllergyRow EncryptAllergyForInsert(Guid tenantId, TenantKeyMaterial writeKey, Allergy allergy)
    {
        var rowId = allergy.Id;
        const string rt = ClinicalEncryptedFields.AllergyRecordType;

        return new AllergyRow
        {
            Id = rowId,
            ClinicalRecordId = allergy.ClinicalRecordId,
            AllergenCipher = encryptor.Encrypt(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Allergy.Allergen, ClinicalFieldSerializer.SerializeUtf8(allergy.Allergen)),
            ReactionCipher = allergy.Reaction is null ? null : encryptor.Encrypt(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Allergy.Reaction, ClinicalFieldSerializer.SerializeUtf8(allergy.Reaction)),
            SeverityCipher = allergy.Severity is null ? null : encryptor.Encrypt(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Allergy.Severity, ClinicalFieldSerializer.SerializeAllergySeverity(allergy.Severity.Value)),
            SourceCipher = encryptor.Encrypt(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Allergy.Source, ClinicalFieldSerializer.SerializeInformationSource(allergy.Source)),
            RecordedAtUtc = allergy.RecordedAt,
            RecordedBy = allergy.RecordedBy
        };
    }

    private MedicalHistoryEntryRow EncryptMedicalHistoryEntryForInsert(
        Guid tenantId,
        TenantKeyMaterial writeKey,
        MedicalHistoryEntry entry)
    {
        var rowId = entry.Id;
        const string rt = ClinicalEncryptedFields.MedicalHistoryEntryRecordType;

        return new MedicalHistoryEntryRow
        {
            Id = rowId,
            ClinicalRecordId = entry.ClinicalRecordId,
            CategoryCipher = encryptor.Encrypt(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.MedicalHistoryEntry.Category, ClinicalFieldSerializer.SerializeMedicalHistoryCategory(entry.Category)),
            DescriptionCipher = encryptor.Encrypt(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.MedicalHistoryEntry.Description, ClinicalFieldSerializer.SerializeUtf8(entry.Description)),
            SourceCipher = encryptor.Encrypt(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.MedicalHistoryEntry.Source, ClinicalFieldSerializer.SerializeInformationSource(entry.Source)),
            RecordedAtUtc = entry.RecordedAt,
            RecordedBy = entry.RecordedBy
        };
    }

    private Domain.ClinicalHistory.ClinicalHistory DecryptHistoryRow(
        Guid tenantId,
        TenantKeyScope keyScope,
        ClinicalHistoryRow row)
    {
        var rowId = row.ClinicalRecordId;
        const string rt = ClinicalEncryptedFields.ClinicalHistoryRecordType;

        var bloodType = DecryptOptionalValue(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.ClinicalHistory.BloodType, row.BloodTypeCipher, ClinicalFieldSerializer.DeserializeBloodType);
        var noKnownAllergies = DecryptOptionalValue(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.ClinicalHistory.NoKnownAllergies, row.NoKnownAllergiesCipher, ClinicalFieldSerializer.DeserializeTrueFlag);

        return Domain.ClinicalHistory.ClinicalHistory.Rehydrate(
            row.ClinicalRecordId,
            bloodType,
            row.BloodTypeRecordedAtUtc,
            row.BloodTypeRecordedBy,
            noKnownAllergies,
            row.NoKnownAllergiesRecordedAtUtc,
            row.NoKnownAllergiesRecordedBy,
            row.CreatedAtUtc,
            row.CreatedBy,
            row.UpdatedAtUtc,
            row.UpdatedBy,
            row.ConcurrencyStamp);
    }

    private Allergy DecryptAllergyRow(Guid tenantId, TenantKeyScope keyScope, AllergyRow row)
    {
        var rowId = row.Id;
        const string rt = ClinicalEncryptedFields.AllergyRecordType;

        var allergen = DecryptRequired(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.Allergy.Allergen, row.AllergenCipher, ClinicalFieldSerializer.DeserializeUtf8);
        var reaction = DecryptOptional(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.Allergy.Reaction, row.ReactionCipher, ClinicalFieldSerializer.DeserializeUtf8);
        var severity = DecryptOptionalValue(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.Allergy.Severity, row.SeverityCipher, ClinicalFieldSerializer.DeserializeAllergySeverity);
        var source = DecryptRequired(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.Allergy.Source, row.SourceCipher, ClinicalFieldSerializer.DeserializeInformationSource);

        return Allergy.Create(
            row.Id,
            row.ClinicalRecordId,
            allergen,
            reaction,
            severity,
            source,
            row.RecordedAtUtc,
            row.RecordedBy);
    }

    private MedicalHistoryEntry DecryptMedicalHistoryEntryRow(
        Guid tenantId,
        TenantKeyScope keyScope,
        MedicalHistoryEntryRow row)
    {
        var rowId = row.Id;
        const string rt = ClinicalEncryptedFields.MedicalHistoryEntryRecordType;

        var category = DecryptRequired(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.MedicalHistoryEntry.Category, row.CategoryCipher, ClinicalFieldSerializer.DeserializeMedicalHistoryCategory);
        var description = DecryptRequired(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.MedicalHistoryEntry.Description, row.DescriptionCipher, ClinicalFieldSerializer.DeserializeUtf8);
        var source = DecryptRequired(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.MedicalHistoryEntry.Source, row.SourceCipher, ClinicalFieldSerializer.DeserializeInformationSource);

        return MedicalHistoryEntry.Create(
            row.Id,
            row.ClinicalRecordId,
            category,
            description,
            source,
            row.RecordedAtUtc,
            row.RecordedBy);
    }

    private T DecryptRequired<T>(
        Guid tenantId,
        TenantKeyScope keyScope,
        string recordType,
        Guid rowId,
        string fieldName,
        byte[] cipher,
        Func<byte[], T> deserializer)
    {
        var (_, keyVersion) = encryptor.ReadHeader(cipher);
        var key = keyScope.GetKey(keyVersion);
        var plaintext = encryptor.Decrypt(key, tenantId, recordType, rowId, fieldName, cipher);
        try
        {
            return deserializer(plaintext);
        }
        finally
        {
            Array.Clear(plaintext);
        }
    }

    private T? DecryptOptional<T>(
        Guid tenantId,
        TenantKeyScope keyScope,
        string recordType,
        Guid rowId,
        string fieldName,
        byte[]? cipher,
        Func<byte[], T> deserializer) where T : class =>
        cipher is null ? null : DecryptRequired(tenantId, keyScope, recordType, rowId, fieldName, cipher, deserializer);

    private T? DecryptOptionalValue<T>(
        Guid tenantId,
        TenantKeyScope keyScope,
        string recordType,
        Guid rowId,
        string fieldName,
        byte[]? cipher,
        Func<byte[], T> deserializer) where T : struct =>
        cipher is null ? null : DecryptRequired(tenantId, keyScope, recordType, rowId, fieldName, cipher, deserializer);

    private ClinicalApplicationException TranslateDbUpdateException(
        DbUpdateException ex,
        Guid tenantId,
        string operation)
    {
        if (ex.InnerException is PostgresException pgEx)
        {
            logger.LogWarning(
                "PostgreSQL constraint error during {Operation} for TenantId={TenantId} (SqlState={SqlState}, Constraint={Constraint}).",
                operation,
                tenantId,
                pgEx.SqlState,
                pgEx.ConstraintName ?? "unknown");

            return pgEx.SqlState switch
            {
                PostgresErrorCodes.UniqueViolation => new ClinicalApplicationException(
                    ClinicalErrorCode.ConcurrencyConflict,
                    "A uniqueness or concurrent write conflict occurred."),
                PostgresErrorCodes.ForeignKeyViolation => new ClinicalApplicationException(
                    ClinicalErrorCode.BusinessRuleConflict,
                    "Referenced parent clinical entity does not exist."),
                PostgresErrorCodes.CheckViolation => new ClinicalApplicationException(
                    ClinicalErrorCode.ValidationFailed,
                    "Persisted entity violated database integrity constraints."),
                _ => new ClinicalApplicationException(
                    ClinicalErrorCode.PersistenceFailure,
                    "Database operation failed.")
            };
        }

        logger.LogWarning("Database update failed during {Operation} for TenantId={TenantId}.", operation, tenantId);
        return new ClinicalApplicationException(ClinicalErrorCode.PersistenceFailure, "Database operation failed.");
    }
}
