using System.Text.Json;
using Clinical.Application.Authorization;
using Clinical.Application.Common;
using Clinical.Domain.Preparations;
using Clinical.Infrastructure.Persistence.Records;
using Clinical.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Clinical.Infrastructure.Persistence;

internal sealed class EfPatientPreparationPersistence(
    TenantDatabaseSessionFactory sessionFactory,
    ClinicalFieldProtector fieldProtector,
    ILogger<EfPatientPreparationPersistence> logger) : IPatientPreparationPersistence
{
    private const string ConcurrencyMessage = "Patient preparation was modified concurrently.";

    public async Task<PatientPreparation> CreateAsync(
        Guid tenantId,
        Guid clinicalRecordId,
        ClinicalPatientAccessScope accessScope,
        PatientPreparation preparation,
        ClinicalAuditEvent auditEvent,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(accessScope);
        ArgumentNullException.ThrowIfNull(preparation);
        ArgumentNullException.ThrowIfNull(auditEvent);

        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            tenantId,
            "create patient preparation",
            ConcurrencyMessage,
            "Failed to create patient preparation.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, ct);
                var writeKey = session.KeyScope.GetWriteKey();
                return await ClinicalTransactionExecutor.ExecuteWriteTransactionAsync(
                    session.DbContext,
                    tenantId,
                    "create patient preparation",
                    ConcurrencyMessage,
                    "Failed to create patient preparation.",
                    logger,
                    async txCt =>
                    {
                        await ClinicalAccessScopeQueries.LockClinicalRecordByIdAsync(session.DbContext, clinicalRecordId, txCt);
                        await ClinicalAccessScopeQueries.EnsureClinicalRecordAccessAsync(session.DbContext, clinicalRecordId, accessScope, txCt);

                        session.DbContext.PatientPreparations.Add(EncryptForInsert(tenantId, writeKey, preparation));
                        session.DbContext.ClinicalAuditEvents.Add(EfClinicalAuditWriter.ToRow(auditEvent));
                        await session.DbContext.SaveChangesAsync(txCt);

                        return preparation;
                    },
                    ct);
            },
            cancellationToken);
    }

    public async Task<PatientPreparationPage?> ListByRecordAsync(
        Guid tenantId,
        Guid clinicalRecordId,
        ClinicalPatientAccessScope accessScope,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(accessScope);

        return await ClinicalTransactionExecutor.ExecuteOperationAsync<PatientPreparationPage?>(
            tenantId,
            "list patient preparations",
            ConcurrencyMessage,
            "Failed to list patient preparations.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, ct);
                var exists = await session.DbContext.ClinicalRecords.AsNoTracking().AnyAsync(r => r.Id == clinicalRecordId, ct);
                if (!exists || !await ClinicalAccessScopeQueries.HasClinicalRecordAccessAsync(session.DbContext, clinicalRecordId, accessScope, ct))
                {
                    return null;
                }

                var query = session.DbContext.PatientPreparations
                    .AsNoTracking()
                    .Where(p => p.ClinicalRecordId == clinicalRecordId);

                var totalCount = await query.CountAsync(ct);
                var rows = await query
                    .OrderByDescending(p => p.CreatedAtUtc)
                    .ThenByDescending(p => p.Id)
                    .Skip((page - 1) * pageSize)
                    .Take(pageSize)
                    .ToListAsync(ct);

                var items = rows.Select(r => DecryptPreparation(tenantId, session.KeyScope, r)).ToArray();
                return new PatientPreparationPage(items, totalCount, page, pageSize);
            },
            cancellationToken);
    }

    public async Task<PatientPreparationDetails?> GetByIdAsync(
        Guid tenantId,
        Guid preparationId,
        ClinicalPatientAccessScope accessScope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(accessScope);

        return await ClinicalTransactionExecutor.ExecuteOperationAsync<PatientPreparationDetails?>(
            tenantId,
            "get patient preparation",
            ConcurrencyMessage,
            "Failed to retrieve patient preparation.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, ct);
                var row = await session.DbContext.PatientPreparations
                    .AsNoTracking()
                    .SingleOrDefaultAsync(p => p.Id == preparationId, ct);

                if (row is null || !await ClinicalAccessScopeQueries.HasClinicalRecordAccessAsync(session.DbContext, row.ClinicalRecordId, accessScope, ct))
                {
                    return null;
                }

                var addendaRows = await session.DbContext.PatientPreparationAddenda
                    .AsNoTracking()
                    .Where(a => a.PatientPreparationId == preparationId)
                    .OrderBy(a => a.CreatedAtUtc)
                    .ThenBy(a => a.Id)
                    .ToListAsync(ct);

                return new PatientPreparationDetails(
                    DecryptPreparation(tenantId, session.KeyScope, row),
                    addendaRows.Select(a => DecryptAddendum(tenantId, session.KeyScope, a)).ToArray());
            },
            cancellationToken);
    }

    public async Task<PatientPreparation> UpdatePendingAsync(
        Guid tenantId,
        Guid preparationId,
        Guid expectedConcurrencyStamp,
        ClinicalPatientAccessScope accessScope,
        string? preliminaryNotes,
        PreparationMeasurements? measurements,
        DateTimeOffset utcNow,
        Guid actorAccountId,
        ClinicalAuditEvent auditEvent,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(accessScope);
        ArgumentNullException.ThrowIfNull(auditEvent);

        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            tenantId,
            "update patient preparation",
            ConcurrencyMessage,
            "Failed to update patient preparation.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, ct);
                var writeKey = session.KeyScope.GetWriteKey();
                return await ClinicalTransactionExecutor.ExecuteWriteTransactionAsync(
                    session.DbContext,
                    tenantId,
                    "update patient preparation",
                    ConcurrencyMessage,
                    "Failed to update patient preparation.",
                    logger,
                    async txCt =>
                    {
                        var recordId = await session.DbContext.PatientPreparations
                            .Where(p => p.Id == preparationId)
                            .Select(p => p.ClinicalRecordId)
                            .SingleOrDefaultAsync(txCt);

                        if (recordId == Guid.Empty)
                        {
                            throw ClinicalAccessScopeQueries.ResourceNotFound();
                        }

                        await ClinicalAccessScopeQueries.LockClinicalRecordByIdAsync(session.DbContext, recordId, txCt);
                        await ClinicalAccessScopeQueries.EnsureClinicalRecordAccessAsync(session.DbContext, recordId, accessScope, txCt);

                        var row = await session.DbContext.PatientPreparations
                            .SingleOrDefaultAsync(p => p.Id == preparationId, txCt)
                            ?? throw ClinicalAccessScopeQueries.ResourceNotFound();

                        if (row.ConcurrencyStamp != expectedConcurrencyStamp)
                        {
                            throw new ClinicalApplicationException(
                                ClinicalErrorCode.ConcurrencyConflict,
                                ConcurrencyMessage,
                                "CLINICAL_PREPARATION_CONCURRENCY_CONFLICT");
                        }

                        var domain = DecryptPreparation(tenantId, session.KeyScope, row);
                        domain.UpdatePreliminary(preliminaryNotes, measurements, utcNow, actorAccountId, Guid.CreateVersion7());

                        session.DbContext.Entry(row).Property(x => x.ConcurrencyStamp).OriginalValue = expectedConcurrencyStamp;
                        SyncUpdatedRow(tenantId, writeKey, domain, row);

                        session.DbContext.ClinicalAuditEvents.Add(EfClinicalAuditWriter.ToRow(auditEvent));
                        await session.DbContext.SaveChangesAsync(txCt);
                        return domain;
                    },
                    ct);
            },
            cancellationToken);
    }

    public async Task<PatientPreparation> ReviewAndLinkToEncounterAsync(
        Guid tenantId,
        Guid preparationId,
        Guid encounterId,
        Guid expectedConcurrencyStamp,
        Guid reviewerAccountId,
        ClinicalPatientAccessScope accessScope,
        DateTimeOffset utcNow,
        ClinicalAuditEvent auditEvent,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(accessScope);
        ArgumentNullException.ThrowIfNull(auditEvent);

        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            tenantId,
            "review patient preparation",
            ConcurrencyMessage,
            "Failed to review patient preparation.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, ct);
                return await ClinicalTransactionExecutor.ExecuteWriteTransactionAsync(
                    session.DbContext,
                    tenantId,
                    "review patient preparation",
                    ConcurrencyMessage,
                    "Failed to review patient preparation.",
                    logger,
                    async txCt =>
                    {
                        var recordId = await session.DbContext.PatientPreparations
                            .Where(p => p.Id == preparationId)
                            .Select(p => p.ClinicalRecordId)
                            .SingleOrDefaultAsync(txCt);

                        if (recordId == Guid.Empty)
                        {
                            throw ClinicalAccessScopeQueries.ResourceNotFound();
                        }

                        await ClinicalAccessScopeQueries.LockClinicalRecordByIdAsync(session.DbContext, recordId, txCt);
                        await ClinicalAccessScopeQueries.EnsureClinicalRecordAccessAsync(session.DbContext, recordId, accessScope, txCt);

                        var prepRow = await session.DbContext.PatientPreparations
                            .SingleOrDefaultAsync(p => p.Id == preparationId && p.ClinicalRecordId == recordId, txCt)
                            ?? throw ClinicalAccessScopeQueries.ResourceNotFound();

                        var encounterRow = await session.DbContext.ClinicalEncounters
                            .AsNoTracking()
                            .SingleOrDefaultAsync(e => e.Id == encounterId && e.ClinicalRecordId == recordId, txCt)
                            ?? throw ClinicalAccessScopeQueries.ResourceNotFound();

                        if (encounterRow.SpecialistAccountId != reviewerAccountId)
                        {
                            throw new ClinicalApplicationException(
                                ClinicalErrorCode.PermissionDenied,
                                "Only the authoring specialist of the active encounter can review this preparation.",
                                "CLINICAL_ENCOUNTER_AUTHOR_MISMATCH");
                        }

                        if (!string.Equals(encounterRow.Status, "EN_CURSO", StringComparison.Ordinal))
                        {
                            throw new ClinicalApplicationException(
                                ClinicalErrorCode.BusinessRuleConflict,
                                "Cannot review a preparation onto a finalized clinical encounter.",
                                "ENCOUNTER_ALREADY_FINALIZED");
                        }

                        var encounterAlreadyLinked = await session.DbContext.PatientPreparations
                            .AsNoTracking()
                            .AnyAsync(p => p.EncounterId == encounterId && p.Id != preparationId, txCt);
                        if (encounterAlreadyLinked)
                        {
                            throw new ClinicalApplicationException(
                                ClinicalErrorCode.BusinessRuleConflict,
                                "This clinical encounter already has a linked patient preparation.",
                                "CLINICAL_ENCOUNTER_ALREADY_HAS_PREPARATION");
                        }

                        var reviewed = ApplyReviewUnderLock(
                            session.DbContext,
                            fieldProtector,
                            tenantId,
                            session.KeyScope,
                            prepRow,
                            encounterId,
                            expectedConcurrencyStamp,
                            utcNow,
                            reviewerAccountId);

                        session.DbContext.ClinicalAuditEvents.Add(EfClinicalAuditWriter.ToRow(auditEvent));
                        await session.DbContext.SaveChangesAsync(txCt);
                        return reviewed;
                    },
                    ct);
            },
            cancellationToken);
    }

    public async Task<PatientPreparationAddendum> AddAddendumAsync(
        Guid tenantId,
        Guid preparationId,
        ClinicalPatientAccessScope accessScope,
        DateTimeOffset utcNow,
        Guid authorAccountId,
        string reason,
        string content,
        Func<PatientPreparationAddendum, ClinicalAuditEvent> auditFactory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(accessScope);
        ArgumentNullException.ThrowIfNull(auditFactory);

        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            tenantId,
            "add patient preparation addendum",
            ConcurrencyMessage,
            "Failed to add patient preparation addendum.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, ct);
                var writeKey = session.KeyScope.GetWriteKey();
                return await ClinicalTransactionExecutor.ExecuteWriteTransactionAsync(
                    session.DbContext,
                    tenantId,
                    "add patient preparation addendum",
                    ConcurrencyMessage,
                    "Failed to add patient preparation addendum.",
                    logger,
                    async txCt =>
                    {
                        var recordId = await session.DbContext.PatientPreparations
                            .Where(p => p.Id == preparationId)
                            .Select(p => p.ClinicalRecordId)
                            .SingleOrDefaultAsync(txCt);

                        if (recordId == Guid.Empty)
                        {
                            throw ClinicalAccessScopeQueries.ResourceNotFound();
                        }

                        await ClinicalAccessScopeQueries.LockClinicalRecordByIdAsync(session.DbContext, recordId, txCt);
                        await ClinicalAccessScopeQueries.EnsureClinicalRecordAccessAsync(session.DbContext, recordId, accessScope, txCt);

                        var row = await session.DbContext.PatientPreparations
                            .SingleOrDefaultAsync(p => p.Id == preparationId, txCt)
                            ?? throw ClinicalAccessScopeQueries.ResourceNotFound();

                        if (!string.Equals(row.Status, "REVISADA", StringComparison.Ordinal))
                        {
                            throw new ClinicalApplicationException(
                                ClinicalErrorCode.BusinessRuleConflict,
                                "Addenda can only be added to a reviewed preparation.",
                                "CLINICAL_PREPARATION_NOT_REVIEWED");
                        }

                        var addendum = PatientPreparationAddendum.Create(
                            Guid.CreateVersion7(),
                            preparationId,
                            authorAccountId,
                            utcNow,
                            reason,
                            content);

                        session.DbContext.PatientPreparationAddenda.Add(EncryptAddendumForInsert(tenantId, writeKey, addendum));
                        session.DbContext.ClinicalAuditEvents.Add(EfClinicalAuditWriter.ToRow(auditFactory(addendum)));
                        await session.DbContext.SaveChangesAsync(txCt);
                        return addendum;
                    },
                    ct);
            },
            cancellationToken);
    }

    internal static string MapStatusToDb(PreparationStatus status) =>
        status switch
        {
            PreparationStatus.PendingReview => "PENDIENTE_REVISION",
            PreparationStatus.Reviewed => "REVISADA",
            _ => throw new ArgumentOutOfRangeException(nameof(status))
        };

    internal static PreparationStatus MapStatusFromDb(string status) =>
        status switch
        {
            "PENDIENTE_REVISION" => PreparationStatus.PendingReview,
            "REVISADA" => PreparationStatus.Reviewed,
            _ => throw new InvalidOperationException($"Unsupported preparation status '{status}'.")
        };

    internal PatientPreparation DecryptPreparation(Guid tenantId, TenantKeyScope keyScope, PatientPreparationRow row) =>
        DecryptPreparation(fieldProtector, tenantId, keyScope, row);

    internal static PatientPreparation DecryptPreparation(
        ClinicalFieldProtector protector,
        Guid tenantId,
        TenantKeyScope keyScope,
        PatientPreparationRow row)
    {
        var rowId = row.Id;
        const string rt = ClinicalEncryptedFields.PatientPreparationRecordType;

        var notes = protector.DecryptOptional(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.PatientPreparation.PreliminaryNotes, row.PreliminaryNotesCipher, ClinicalFieldSerializer.DeserializeUtf8);
        var measurements = protector.DecryptRequired(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.PatientPreparation.Measurements, row.MeasurementsCipher, DeserializeMeasurements);

        return PatientPreparation.Rehydrate(
            row.Id,
            row.ClinicalRecordId,
            row.EncounterId,
            MapStatusFromDb(row.Status),
            notes,
            measurements,
            row.CreatedAtUtc,
            row.CreatedByAccountId,
            row.UpdatedAtUtc,
            row.UpdatedByAccountId,
            row.ReviewedAtUtc,
            row.ReviewedByAccountId,
            row.ConcurrencyStamp);
    }

    internal static PatientPreparation ApplyReviewUnderLock(
        ClinicalDbContext dbContext,
        ClinicalFieldProtector protector,
        Guid tenantId,
        TenantKeyScope keyScope,
        PatientPreparationRow prepRow,
        Guid encounterId,
        Guid expectedConcurrencyStamp,
        DateTimeOffset utcNow,
        Guid reviewerAccountId)
    {
        if (!string.Equals(prepRow.Status, "PENDIENTE_REVISION", StringComparison.Ordinal) || prepRow.EncounterId.HasValue)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.BusinessRuleConflict,
                "Patient preparation has already been reviewed or linked to an encounter.",
                "PREPARATION_ALREADY_REVIEWED");
        }

        if (prepRow.ConcurrencyStamp != expectedConcurrencyStamp)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.ConcurrencyConflict,
                ConcurrencyMessage,
                "CLINICAL_PREPARATION_CONCURRENCY_CONFLICT");
        }

        var prepDomain = DecryptPreparation(protector, tenantId, keyScope, prepRow);
        prepDomain.MarkReviewedAndLink(encounterId, utcNow, reviewerAccountId, Guid.CreateVersion7());

        dbContext.Entry(prepRow).Property(x => x.ConcurrencyStamp).OriginalValue = expectedConcurrencyStamp;
        prepRow.Status = MapStatusToDb(prepDomain.Status);
        prepRow.EncounterId = prepDomain.EncounterId;
        prepRow.ReviewedAtUtc = prepDomain.ReviewedAtUtc;
        prepRow.ReviewedByAccountId = prepDomain.ReviewedByAccountId;
        prepRow.ConcurrencyStamp = prepDomain.ConcurrencyStamp;

        return prepDomain;
    }

    private PatientPreparationRow EncryptForInsert(Guid tenantId, TenantKeyMaterial writeKey, PatientPreparation prep)
    {
        var rowId = prep.Id;
        const string rt = ClinicalEncryptedFields.PatientPreparationRecordType;

        return new PatientPreparationRow
        {
            Id = rowId,
            ClinicalRecordId = prep.ClinicalRecordId,
            EncounterId = prep.EncounterId,
            Status = MapStatusToDb(prep.Status),
            PreliminaryNotesCipher = fieldProtector.EncryptOptional(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.PatientPreparation.PreliminaryNotes, prep.PreliminaryNotes, ClinicalFieldSerializer.SerializeUtf8),
            MeasurementsCipher = fieldProtector.EncryptRequired(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.PatientPreparation.Measurements, prep.Measurements, SerializeMeasurements),
            CreatedAtUtc = prep.CreatedAtUtc,
            CreatedByAccountId = prep.CreatedByAccountId,
            UpdatedAtUtc = prep.UpdatedAtUtc,
            UpdatedByAccountId = prep.UpdatedByAccountId,
            ReviewedAtUtc = prep.ReviewedAtUtc,
            ReviewedByAccountId = prep.ReviewedByAccountId,
            ConcurrencyStamp = prep.ConcurrencyStamp
        };
    }

    private void SyncUpdatedRow(Guid tenantId, TenantKeyMaterial writeKey, PatientPreparation prep, PatientPreparationRow row)
    {
        var rowId = prep.Id;
        const string rt = ClinicalEncryptedFields.PatientPreparationRecordType;

        row.Status = MapStatusToDb(prep.Status);
        row.EncounterId = prep.EncounterId;
        row.PreliminaryNotesCipher = fieldProtector.EncryptOptional(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.PatientPreparation.PreliminaryNotes, prep.PreliminaryNotes, ClinicalFieldSerializer.SerializeUtf8);
        row.MeasurementsCipher = fieldProtector.EncryptRequired(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.PatientPreparation.Measurements, prep.Measurements, SerializeMeasurements);
        row.UpdatedAtUtc = prep.UpdatedAtUtc;
        row.UpdatedByAccountId = prep.UpdatedByAccountId;
        row.ReviewedAtUtc = prep.ReviewedAtUtc;
        row.ReviewedByAccountId = prep.ReviewedByAccountId;
        row.ConcurrencyStamp = prep.ConcurrencyStamp;
    }

    private PatientPreparationAddendumRow EncryptAddendumForInsert(Guid tenantId, TenantKeyMaterial writeKey, PatientPreparationAddendum addendum)
    {
        var rowId = addendum.Id;
        const string rt = ClinicalEncryptedFields.PatientPreparationAddendumRecordType;

        return new PatientPreparationAddendumRow
        {
            Id = rowId,
            PatientPreparationId = addendum.PatientPreparationId,
            AuthorAccountId = addendum.AuthorAccountId,
            CreatedAtUtc = addendum.CreatedAtUtc,
            ReasonCipher = fieldProtector.EncryptRequired(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.PatientPreparationAddendum.Reason, addendum.Reason, ClinicalFieldSerializer.SerializeUtf8),
            ContentCipher = fieldProtector.EncryptRequired(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.PatientPreparationAddendum.Content, addendum.Content, ClinicalFieldSerializer.SerializeUtf8)
        };
    }

    private PatientPreparationAddendum DecryptAddendum(Guid tenantId, TenantKeyScope keyScope, PatientPreparationAddendumRow row)
    {
        var rowId = row.Id;
        const string rt = ClinicalEncryptedFields.PatientPreparationAddendumRecordType;

        var reason = fieldProtector.DecryptRequired(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.PatientPreparationAddendum.Reason, row.ReasonCipher, ClinicalFieldSerializer.DeserializeUtf8);
        var content = fieldProtector.DecryptRequired(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.PatientPreparationAddendum.Content, row.ContentCipher, ClinicalFieldSerializer.DeserializeUtf8);

        return PatientPreparationAddendum.Rehydrate(row.Id, row.PatientPreparationId, row.AuthorAccountId, row.CreatedAtUtc, reason, content);
    }

    private static byte[] SerializeMeasurements(PreparationMeasurements value) =>
        JsonSerializer.SerializeToUtf8Bytes(value);

    private static PreparationMeasurements DeserializeMeasurements(byte[] bytes) =>
        JsonSerializer.Deserialize<PreparationMeasurements>(bytes)
        ?? new PreparationMeasurements();
}
