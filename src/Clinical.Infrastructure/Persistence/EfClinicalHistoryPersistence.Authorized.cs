using System.Data;
using Clinical.Application.Authorization;
using Clinical.Application.Common;
using Clinical.Domain.ClinicalHistory;
using Clinical.Infrastructure.Persistence.Records;
using Clinical.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace Clinical.Infrastructure.Persistence;

internal sealed partial class EfClinicalHistoryPersistence
{
    public async Task<ClinicalHistoryDetails?> GetByClinicalRecordIdAuthorizedAsync(
        TenantExecutionContext context,
        Guid clinicalRecordId,
        ClinicalPatientAccessScope accessScope,
        bool includeProfessionalEntries,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(accessScope);

        if (!accessScope.AllowAllTenantPatients && accessScope.AllowedSpecialistIds.Count == 0)
        {
            return null;
        }

        return await ClinicalTransactionExecutor.ExecuteOperationAsync<ClinicalHistoryDetails?>(
            context.TenantId,
            "get authorized clinical history",
            ConcurrencyMessage,
            "Failed to retrieve clinical history.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(context.TenantId, ct);
                await using var tx = await session.DbContext.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
                await session.DbContext.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY;", ct);

                if (!await ClinicalAccessScopeQueries.HasClinicalRecordAccessAsync(session.DbContext, clinicalRecordId, accessScope, ct))
                {
                    await tx.CommitAsync(ct);
                    return null;
                }

                var recordExists = await session.DbContext.ClinicalRecords
                    .AsNoTracking()
                    .AnyAsync(r => r.Id == clinicalRecordId, ct);
                if (!recordExists)
                {
                    await tx.CommitAsync(ct);
                    return null;
                }

                var historyRow = await session.DbContext.ClinicalHistories
                    .AsNoTracking()
                    .SingleOrDefaultAsync(x => x.ClinicalRecordId == clinicalRecordId, ct);

                var isPersisted = historyRow is not null;
                var history = historyRow is null
                    ? Domain.ClinicalHistory.ClinicalHistory.Create(
                        clinicalRecordId,
                        DateTimeOffset.UtcNow,
                        context.ActorAccountId,
                        Guid.CreateVersion7())
                    : DecryptHistoryRow(context.TenantId, session.KeyScope, historyRow);

                var totalCurrentAllergyCount = await session.DbContext.Allergies
                    .AsNoTracking()
                    .CountAsync(x => x.ClinicalRecordId == clinicalRecordId && x.SupersededAtUtc == null, ct);

                var allergyQuery = session.DbContext.Allergies
                    .AsNoTracking()
                    .Where(x => x.ClinicalRecordId == clinicalRecordId);
                var entryQuery = session.DbContext.MedicalHistoryEntries
                    .AsNoTracking()
                    .Where(x => x.ClinicalRecordId == clinicalRecordId);

                if (!includeProfessionalEntries)
                {
                    allergyQuery = allergyQuery.Where(x => !x.IsProfessionalSource);
                    entryQuery = entryQuery.Where(x => !x.IsProfessionalSource);
                }

                var allergyRows = await allergyQuery.OrderBy(x => x.RecordedAtUtc).ThenBy(x => x.Id).ToListAsync(ct);
                var entryRows = await entryQuery.OrderBy(x => x.RecordedAtUtc).ThenBy(x => x.Id).ToListAsync(ct);
                var changeRows = await session.DbContext.ClinicalHistoryBloodTypeChanges
                    .AsNoTracking()
                    .Where(x => x.ClinicalRecordId == clinicalRecordId)
                    .OrderBy(x => x.ChangedAtUtc)
                    .ThenBy(x => x.Id)
                    .ToListAsync(ct);

                await tx.CommitAsync(ct);

                return new ClinicalHistoryDetails(
                    history,
                    allergyRows.Select(row => DecryptAllergyRow(context.TenantId, session.KeyScope, row)).ToArray(),
                    entryRows.Select(row => DecryptMedicalHistoryEntryRow(context.TenantId, session.KeyScope, row)).ToArray(),
                    changeRows.Select(row => DecryptBloodTypeChangeRow(context.TenantId, session.KeyScope, row)).ToArray(),
                    IsPersisted: isPersisted,
                    TotalCurrentAllergyCount: totalCurrentAllergyCount);
            },
            cancellationToken);
    }

    public async Task<ClinicalHistoryHeaderMutationResult> RecordBloodTypeAuthorizedAsync(
        TenantExecutionContext context,
        Guid clinicalRecordId,
        ClinicalPatientAccessScope accessScope,
        Guid? expectedConcurrencyStamp,
        BloodType? bloodType,
        ClinicalInformationSource source,
        string? changeReason,
        DateTimeOffset utcNow,
        ClinicalAuditEvent auditEvent,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(accessScope);
        ArgumentNullException.ThrowIfNull(auditEvent);

        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            context.TenantId,
            "record blood type authorized",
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
                    "record blood type authorized",
                    ConcurrencyMessage,
                    "Failed to record blood type.",
                    logger,
                    async txCt =>
                    {
                        await ClinicalAccessScopeQueries.LockClinicalRecordByIdAsync(session.DbContext, clinicalRecordId, txCt);
                        await ClinicalAccessScopeQueries.EnsureClinicalRecordAccessAsync(session.DbContext, clinicalRecordId, accessScope, txCt);

                        var (historyRow, history, isNew) = await LoadOrCreateHistoryAsync(
                            context,
                            clinicalRecordId,
                            expectedConcurrencyStamp,
                            utcNow,
                            session.KeyScope,
                            session.DbContext,
                            txCt);

                        if (!isNew && !expectedConcurrencyStamp.HasValue)
                        {
                            throw new ClinicalApplicationException(
                                ClinicalErrorCode.ConcurrencyConflict,
                                ConcurrencyMessage,
                                "CLINICAL_HISTORY_CONCURRENCY_CONFLICT");
                        }

                        var totalAllergyCount = await session.DbContext.Allergies
                            .CountAsync(x => x.ClinicalRecordId == clinicalRecordId && x.SupersededAtUtc == null, txCt);

                        var previousBloodType = history.BloodType;
                        var previousSource = history.BloodTypeSource;
                        var hasPreviousRecord = previousBloodType.HasValue || previousSource.HasValue;

                        if (previousBloodType == bloodType && previousSource == source)
                        {
                            session.DbContext.ClinicalAuditEvents.Add(EfClinicalAuditWriter.ToRow(auditEvent));
                            await session.DbContext.SaveChangesAsync(txCt);
                            return new ClinicalHistoryHeaderMutationResult(history, totalAllergyCount);
                        }

                        if (hasPreviousRecord && string.IsNullOrWhiteSpace(changeReason))
                        {
                            throw new ClinicalApplicationException(
                                ClinicalErrorCode.ValidationFailed,
                                "A reason is required when modifying an existing blood type.",
                                "CLINICAL_BLOOD_TYPE_REASON_REQUIRED");
                        }

                        history.RecordBloodType(bloodType, utcNow, context.ActorAccountId, Guid.CreateVersion7(), source);
                        SyncHistoryRow(
                            context.TenantId,
                            writeKey,
                            history,
                            historyRow,
                            bloodTypeChanged: true,
                            noKnownAllergiesChanged: false);

                        if (isNew)
                        {
                            session.DbContext.ClinicalHistories.Add(historyRow);
                        }

                        if (hasPreviousRecord || bloodType.HasValue)
                        {
                            var change = ClinicalHistoryBloodTypeChange.Create(
                                Guid.CreateVersion7(),
                                clinicalRecordId,
                                previousBloodType,
                                bloodType,
                                previousSource,
                                source,
                                changeReason,
                                utcNow,
                                context.ActorAccountId);
                            session.DbContext.ClinicalHistoryBloodTypeChanges.Add(
                                EncryptBloodTypeChangeForInsert(context.TenantId, writeKey, change));
                        }

                        session.DbContext.ClinicalAuditEvents.Add(EfClinicalAuditWriter.ToRow(auditEvent));
                        await session.DbContext.SaveChangesAsync(txCt);
                        return new ClinicalHistoryHeaderMutationResult(history, totalAllergyCount);
                    },
                    ct);
            },
            cancellationToken);
    }

    public async Task<ClinicalHistoryHeaderMutationResult> DeclareNoKnownAllergiesAuthorizedAsync(
        TenantExecutionContext context,
        Guid clinicalRecordId,
        ClinicalPatientAccessScope accessScope,
        Guid? expectedConcurrencyStamp,
        DateTimeOffset utcNow,
        ClinicalAuditEvent auditEvent,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(accessScope);
        ArgumentNullException.ThrowIfNull(auditEvent);

        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            context.TenantId,
            "declare no known allergies authorized",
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
                    "declare no known allergies authorized",
                    ConcurrencyMessage,
                    "Failed to declare no known allergies.",
                    logger,
                    async txCt =>
                    {
                        await ClinicalAccessScopeQueries.LockClinicalRecordByIdAsync(session.DbContext, clinicalRecordId, txCt);
                        await ClinicalAccessScopeQueries.EnsureClinicalRecordAccessAsync(session.DbContext, clinicalRecordId, accessScope, txCt);

                        var (historyRow, history, isNew) = await LoadOrCreateHistoryAsync(
                            context,
                            clinicalRecordId,
                            expectedConcurrencyStamp,
                            utcNow,
                            session.KeyScope,
                            session.DbContext,
                            txCt);

                        if (!isNew && !expectedConcurrencyStamp.HasValue)
                        {
                            throw new ClinicalApplicationException(
                                ClinicalErrorCode.ConcurrencyConflict,
                                ConcurrencyMessage,
                                "CLINICAL_HISTORY_CONCURRENCY_CONFLICT");
                        }

                        var allergyCount = await session.DbContext.Allergies
                            .CountAsync(x => x.ClinicalRecordId == clinicalRecordId && x.SupersededAtUtc == null, txCt);

                        var previousDeclaration = history.NoKnownAllergies;
                        history.DeclareNoKnownAllergies(allergyCount, utcNow, context.ActorAccountId, Guid.CreateVersion7());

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

                        session.DbContext.ClinicalAuditEvents.Add(EfClinicalAuditWriter.ToRow(auditEvent));
                        await session.DbContext.SaveChangesAsync(txCt);
                        return new ClinicalHistoryHeaderMutationResult(history, allergyCount);
                    },
                    ct);
            },
            cancellationToken);
    }

    public async Task<(Domain.ClinicalHistory.ClinicalHistory History, Allergy Allergy, int CurrentAllergyCount)> AddAllergyAuthorizedAsync(
        TenantExecutionContext context,
        Guid clinicalRecordId,
        ClinicalPatientAccessScope accessScope,
        Guid? expectedHistoryConcurrencyStamp,
        DateTimeOffset utcNow,
        Func<Domain.ClinicalHistory.ClinicalHistory, Allergy> createAndTouchHistory,
        Func<Allergy, ClinicalAuditEvent> auditFactory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(accessScope);
        ArgumentNullException.ThrowIfNull(createAndTouchHistory);
        ArgumentNullException.ThrowIfNull(auditFactory);

        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            context.TenantId,
            "add allergy authorized",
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
                    "add allergy authorized",
                    ConcurrencyMessage,
                    "Failed to record patient allergy.",
                    logger,
                    async txCt =>
                    {
                        await ClinicalAccessScopeQueries.LockClinicalRecordByIdAsync(session.DbContext, clinicalRecordId, txCt);
                        await ClinicalAccessScopeQueries.EnsureClinicalRecordAccessAsync(session.DbContext, clinicalRecordId, accessScope, txCt);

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

                        session.DbContext.Allergies.Add(EncryptAllergyForInsert(context.TenantId, writeKey, allergy));
                        session.DbContext.ClinicalAuditEvents.Add(EfClinicalAuditWriter.ToRow(auditFactory(allergy)));
                        await session.DbContext.SaveChangesAsync(txCt);

                        var currentCount = await session.DbContext.Allergies
                            .CountAsync(x => x.ClinicalRecordId == clinicalRecordId && x.SupersededAtUtc == null, txCt);

                        return (history, allergy, currentCount);
                    },
                    ct);
            },
            cancellationToken);
    }

    public async Task<(Domain.ClinicalHistory.ClinicalHistory History, MedicalHistoryEntry Entry)> AddMedicalHistoryEntryAuthorizedAsync(
        TenantExecutionContext context,
        Guid clinicalRecordId,
        ClinicalPatientAccessScope accessScope,
        DateTimeOffset utcNow,
        Func<Domain.ClinicalHistory.ClinicalHistory, MedicalHistoryEntry> createEntry,
        Func<MedicalHistoryEntry, ClinicalAuditEvent> auditFactory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(accessScope);
        ArgumentNullException.ThrowIfNull(createEntry);
        ArgumentNullException.ThrowIfNull(auditFactory);

        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            context.TenantId,
            "add medical history entry authorized",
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
                    "add medical history entry authorized",
                    ConcurrencyMessage,
                    "Failed to record medical history entry.",
                    logger,
                    async txCt =>
                    {
                        await ClinicalAccessScopeQueries.LockClinicalRecordByIdAsync(session.DbContext, clinicalRecordId, txCt);
                        await ClinicalAccessScopeQueries.EnsureClinicalRecordAccessAsync(session.DbContext, clinicalRecordId, accessScope, txCt);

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
                            SyncHistoryRow(context.TenantId, writeKey, history, historyRow, false, false);
                            session.DbContext.ClinicalHistories.Add(historyRow);
                        }

                        session.DbContext.MedicalHistoryEntries.Add(EncryptMedicalHistoryEntryForInsert(context.TenantId, writeKey, entry));
                        session.DbContext.ClinicalAuditEvents.Add(EfClinicalAuditWriter.ToRow(auditFactory(entry)));
                        await session.DbContext.SaveChangesAsync(txCt);

                        return (history, entry);
                    },
                    ct);
            },
            cancellationToken);
    }

    public async Task<(Allergy Superseded, Allergy Replacement)> CorrectAllergyAuthorizedAsync(
        TenantExecutionContext context,
        Guid clinicalRecordId,
        Guid allergyId,
        ClinicalPatientAccessScope accessScope,
        bool allowProfessionalSource,
        string allergen,
        string? reaction,
        AllergySeverity? severity,
        ClinicalInformationSource source,
        string correctionReason,
        DateTimeOffset utcNow,
        Func<Allergy, ClinicalAuditEvent> auditFactory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(accessScope);
        ArgumentNullException.ThrowIfNull(auditFactory);

        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            context.TenantId,
            "correct allergy authorized",
            ConcurrencyMessage,
            "Failed to correct patient allergy.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(context.TenantId, ct);
                var writeKey = session.KeyScope.GetWriteKey();
                return await ClinicalTransactionExecutor.ExecuteWriteTransactionAsync(
                    session.DbContext,
                    context.TenantId,
                    "correct allergy authorized",
                    ConcurrencyMessage,
                    "Failed to correct patient allergy.",
                    logger,
                    async txCt =>
                    {
                        await ClinicalAccessScopeQueries.LockClinicalRecordByIdAsync(session.DbContext, clinicalRecordId, txCt);
                        await ClinicalAccessScopeQueries.EnsureClinicalRecordAccessAsync(session.DbContext, clinicalRecordId, accessScope, txCt);

                        var row = await session.DbContext.Allergies
                            .SingleOrDefaultAsync(x => x.Id == allergyId && x.ClinicalRecordId == clinicalRecordId, txCt);
                        if (row is null)
                        {
                            throw ClinicalAccessScopeQueries.ResourceNotFound();
                        }

                        if (!allowProfessionalSource && row.IsProfessionalSource)
                        {
                            throw ClinicalAccessScopeQueries.ResourceNotFound();
                        }

                        if (row.SupersededAtUtc is not null)
                        {
                            throw new ClinicalApplicationException(
                                ClinicalErrorCode.BusinessRuleConflict,
                                "This allergy entry has already been superseded.",
                                "CLINICAL_ALLERGY_ALREADY_SUPERSEDED");
                        }

                        var existing = DecryptAllergyRow(context.TenantId, session.KeyScope, row);
                        var replacement = Allergy.CreateCorrection(
                            Guid.CreateVersion7(),
                            clinicalRecordId,
                            existing.Id,
                            allergen,
                            reaction,
                            severity,
                            source,
                            correctionReason,
                            utcNow,
                            context.ActorAccountId);

                        existing.MarkSuperseded(replacement.Id, utcNow, context.ActorAccountId);
                        row.SupersededById = existing.SupersededById;
                        row.SupersededAtUtc = existing.SupersededAt;
                        row.SupersededBy = existing.SupersededBy;

                        session.DbContext.Allergies.Add(EncryptAllergyForInsert(context.TenantId, writeKey, replacement));
                        session.DbContext.ClinicalAuditEvents.Add(EfClinicalAuditWriter.ToRow(auditFactory(replacement)));
                        await session.DbContext.SaveChangesAsync(txCt);

                        return (existing, replacement);
                    },
                    ct);
            },
            cancellationToken);
    }

    public async Task<(MedicalHistoryEntry Superseded, MedicalHistoryEntry Replacement)> CorrectMedicalHistoryEntryAuthorizedAsync(
        TenantExecutionContext context,
        Guid clinicalRecordId,
        Guid entryId,
        ClinicalPatientAccessScope accessScope,
        bool allowProfessionalSource,
        MedicalHistoryCategory category,
        string description,
        ClinicalInformationSource source,
        string correctionReason,
        DateTimeOffset utcNow,
        Func<MedicalHistoryEntry, ClinicalAuditEvent> auditFactory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(accessScope);
        ArgumentNullException.ThrowIfNull(auditFactory);

        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            context.TenantId,
            "correct medical history entry authorized",
            ConcurrencyMessage,
            "Failed to correct medical history entry.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(context.TenantId, ct);
                var writeKey = session.KeyScope.GetWriteKey();
                return await ClinicalTransactionExecutor.ExecuteWriteTransactionAsync(
                    session.DbContext,
                    context.TenantId,
                    "correct medical history entry authorized",
                    ConcurrencyMessage,
                    "Failed to correct medical history entry.",
                    logger,
                    async txCt =>
                    {
                        await ClinicalAccessScopeQueries.LockClinicalRecordByIdAsync(session.DbContext, clinicalRecordId, txCt);
                        await ClinicalAccessScopeQueries.EnsureClinicalRecordAccessAsync(session.DbContext, clinicalRecordId, accessScope, txCt);

                        var row = await session.DbContext.MedicalHistoryEntries
                            .SingleOrDefaultAsync(x => x.Id == entryId && x.ClinicalRecordId == clinicalRecordId, txCt);
                        if (row is null)
                        {
                            throw ClinicalAccessScopeQueries.ResourceNotFound();
                        }

                        if (!allowProfessionalSource && row.IsProfessionalSource)
                        {
                            throw ClinicalAccessScopeQueries.ResourceNotFound();
                        }

                        if (row.SupersededAtUtc is not null)
                        {
                            throw new ClinicalApplicationException(
                                ClinicalErrorCode.BusinessRuleConflict,
                                "This medical history entry has already been superseded.",
                                "CLINICAL_MEDICAL_ENTRY_ALREADY_SUPERSEDED");
                        }

                        var existing = DecryptMedicalHistoryEntryRow(context.TenantId, session.KeyScope, row);
                        var replacement = MedicalHistoryEntry.CreateCorrection(
                            Guid.CreateVersion7(),
                            clinicalRecordId,
                            existing.Id,
                            category,
                            description,
                            source,
                            correctionReason,
                            utcNow,
                            context.ActorAccountId);

                        existing.MarkSuperseded(replacement.Id, utcNow, context.ActorAccountId);
                        row.SupersededById = existing.SupersededById;
                        row.SupersededAtUtc = existing.SupersededAt;
                        row.SupersededBy = existing.SupersededBy;

                        session.DbContext.MedicalHistoryEntries.Add(EncryptMedicalHistoryEntryForInsert(context.TenantId, writeKey, replacement));
                        session.DbContext.ClinicalAuditEvents.Add(EfClinicalAuditWriter.ToRow(auditFactory(replacement)));
                        await session.DbContext.SaveChangesAsync(txCt);

                        return (existing, replacement);
                    },
                    ct);
            },
            cancellationToken);
    }

    private ClinicalHistoryBloodTypeChangeRow EncryptBloodTypeChangeForInsert(
        Guid tenantId,
        TenantKeyMaterial writeKey,
        ClinicalHistoryBloodTypeChange change)
    {
        var rowId = change.Id;
        const string rt = ClinicalEncryptedFields.ClinicalHistoryBloodTypeChangeRecordType;

        return new ClinicalHistoryBloodTypeChangeRow
        {
            Id = rowId,
            ClinicalRecordId = change.ClinicalRecordId,
            PreviousBloodTypeCipher = fieldProtector.EncryptOptionalValue(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.ClinicalHistoryBloodTypeChange.PreviousBloodType, change.PreviousBloodType, ClinicalFieldSerializer.SerializeBloodType),
            NewBloodTypeCipher = fieldProtector.EncryptOptionalValue(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.ClinicalHistoryBloodTypeChange.NewBloodType, change.NewBloodType, ClinicalFieldSerializer.SerializeBloodType),
            PreviousSourceCipher = fieldProtector.EncryptOptionalValue(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.ClinicalHistoryBloodTypeChange.PreviousSource, change.PreviousSource, ClinicalFieldSerializer.SerializeInformationSource),
            SourceCipher = fieldProtector.EncryptRequired(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.ClinicalHistoryBloodTypeChange.Source, change.Source, ClinicalFieldSerializer.SerializeInformationSource),
            ReasonCipher = fieldProtector.EncryptOptional(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.ClinicalHistoryBloodTypeChange.Reason, change.Reason, ClinicalFieldSerializer.SerializeUtf8),
            ChangedAtUtc = change.ChangedAtUtc,
            ChangedByAccountId = change.ChangedByAccountId
        };
    }

    private ClinicalHistoryBloodTypeChange DecryptBloodTypeChangeRow(
        Guid tenantId,
        TenantKeyScope keyScope,
        ClinicalHistoryBloodTypeChangeRow row)
    {
        var rowId = row.Id;
        const string rt = ClinicalEncryptedFields.ClinicalHistoryBloodTypeChangeRecordType;

        var prev = fieldProtector.DecryptOptionalValue(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.ClinicalHistoryBloodTypeChange.PreviousBloodType, row.PreviousBloodTypeCipher, ClinicalFieldSerializer.DeserializeBloodType);
        var next = fieldProtector.DecryptOptionalValue(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.ClinicalHistoryBloodTypeChange.NewBloodType, row.NewBloodTypeCipher, ClinicalFieldSerializer.DeserializeBloodType);
        var prevSource = fieldProtector.DecryptOptionalValue(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.ClinicalHistoryBloodTypeChange.PreviousSource, row.PreviousSourceCipher, ClinicalFieldSerializer.DeserializeInformationSource);
        var source = fieldProtector.DecryptRequired(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.ClinicalHistoryBloodTypeChange.Source, row.SourceCipher, ClinicalFieldSerializer.DeserializeInformationSource);
        var reason = fieldProtector.DecryptOptional(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.ClinicalHistoryBloodTypeChange.Reason, row.ReasonCipher, ClinicalFieldSerializer.DeserializeUtf8);

        return ClinicalHistoryBloodTypeChange.Rehydrate(
            row.Id,
            row.ClinicalRecordId,
            prev,
            next,
            prevSource,
            source,
            reason,
            row.ChangedAtUtc,
            row.ChangedByAccountId);
    }
}
