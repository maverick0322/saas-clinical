using System.Data;
using Clinical.Application.Common;
using Clinical.Domain.ClinicalHistory;
using Clinical.Infrastructure.Persistence.Records;
using Clinical.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace Clinical.Infrastructure.Persistence;

internal sealed partial class EfClinicalHistoryPersistence(
    TenantDatabaseSessionFactory sessionFactory,
    ClinicalFieldProtector fieldProtector,
    ILogger<EfClinicalHistoryPersistence> logger) : IClinicalHistoryPersistence
{
    private const string ConcurrencyMessage = "Clinical history was modified concurrently.";

    public async Task<bool> ClinicalRecordExistsAsync(
        TenantExecutionContext context,
        Guid clinicalRecordId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            context.TenantId,
            "check clinical record existence",
            ConcurrencyMessage,
            "Failed to verify clinical record existence.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(context.TenantId, ct);
                return await session.DbContext.ClinicalRecords
                    .AsNoTracking()
                    .AnyAsync(r => r.Id == clinicalRecordId, ct);
            },
            cancellationToken);
    }

    public async Task<ClinicalHistoryDetails?> GetByClinicalRecordIdAsync(
        TenantExecutionContext context,
        Guid clinicalRecordId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        return await ClinicalTransactionExecutor.ExecuteOperationAsync<ClinicalHistoryDetails?>(
            context.TenantId,
            "get clinical history",
            ConcurrencyMessage,
            "Failed to retrieve clinical history.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(context.TenantId, ct);

                var snapshot = await LoadConsistentSnapshotAsync(session.DbContext, context.TenantId, clinicalRecordId, ct);
                if (snapshot is null)
                {
                    return null;
                }

                var (historyRow, allergyRows, entryRows) = snapshot.Value;
                var history = DecryptHistoryRow(context.TenantId, session.KeyScope, historyRow);
                var allergies = allergyRows
                    .Select(row => DecryptAllergyRow(context.TenantId, session.KeyScope, row))
                    .ToArray();
                var entries = entryRows
                    .Select(row => DecryptMedicalHistoryEntryRow(context.TenantId, session.KeyScope, row))
                    .ToArray();

                return new ClinicalHistoryDetails(history, allergies, entries);
            },
            cancellationToken);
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

        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            context.TenantId,
            "record blood type",
            ConcurrencyMessage,
            "Failed to record blood type.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(context.TenantId, ct);
                var writeKey = session.KeyScope.GetWriteKey();
                return await ClinicalTransactionExecutor.ExecuteWriteTransactionAsync(
                    session.DbContext,
                    context.TenantId,
                    "record blood type",
                    ConcurrencyMessage,
                    "Failed to record blood type.",
                    logger,
                    async txCt =>
                    {
                        await LockClinicalRecordOrThrowNotFoundAsync(session.DbContext, clinicalRecordId, txCt);

                        var (historyRow, history, isNew) = await LoadOrCreateHistoryAsync(
                            context,
                            clinicalRecordId,
                            expectedConcurrencyStamp,
                            utcNow,
                            session.KeyScope,
                            session.DbContext,
                            txCt);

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

                        await session.DbContext.SaveChangesAsync(txCt);
                        return history;
                    },
                    ct);
            },
            cancellationToken);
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

        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            context.TenantId,
            "declare no known allergies",
            ConcurrencyMessage,
            "Failed to declare no known allergies.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(context.TenantId, ct);
                var writeKey = session.KeyScope.GetWriteKey();
                return await ClinicalTransactionExecutor.ExecuteWriteTransactionAsync(
                    session.DbContext,
                    context.TenantId,
                    "declare no known allergies",
                    ConcurrencyMessage,
                    "Failed to declare no known allergies.",
                    logger,
                    async txCt =>
                    {
                        await LockClinicalRecordOrThrowNotFoundAsync(session.DbContext, clinicalRecordId, txCt);

                        var (historyRow, history, isNew) = await LoadOrCreateHistoryAsync(
                            context,
                            clinicalRecordId,
                            expectedConcurrencyStamp,
                            utcNow,
                            session.KeyScope,
                            session.DbContext,
                            txCt);

                        var allergyCount = await session.DbContext.Allergies
                            .CountAsync(x => x.ClinicalRecordId == clinicalRecordId && x.SupersededAtUtc == null, txCt);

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

                        await session.DbContext.SaveChangesAsync(txCt);
                        return history;
                    },
                    ct);
            },
            cancellationToken);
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

        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            context.TenantId,
            "add allergy",
            ConcurrencyMessage,
            "Failed to record patient allergy.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(context.TenantId, ct);
                var writeKey = session.KeyScope.GetWriteKey();
                return await ClinicalTransactionExecutor.ExecuteWriteTransactionAsync(
                    session.DbContext,
                    context.TenantId,
                    "add allergy",
                    ConcurrencyMessage,
                    "Failed to record patient allergy.",
                    logger,
                    async txCt =>
                    {
                        await LockClinicalRecordOrThrowNotFoundAsync(session.DbContext, clinicalRecordId, txCt);

                        var (historyRow, history, isNew) = await LoadOrCreateHistoryAsync(
                            context,
                            clinicalRecordId,
                            expectedHistoryConcurrencyStamp,
                            utcNow,
                            session.KeyScope,
                            session.DbContext,
                            txCt);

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

                        await session.DbContext.SaveChangesAsync(txCt);

                        var totalAllergies = await session.DbContext.Allergies
                            .CountAsync(x => x.ClinicalRecordId == clinicalRecordId && x.SupersededAtUtc == null, txCt);

                        return (history, allergy, totalAllergies);
                    },
                    ct);
            },
            cancellationToken);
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

        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            context.TenantId,
            "add medical history entry",
            ConcurrencyMessage,
            "Failed to record medical history entry.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(context.TenantId, ct);
                var writeKey = session.KeyScope.GetWriteKey();
                return await ClinicalTransactionExecutor.ExecuteWriteTransactionAsync(
                    session.DbContext,
                    context.TenantId,
                    "add medical history entry",
                    ConcurrencyMessage,
                    "Failed to record medical history entry.",
                    logger,
                    async txCt =>
                    {
                        await LockClinicalRecordOrThrowNotFoundAsync(session.DbContext, clinicalRecordId, txCt);

                        var (historyRow, history, isNew) = await LoadOrCreateHistoryAsync(
                            context,
                            clinicalRecordId,
                            expectedConcurrencyStamp: null,
                            utcNow,
                            session.KeyScope,
                            session.DbContext,
                            txCt);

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

                        await session.DbContext.SaveChangesAsync(txCt);
                        return (history, entry);
                    },
                    ct);
            },
            cancellationToken);
    }

    private async Task<(ClinicalHistoryRow History, List<AllergyRow> Allergies, List<MedicalHistoryEntryRow> Entries)?>
        LoadConsistentSnapshotAsync(
            ClinicalDbContext dbContext,
            Guid tenantId,
            Guid clinicalRecordId,
            CancellationToken cancellationToken)
    {
        // PostgreSQL MVCC REPEATABLE READ READ ONLY snapshot avoids cross-query anomalies without locking writers.
        IDbContextTransaction? transaction = null;
        try
        {
            transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
            await dbContext.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY;", cancellationToken);

            var historyRow = await dbContext.ClinicalHistories
                .AsNoTracking()
                .SingleOrDefaultAsync(x => x.ClinicalRecordId == clinicalRecordId, cancellationToken);

            if (historyRow is null)
            {
                await transaction.CommitAsync(cancellationToken);
                return null;
            }

            var allergyRows = await dbContext.Allergies
                .AsNoTracking()
                .Where(x => x.ClinicalRecordId == clinicalRecordId)
                .OrderBy(x => x.RecordedAtUtc)
                .ThenBy(x => x.Id)
                .ToListAsync(cancellationToken);

            var entryRows = await dbContext.MedicalHistoryEntries
                .AsNoTracking()
                .Where(x => x.ClinicalRecordId == clinicalRecordId)
                .OrderBy(x => x.RecordedAtUtc)
                .ThenBy(x => x.Id)
                .ToListAsync(cancellationToken);

            await transaction.CommitAsync(cancellationToken);
            return (historyRow, allergyRows, entryRows);
        }
        catch
        {
            await ClinicalTransactionExecutor.SafeRollbackAsync(transaction, tenantId, "get clinical history", logger);
            throw;
        }
        finally
        {
            await ClinicalTransactionExecutor.SafeDisposeTransactionAsync(transaction, tenantId, "get clinical history", logger);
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
                ConcurrencyMessage);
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
            row.BloodTypeCipher = fieldProtector.EncryptOptionalValue(
                writeKey,
                tenantId,
                rt,
                rowId,
                ClinicalEncryptedFields.ClinicalHistory.BloodType,
                history.BloodType,
                ClinicalFieldSerializer.SerializeBloodType);
            row.BloodTypeSourceCipher = fieldProtector.EncryptOptionalValue(
                writeKey,
                tenantId,
                rt,
                rowId,
                ClinicalEncryptedFields.ClinicalHistory.BloodTypeSource,
                history.BloodTypeSource,
                ClinicalFieldSerializer.SerializeInformationSource);
        }

        row.BloodTypeRecordedAtUtc = history.BloodTypeRecordedAt;
        row.BloodTypeRecordedBy = history.BloodTypeRecordedBy;

        if (noKnownAllergiesChanged)
        {
            row.NoKnownAllergiesCipher = history.NoKnownAllergies == true
                ? fieldProtector.EncryptRequired(
                    writeKey,
                    tenantId,
                    rt,
                    rowId,
                    ClinicalEncryptedFields.ClinicalHistory.NoKnownAllergies,
                    true,
                    static _ => ClinicalFieldSerializer.SerializeTrueFlag())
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
            AllergenCipher = fieldProtector.EncryptRequired(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Allergy.Allergen, allergy.Allergen, ClinicalFieldSerializer.SerializeUtf8),
            ReactionCipher = fieldProtector.EncryptOptional(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Allergy.Reaction, allergy.Reaction, ClinicalFieldSerializer.SerializeUtf8),
            SeverityCipher = fieldProtector.EncryptOptionalValue(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Allergy.Severity, allergy.Severity, ClinicalFieldSerializer.SerializeAllergySeverity),
            SourceCipher = fieldProtector.EncryptRequired(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Allergy.Source, allergy.Source, ClinicalFieldSerializer.SerializeInformationSource),
            IsProfessionalSource = allergy.Source == ClinicalInformationSource.ProfessionalRecorded,
            RecordedAtUtc = allergy.RecordedAt,
            RecordedBy = allergy.RecordedBy,
            SupersedesId = allergy.SupersedesId,
            SupersededById = allergy.SupersededById,
            SupersededAtUtc = allergy.SupersededAt,
            SupersededBy = allergy.SupersededBy,
            CorrectionReasonCipher = fieldProtector.EncryptOptional(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Allergy.CorrectionReason, allergy.CorrectionReason, ClinicalFieldSerializer.SerializeUtf8)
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
            CategoryCipher = fieldProtector.EncryptRequired(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.MedicalHistoryEntry.Category, entry.Category, ClinicalFieldSerializer.SerializeMedicalHistoryCategory),
            DescriptionCipher = fieldProtector.EncryptRequired(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.MedicalHistoryEntry.Description, entry.Description, ClinicalFieldSerializer.SerializeUtf8),
            SourceCipher = fieldProtector.EncryptRequired(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.MedicalHistoryEntry.Source, entry.Source, ClinicalFieldSerializer.SerializeInformationSource),
            IsProfessionalSource = entry.Source == ClinicalInformationSource.ProfessionalRecorded,
            RecordedAtUtc = entry.RecordedAt,
            RecordedBy = entry.RecordedBy,
            SupersedesId = entry.SupersedesId,
            SupersededById = entry.SupersededById,
            SupersededAtUtc = entry.SupersededAt,
            SupersededBy = entry.SupersededBy,
            CorrectionReasonCipher = fieldProtector.EncryptOptional(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.MedicalHistoryEntry.CorrectionReason, entry.CorrectionReason, ClinicalFieldSerializer.SerializeUtf8)
        };
    }

    private Domain.ClinicalHistory.ClinicalHistory DecryptHistoryRow(
        Guid tenantId,
        TenantKeyScope keyScope,
        ClinicalHistoryRow row)
    {
        var rowId = row.ClinicalRecordId;
        const string rt = ClinicalEncryptedFields.ClinicalHistoryRecordType;

        var bloodType = fieldProtector.DecryptOptionalValue(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.ClinicalHistory.BloodType, row.BloodTypeCipher, ClinicalFieldSerializer.DeserializeBloodType);
        var bloodTypeSource = fieldProtector.DecryptOptionalValue(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.ClinicalHistory.BloodTypeSource, row.BloodTypeSourceCipher, ClinicalFieldSerializer.DeserializeInformationSource);
        var noKnownAllergies = fieldProtector.DecryptOptionalValue(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.ClinicalHistory.NoKnownAllergies, row.NoKnownAllergiesCipher, ClinicalFieldSerializer.DeserializeTrueFlag);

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
            row.ConcurrencyStamp,
            bloodTypeSource);
    }

    private Allergy DecryptAllergyRow(Guid tenantId, TenantKeyScope keyScope, AllergyRow row)
    {
        var rowId = row.Id;
        const string rt = ClinicalEncryptedFields.AllergyRecordType;

        var allergen = fieldProtector.DecryptRequired(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.Allergy.Allergen, row.AllergenCipher, ClinicalFieldSerializer.DeserializeUtf8);
        var reaction = fieldProtector.DecryptOptional(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.Allergy.Reaction, row.ReactionCipher, ClinicalFieldSerializer.DeserializeUtf8);
        var severity = fieldProtector.DecryptOptionalValue(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.Allergy.Severity, row.SeverityCipher, ClinicalFieldSerializer.DeserializeAllergySeverity);
        var source = fieldProtector.DecryptRequired(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.Allergy.Source, row.SourceCipher, ClinicalFieldSerializer.DeserializeInformationSource);
        var reason = fieldProtector.DecryptOptional(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.Allergy.CorrectionReason, row.CorrectionReasonCipher, ClinicalFieldSerializer.DeserializeUtf8);

        return Allergy.Rehydrate(
            row.Id,
            row.ClinicalRecordId,
            allergen,
            reaction,
            severity,
            source,
            row.RecordedAtUtc,
            row.RecordedBy,
            row.SupersedesId,
            row.SupersededById,
            row.SupersededAtUtc,
            row.SupersededBy,
            reason);
    }

    private MedicalHistoryEntry DecryptMedicalHistoryEntryRow(
        Guid tenantId,
        TenantKeyScope keyScope,
        MedicalHistoryEntryRow row)
    {
        var rowId = row.Id;
        const string rt = ClinicalEncryptedFields.MedicalHistoryEntryRecordType;

        var category = fieldProtector.DecryptRequired(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.MedicalHistoryEntry.Category, row.CategoryCipher, ClinicalFieldSerializer.DeserializeMedicalHistoryCategory);
        var description = fieldProtector.DecryptRequired(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.MedicalHistoryEntry.Description, row.DescriptionCipher, ClinicalFieldSerializer.DeserializeUtf8);
        var source = fieldProtector.DecryptRequired(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.MedicalHistoryEntry.Source, row.SourceCipher, ClinicalFieldSerializer.DeserializeInformationSource);
        var reason = fieldProtector.DecryptOptional(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.MedicalHistoryEntry.CorrectionReason, row.CorrectionReasonCipher, ClinicalFieldSerializer.DeserializeUtf8);

        return MedicalHistoryEntry.Rehydrate(
            row.Id,
            row.ClinicalRecordId,
            category,
            description,
            source,
            row.RecordedAtUtc,
            row.RecordedBy,
            row.SupersedesId,
            row.SupersededById,
            row.SupersededAtUtc,
            row.SupersededBy,
            reason);
    }
}
