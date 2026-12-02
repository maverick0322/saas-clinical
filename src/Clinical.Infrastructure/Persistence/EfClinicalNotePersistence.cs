using Clinical.Application.Authorization;
using Clinical.Application.Common;
using Clinical.Domain.Notes;
using Clinical.Infrastructure.Persistence.Records;
using Clinical.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Clinical.Infrastructure.Persistence;

internal sealed class EfClinicalNotePersistence(
    TenantDatabaseSessionFactory sessionFactory,
    ClinicalFieldProtector fieldProtector,
    ILogger<EfClinicalNotePersistence> logger) : IClinicalNotePersistence
{
    private const string ConcurrencyMessage = "Clinical note was modified concurrently.";

    public async Task<ClinicalNote> CreateDraftAsync(
        Guid tenantId,
        Guid encounterId,
        Guid authorAccountId,
        ClinicalPatientAccessScope accessScope,
        ClinicalNote note,
        ClinicalAuditEvent auditEvent,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(accessScope);
        ArgumentNullException.ThrowIfNull(note);
        ArgumentNullException.ThrowIfNull(auditEvent);

        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            tenantId,
            "create clinical note draft",
            ConcurrencyMessage,
            "Failed to create clinical note draft.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, ct);
                var writeKey = session.KeyScope.GetWriteKey();
                return await ClinicalTransactionExecutor.ExecuteWriteTransactionAsync(
                    session.DbContext,
                    tenantId,
                    "create clinical note draft",
                    ConcurrencyMessage,
                    "Failed to create clinical note draft.",
                    logger,
                    async txCt =>
                    {
                        var encounter = await session.DbContext.ClinicalEncounters
                            .AsNoTracking()
                            .Where(e => e.Id == encounterId)
                            .Select(e => new { e.Id, e.ClinicalRecordId, e.SpecialistAccountId })
                            .SingleOrDefaultAsync(txCt)
                            ?? throw ClinicalAccessScopeQueries.ResourceNotFound();

                        await ClinicalAccessScopeQueries.LockClinicalRecordByIdAsync(session.DbContext, encounter.ClinicalRecordId, txCt);
                        await ClinicalAccessScopeQueries.EnsureClinicalRecordAccessAsync(session.DbContext, encounter.ClinicalRecordId, accessScope, txCt);

                        if (encounter.SpecialistAccountId != authorAccountId)
                        {
                            throw new ClinicalApplicationException(
                                ClinicalErrorCode.PermissionDenied,
                                "Specialists can only author clinical notes on their own encounters.",
                                "CLINICAL_ENCOUNTER_AUTHOR_MISMATCH");
                        }

                        session.DbContext.ClinicalNotes.Add(EncryptNoteForInsert(tenantId, writeKey, note));
                        session.DbContext.ClinicalAuditEvents.Add(EfClinicalAuditWriter.ToRow(auditEvent));
                        await session.DbContext.SaveChangesAsync(txCt);
                        return note;
                    },
                    ct);
            },
            cancellationToken);
    }

    public async Task<IReadOnlyList<ClinicalNote>?> ListByEncounterAsync(
        Guid tenantId,
        Guid encounterId,
        Guid actorAccountId,
        ClinicalPatientAccessScope accessScope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(accessScope);

        return await ClinicalTransactionExecutor.ExecuteOperationAsync<IReadOnlyList<ClinicalNote>?>(
            tenantId,
            "list clinical notes by encounter",
            ConcurrencyMessage,
            "Failed to list clinical notes.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, ct);
                var encounter = await session.DbContext.ClinicalEncounters
                    .AsNoTracking()
                    .Where(e => e.Id == encounterId)
                    .Select(e => new { e.Id, e.ClinicalRecordId })
                    .SingleOrDefaultAsync(ct);

                if (encounter is null
                    || !await ClinicalAccessScopeQueries.HasClinicalRecordAccessAsync(session.DbContext, encounter.ClinicalRecordId, accessScope, ct))
                {
                    return null;
                }

                // Never expose drafts belonging to other specialists
                var rows = await session.DbContext.ClinicalNotes
                    .AsNoTracking()
                    .Where(n => n.EncounterId == encounterId
                        && (n.Status == "CERRADA" || n.AuthorAccountId == actorAccountId))
                    .OrderBy(n => n.CreatedAtUtc)
                    .ThenBy(n => n.Id)
                    .ToListAsync(ct);

                return rows.Select(r => DecryptNote(tenantId, session.KeyScope, r)).ToArray();
            },
            cancellationToken);
    }

    public async Task<OpenClinicalNotesPage> ListOpenDraftsAsync(
        Guid tenantId,
        Guid authorAccountId,
        ClinicalPatientAccessScope accessScope,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(accessScope);

        if (!accessScope.AllowAllTenantPatients && accessScope.AllowedSpecialistIds.Count == 0)
        {
            return new OpenClinicalNotesPage([], 0, page, pageSize);
        }

        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            tenantId,
            "list open draft clinical notes",
            ConcurrencyMessage,
            "Failed to list open draft clinical notes.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, ct);
                var allowedIds = accessScope.AllowedSpecialistIds.ToArray();

                var query =
                    from n in session.DbContext.ClinicalNotes.AsNoTracking()
                    join e in session.DbContext.ClinicalEncounters.AsNoTracking() on n.EncounterId equals e.Id
                    where n.Status == "BORRADOR"
                        && n.AuthorAccountId == authorAccountId
                        && (accessScope.AllowAllTenantPatients
                            || session.DbContext.PrimarySpecialistAssignments.Any(
                                a => a.ClinicalRecordId == e.ClinicalRecordId
                                    && a.EndedAtUtc == null
                                    && allowedIds.Contains(a.SpecialistAccountId))
                            || session.DbContext.TreatingSpecialistAssignments.Any(
                                t => t.ClinicalRecordId == e.ClinicalRecordId
                                    && t.EndedAtUtc == null
                                    && allowedIds.Contains(t.SpecialistAccountId)))
                    select n;

                var totalCount = await query.CountAsync(ct);
                var rows = await query
                    .OrderByDescending(n => n.CreatedAtUtc)
                    .ThenByDescending(n => n.Id)
                    .Skip((page - 1) * pageSize)
                    .Take(pageSize)
                    .ToListAsync(ct);

                return new OpenClinicalNotesPage(
                    rows.Select(r => DecryptNote(tenantId, session.KeyScope, r)).ToArray(),
                    totalCount,
                    page,
                    pageSize);
            },
            cancellationToken);
    }

    public async Task<ClinicalNoteDetails?> GetByIdAsync(
        Guid tenantId,
        Guid noteId,
        Guid actorAccountId,
        ClinicalPatientAccessScope accessScope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(accessScope);

        return await ClinicalTransactionExecutor.ExecuteOperationAsync<ClinicalNoteDetails?>(
            tenantId,
            "get clinical note",
            ConcurrencyMessage,
            "Failed to retrieve clinical note.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, ct);
                var joined = await (
                    from n in session.DbContext.ClinicalNotes.AsNoTracking()
                    join e in session.DbContext.ClinicalEncounters.AsNoTracking() on n.EncounterId equals e.Id
                    where n.Id == noteId
                    select new { Note = n, e.ClinicalRecordId })
                    .SingleOrDefaultAsync(ct);

                if (joined is null
                    || !await ClinicalAccessScopeQueries.HasClinicalRecordAccessAsync(session.DbContext, joined.ClinicalRecordId, accessScope, ct))
                {
                    return null;
                }

                // Private draft protection: other specialists cannot read drafts
                if (string.Equals(joined.Note.Status, "BORRADOR", StringComparison.Ordinal)
                    && joined.Note.AuthorAccountId != actorAccountId)
                {
                    return null;
                }

                var addendaRows = await session.DbContext.ClinicalNoteAddenda
                    .AsNoTracking()
                    .Where(a => a.ClinicalNoteId == noteId)
                    .OrderBy(a => a.CreatedAtUtc)
                    .ThenBy(a => a.Id)
                    .ToListAsync(ct);

                return new ClinicalNoteDetails(
                    DecryptNote(tenantId, session.KeyScope, joined.Note),
                    addendaRows.Select(a => DecryptAddendum(tenantId, session.KeyScope, a)).ToArray());
            },
            cancellationToken);
    }

    public async Task<ClinicalNote> UpdateDraftAsync(
        Guid tenantId,
        Guid noteId,
        Guid expectedConcurrencyStamp,
        Guid actorAccountId,
        ClinicalPatientAccessScope accessScope,
        string? subjective,
        string? objective,
        string? assessment,
        string? plan,
        DateTimeOffset utcNow,
        ClinicalAuditEvent auditEvent,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(accessScope);
        ArgumentNullException.ThrowIfNull(auditEvent);

        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            tenantId,
            "update clinical note draft",
            ConcurrencyMessage,
            "Failed to update clinical note draft.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, ct);
                var writeKey = session.KeyScope.GetWriteKey();
                return await ClinicalTransactionExecutor.ExecuteWriteTransactionAsync(
                    session.DbContext,
                    tenantId,
                    "update clinical note draft",
                    ConcurrencyMessage,
                    "Failed to update clinical note draft.",
                    logger,
                    async txCt =>
                    {
                        var recordId = await (
                            from n in session.DbContext.ClinicalNotes
                            join e in session.DbContext.ClinicalEncounters on n.EncounterId equals e.Id
                            where n.Id == noteId
                            select e.ClinicalRecordId)
                            .SingleOrDefaultAsync(txCt);

                        if (recordId == Guid.Empty)
                        {
                            throw ClinicalAccessScopeQueries.ResourceNotFound();
                        }

                        await ClinicalAccessScopeQueries.LockClinicalRecordByIdAsync(session.DbContext, recordId, txCt);
                        await ClinicalAccessScopeQueries.EnsureClinicalRecordAccessAsync(session.DbContext, recordId, accessScope, txCt);

                        var row = await session.DbContext.ClinicalNotes
                            .SingleOrDefaultAsync(n => n.Id == noteId, txCt)
                            ?? throw ClinicalAccessScopeQueries.ResourceNotFound();

                        if (string.Equals(row.Status, "BORRADOR", StringComparison.Ordinal) && row.AuthorAccountId != actorAccountId)
                        {
                            throw ClinicalAccessScopeQueries.ResourceNotFound();
                        }

                        if (row.AuthorAccountId != actorAccountId)
                        {
                            throw new ClinicalApplicationException(
                                ClinicalErrorCode.PermissionDenied,
                                "Only the authoring specialist can edit this draft clinical note.",
                                "CLINICAL_NOTE_AUTHOR_MISMATCH");
                        }

                        if (row.ConcurrencyStamp != expectedConcurrencyStamp)
                        {
                            throw new ClinicalApplicationException(
                                ClinicalErrorCode.ConcurrencyConflict,
                                ConcurrencyMessage,
                                "CLINICAL_NOTE_CONCURRENCY_CONFLICT");
                        }

                        var domain = DecryptNote(tenantId, session.KeyScope, row);
                        domain.UpdateDraft(subjective, objective, assessment, plan, utcNow, actorAccountId, Guid.CreateVersion7());

                        session.DbContext.Entry(row).Property(x => x.ConcurrencyStamp).OriginalValue = expectedConcurrencyStamp;
                        SyncUpdatedNoteRow(tenantId, writeKey, domain, row);

                        session.DbContext.ClinicalAuditEvents.Add(EfClinicalAuditWriter.ToRow(auditEvent));
                        await session.DbContext.SaveChangesAsync(txCt);
                        return domain;
                    },
                    ct);
            },
            cancellationToken);
    }

    public async Task<ClinicalNote> CloseAsync(
        Guid tenantId,
        Guid noteId,
        Guid expectedConcurrencyStamp,
        Guid actorAccountId,
        ClinicalPatientAccessScope accessScope,
        DateTimeOffset utcNow,
        ClinicalAuditEvent auditEvent,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(accessScope);
        ArgumentNullException.ThrowIfNull(auditEvent);

        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            tenantId,
            "close clinical note",
            ConcurrencyMessage,
            "Failed to close clinical note.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, ct);
                return await ClinicalTransactionExecutor.ExecuteWriteTransactionAsync(
                    session.DbContext,
                    tenantId,
                    "close clinical note",
                    ConcurrencyMessage,
                    "Failed to close clinical note.",
                    logger,
                    async txCt =>
                    {
                        var recordId = await (
                            from n in session.DbContext.ClinicalNotes
                            join e in session.DbContext.ClinicalEncounters on n.EncounterId equals e.Id
                            where n.Id == noteId
                            select e.ClinicalRecordId)
                            .SingleOrDefaultAsync(txCt);

                        if (recordId == Guid.Empty)
                        {
                            throw ClinicalAccessScopeQueries.ResourceNotFound();
                        }

                        await ClinicalAccessScopeQueries.LockClinicalRecordByIdAsync(session.DbContext, recordId, txCt);
                        await ClinicalAccessScopeQueries.EnsureClinicalRecordAccessAsync(session.DbContext, recordId, accessScope, txCt);

                        var row = await session.DbContext.ClinicalNotes
                            .SingleOrDefaultAsync(n => n.Id == noteId, txCt)
                            ?? throw ClinicalAccessScopeQueries.ResourceNotFound();

                        if (string.Equals(row.Status, "BORRADOR", StringComparison.Ordinal) && row.AuthorAccountId != actorAccountId)
                        {
                            throw ClinicalAccessScopeQueries.ResourceNotFound();
                        }

                        if (row.AuthorAccountId != actorAccountId)
                        {
                            throw new ClinicalApplicationException(
                                ClinicalErrorCode.PermissionDenied,
                                "Only the authoring specialist can close this draft clinical note.",
                                "CLINICAL_NOTE_AUTHOR_MISMATCH");
                        }

                        if (row.ConcurrencyStamp != expectedConcurrencyStamp)
                        {
                            throw new ClinicalApplicationException(
                                ClinicalErrorCode.ConcurrencyConflict,
                                ConcurrencyMessage,
                                "CLINICAL_NOTE_CONCURRENCY_CONFLICT");
                        }

                        var domain = DecryptNote(tenantId, session.KeyScope, row);
                        domain.Close(utcNow, actorAccountId, Guid.CreateVersion7());

                        session.DbContext.Entry(row).Property(x => x.ConcurrencyStamp).OriginalValue = expectedConcurrencyStamp;
                        row.Status = MapStatusToDb(domain.Status);
                        row.ClosedAtUtc = domain.ClosedAtUtc;
                        row.UpdatedAtUtc = domain.UpdatedAtUtc;
                        row.ConcurrencyStamp = domain.ConcurrencyStamp;

                        session.DbContext.ClinicalAuditEvents.Add(EfClinicalAuditWriter.ToRow(auditEvent));
                        await session.DbContext.SaveChangesAsync(txCt);
                        return domain;
                    },
                    ct);
            },
            cancellationToken);
    }

    public async Task<ClinicalNoteAddendum> AddAddendumAsync(
        Guid tenantId,
        Guid noteId,
        Guid authorAccountId,
        ClinicalPatientAccessScope accessScope,
        DateTimeOffset utcNow,
        string reason,
        string content,
        Func<ClinicalNoteAddendum, ClinicalAuditEvent> auditFactory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(accessScope);
        ArgumentNullException.ThrowIfNull(auditFactory);

        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            tenantId,
            "add clinical note addendum",
            ConcurrencyMessage,
            "Failed to add clinical note addendum.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, ct);
                var writeKey = session.KeyScope.GetWriteKey();
                return await ClinicalTransactionExecutor.ExecuteWriteTransactionAsync(
                    session.DbContext,
                    tenantId,
                    "add clinical note addendum",
                    ConcurrencyMessage,
                    "Failed to add clinical note addendum.",
                    logger,
                    async txCt =>
                    {
                        var recordId = await (
                            from n in session.DbContext.ClinicalNotes
                            join e in session.DbContext.ClinicalEncounters on n.EncounterId equals e.Id
                            where n.Id == noteId
                            select e.ClinicalRecordId)
                            .SingleOrDefaultAsync(txCt);

                        if (recordId == Guid.Empty)
                        {
                            throw ClinicalAccessScopeQueries.ResourceNotFound();
                        }

                        await ClinicalAccessScopeQueries.LockClinicalRecordByIdAsync(session.DbContext, recordId, txCt);
                        await ClinicalAccessScopeQueries.EnsureClinicalRecordAccessAsync(session.DbContext, recordId, accessScope, txCt);

                        var row = await session.DbContext.ClinicalNotes
                            .SingleOrDefaultAsync(n => n.Id == noteId, txCt)
                            ?? throw ClinicalAccessScopeQueries.ResourceNotFound();

                        if (string.Equals(row.Status, "BORRADOR", StringComparison.Ordinal) && row.AuthorAccountId != authorAccountId)
                        {
                            throw ClinicalAccessScopeQueries.ResourceNotFound();
                        }

                        if (row.AuthorAccountId != authorAccountId)
                        {
                            throw new ClinicalApplicationException(
                                ClinicalErrorCode.PermissionDenied,
                                "Only the authoring specialist can add an addendum to this closed note.",
                                "CLINICAL_NOTE_AUTHOR_MISMATCH");
                        }

                        if (!string.Equals(row.Status, "CERRADA", StringComparison.Ordinal))
                        {
                            throw new ClinicalApplicationException(
                                ClinicalErrorCode.BusinessRuleConflict,
                                "Addenda can only be added to closed clinical notes.",
                                "CLINICAL_NOTE_NOT_CLOSED");
                        }

                        var addendum = ClinicalNoteAddendum.Create(
                            Guid.CreateVersion7(),
                            noteId,
                            authorAccountId,
                            utcNow,
                            reason,
                            content);

                        session.DbContext.ClinicalNoteAddenda.Add(EncryptAddendumForInsert(tenantId, writeKey, addendum));
                        session.DbContext.ClinicalAuditEvents.Add(EfClinicalAuditWriter.ToRow(auditFactory(addendum)));
                        await session.DbContext.SaveChangesAsync(txCt);
                        return addendum;
                    },
                    ct);
            },
            cancellationToken);
    }

    private ClinicalNoteRow EncryptNoteForInsert(Guid tenantId, TenantKeyMaterial writeKey, ClinicalNote n)
    {
        var rowId = n.Id;
        const string rt = ClinicalEncryptedFields.ClinicalNoteRecordType;

        return new ClinicalNoteRow
        {
            Id = rowId,
            EncounterId = n.EncounterId,
            AuthorAccountId = n.AuthorAccountId,
            SubjectiveCipher = fieldProtector.EncryptOptional(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.ClinicalNote.Subjective, n.Subjective, ClinicalFieldSerializer.SerializeUtf8),
            ObjectiveCipher = fieldProtector.EncryptOptional(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.ClinicalNote.Objective, n.Objective, ClinicalFieldSerializer.SerializeUtf8),
            AssessmentCipher = fieldProtector.EncryptOptional(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.ClinicalNote.Assessment, n.Assessment, ClinicalFieldSerializer.SerializeUtf8),
            PlanCipher = fieldProtector.EncryptOptional(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.ClinicalNote.Plan, n.Plan, ClinicalFieldSerializer.SerializeUtf8),
            Status = MapStatusToDb(n.Status),
            CreatedAtUtc = n.CreatedAtUtc,
            UpdatedAtUtc = n.UpdatedAtUtc,
            ClosedAtUtc = n.ClosedAtUtc,
            ConcurrencyStamp = n.ConcurrencyStamp
        };
    }

    private void SyncUpdatedNoteRow(Guid tenantId, TenantKeyMaterial writeKey, ClinicalNote n, ClinicalNoteRow row)
    {
        var rowId = n.Id;
        const string rt = ClinicalEncryptedFields.ClinicalNoteRecordType;

        row.SubjectiveCipher = fieldProtector.EncryptOptional(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.ClinicalNote.Subjective, n.Subjective, ClinicalFieldSerializer.SerializeUtf8);
        row.ObjectiveCipher = fieldProtector.EncryptOptional(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.ClinicalNote.Objective, n.Objective, ClinicalFieldSerializer.SerializeUtf8);
        row.AssessmentCipher = fieldProtector.EncryptOptional(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.ClinicalNote.Assessment, n.Assessment, ClinicalFieldSerializer.SerializeUtf8);
        row.PlanCipher = fieldProtector.EncryptOptional(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.ClinicalNote.Plan, n.Plan, ClinicalFieldSerializer.SerializeUtf8);
        row.UpdatedAtUtc = n.UpdatedAtUtc;
        row.ConcurrencyStamp = n.ConcurrencyStamp;
    }

    private ClinicalNote DecryptNote(Guid tenantId, TenantKeyScope keyScope, ClinicalNoteRow row)
    {
        var rowId = row.Id;
        const string rt = ClinicalEncryptedFields.ClinicalNoteRecordType;

        var subj = fieldProtector.DecryptOptional(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.ClinicalNote.Subjective, row.SubjectiveCipher, ClinicalFieldSerializer.DeserializeUtf8);
        var obj = fieldProtector.DecryptOptional(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.ClinicalNote.Objective, row.ObjectiveCipher, ClinicalFieldSerializer.DeserializeUtf8);
        var assess = fieldProtector.DecryptOptional(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.ClinicalNote.Assessment, row.AssessmentCipher, ClinicalFieldSerializer.DeserializeUtf8);
        var plan = fieldProtector.DecryptOptional(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.ClinicalNote.Plan, row.PlanCipher, ClinicalFieldSerializer.DeserializeUtf8);

        return ClinicalNote.Rehydrate(
            row.Id,
            row.EncounterId,
            row.AuthorAccountId,
            subj,
            obj,
            assess,
            plan,
            MapStatusFromDb(row.Status),
            row.CreatedAtUtc,
            row.UpdatedAtUtc,
            row.ClosedAtUtc,
            row.ConcurrencyStamp);
    }

    private ClinicalNoteAddendumRow EncryptAddendumForInsert(Guid tenantId, TenantKeyMaterial writeKey, ClinicalNoteAddendum a)
    {
        var rowId = a.Id;
        const string rt = ClinicalEncryptedFields.ClinicalNoteAddendumRecordType;

        return new ClinicalNoteAddendumRow
        {
            Id = rowId,
            ClinicalNoteId = a.ClinicalNoteId,
            AuthorAccountId = a.AuthorAccountId,
            CreatedAtUtc = a.CreatedAtUtc,
            ReasonCipher = fieldProtector.EncryptRequired(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.ClinicalNoteAddendum.Reason, a.Reason, ClinicalFieldSerializer.SerializeUtf8),
            ContentCipher = fieldProtector.EncryptRequired(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.ClinicalNoteAddendum.Content, a.Content, ClinicalFieldSerializer.SerializeUtf8)
        };
    }

    private ClinicalNoteAddendum DecryptAddendum(Guid tenantId, TenantKeyScope keyScope, ClinicalNoteAddendumRow row)
    {
        var rowId = row.Id;
        const string rt = ClinicalEncryptedFields.ClinicalNoteAddendumRecordType;

        var reason = fieldProtector.DecryptRequired(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.ClinicalNoteAddendum.Reason, row.ReasonCipher, ClinicalFieldSerializer.DeserializeUtf8);
        var content = fieldProtector.DecryptRequired(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.ClinicalNoteAddendum.Content, row.ContentCipher, ClinicalFieldSerializer.DeserializeUtf8);

        return ClinicalNoteAddendum.Rehydrate(row.Id, row.ClinicalNoteId, row.AuthorAccountId, row.CreatedAtUtc, reason, content);
    }

    private static string MapStatusToDb(ClinicalNoteStatus status) =>
        status switch
        {
            ClinicalNoteStatus.Draft => "BORRADOR",
            ClinicalNoteStatus.Closed => "CERRADA",
            _ => throw new ArgumentOutOfRangeException(nameof(status))
        };

    private static ClinicalNoteStatus MapStatusFromDb(string status) =>
        status switch
        {
            "BORRADOR" => ClinicalNoteStatus.Draft,
            "CERRADA" => ClinicalNoteStatus.Closed,
            _ => throw new InvalidOperationException($"Unsupported clinical note status '{status}'.")
        };
}
