using Clinical.Application.Authorization;
using Clinical.Application.Common;
using Clinical.Domain.Common;
using Clinical.Domain.Encounters;
using Clinical.Domain.Patients;
using Clinical.Domain.Preparations;
using Clinical.Infrastructure.Persistence.Records;
using Clinical.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Clinical.Infrastructure.Persistence;

internal sealed class EfClinicalEncounterPersistence(
    TenantDatabaseSessionFactory sessionFactory,
    ClinicalFieldProtector fieldProtector,
    ILogger<EfClinicalEncounterPersistence> logger) : IClinicalEncounterPersistence
{
    private const string ConcurrencyMessage = "Clinical encounter was modified concurrently.";

    public async Task<Guid?> GetRecordPatientIdAuthorizedAsync(
        Guid tenantId,
        Guid clinicalRecordId,
        ClinicalPatientAccessScope accessScope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(accessScope);

        if (!accessScope.AllowAllTenantPatients && accessScope.AllowedSpecialistIds.Count == 0)
        {
            return null;
        }

        return await ClinicalTransactionExecutor.ExecuteOperationAsync<Guid?>(
            tenantId,
            "resolve clinical record patient",
            ConcurrencyMessage,
            "Failed to resolve clinical record patient.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, ct);
                if (!await ClinicalAccessScopeQueries.HasClinicalRecordAccessAsync(session.DbContext, clinicalRecordId, accessScope, ct))
                {
                    return null;
                }

                var patientId = await session.DbContext.ClinicalRecords
                    .AsNoTracking()
                    .Where(r => r.Id == clinicalRecordId)
                    .Select(r => r.PatientId)
                    .SingleOrDefaultAsync(ct);

                return patientId == Guid.Empty ? null : patientId;
            },
            cancellationToken);
    }

    public async Task<EncounterStartResult> StartAsync(
        Guid tenantId,
        Guid clinicalRecordId,
        ClinicalPatientAccessScope accessScope,
        ClinicalEncounter encounter,
        Guid? preparationIdToReview,
        Guid? expectedPreparationConcurrencyStamp,
        DateTimeOffset utcNow,
        ClinicalAuditEvent auditEvent,
        ClinicalAuditEvent? preparationReviewAuditEvent,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(accessScope);
        ArgumentNullException.ThrowIfNull(encounter);
        ArgumentNullException.ThrowIfNull(auditEvent);

        if (preparationIdToReview.HasValue)
        {
            if (!expectedPreparationConcurrencyStamp.HasValue || expectedPreparationConcurrencyStamp.Value == Guid.Empty)
            {
                throw new ClinicalApplicationException(
                    ClinicalErrorCode.ValidationFailed,
                    "ExpectedPreparationConcurrencyStamp is required when reviewing a preparation.",
                    "CLINICAL_PREPARATION_CONCURRENCY_REQUIRED");
            }

            ArgumentNullException.ThrowIfNull(preparationReviewAuditEvent);
        }

        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            tenantId,
            "start clinical encounter",
            ConcurrencyMessage,
            "Failed to start clinical encounter.",
            logger,
            async txOuterCt =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, txOuterCt);
                var writeKey = session.KeyScope.GetWriteKey();
                return await ClinicalTransactionExecutor.ExecuteWriteTransactionAsync(
                    session.DbContext,
                    tenantId,
                    "start clinical encounter",
                    ConcurrencyMessage,
                    "Failed to start clinical encounter.",
                    logger,
                    async txCt =>
                    {
                        await ClinicalAccessScopeQueries.LockClinicalRecordByIdAsync(session.DbContext, clinicalRecordId, txCt);
                        await ClinicalAccessScopeQueries.EnsureClinicalRecordAccessAsync(session.DbContext, clinicalRecordId, accessScope, txCt);

                        PatientPreparation? reviewedPreparation = null;
                        if (preparationIdToReview.HasValue)
                        {
                            var prepRow = await session.DbContext.PatientPreparations
                                .SingleOrDefaultAsync(
                                    p => p.Id == preparationIdToReview.Value && p.ClinicalRecordId == clinicalRecordId,
                                    txCt)
                                ?? throw ClinicalAccessScopeQueries.ResourceNotFound();

                            reviewedPreparation = EfPatientPreparationPersistence.ApplyReviewUnderLock(
                                session.DbContext,
                                fieldProtector,
                                tenantId,
                                session.KeyScope,
                                prepRow,
                                encounter.Id,
                                expectedPreparationConcurrencyStamp!.Value,
                                utcNow,
                                encounter.SpecialistAccountId);

                            session.DbContext.ClinicalAuditEvents.Add(EfClinicalAuditWriter.ToRow(preparationReviewAuditEvent!));
                        }

                        session.DbContext.ClinicalEncounters.Add(EncryptForInsert(tenantId, writeKey, encounter));
                        session.DbContext.ClinicalAuditEvents.Add(EfClinicalAuditWriter.ToRow(auditEvent));

                        try
                        {
                            await session.DbContext.SaveChangesAsync(txCt);
                        }
                        catch (DbUpdateException ex) when (IsAppointmentUniqueViolation(ex))
                        {
                            throw new ClinicalApplicationException(
                                ClinicalErrorCode.BusinessRuleConflict,
                                "This appointment is already linked to an existing clinical encounter.",
                                ex,
                                "CLINICAL_APPOINTMENT_ALREADY_LINKED");
                        }

                        return new EncounterStartResult(encounter, reviewedPreparation);
                    },
                    txOuterCt);
            },
            cancellationToken);
    }

    private static bool IsAppointmentUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is Npgsql.PostgresException pg &&
        string.Equals(pg.SqlState, Npgsql.PostgresErrorCodes.UniqueViolation, StringComparison.Ordinal) &&
        string.Equals(pg.ConstraintName, "ux_clinical_encounters_appointment_id", StringComparison.Ordinal);

    public async Task<EncounterPage?> ListByRecordAsync(
        Guid tenantId,
        Guid clinicalRecordId,
        ClinicalPatientAccessScope accessScope,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(accessScope);

        return await ClinicalTransactionExecutor.ExecuteOperationAsync<EncounterPage?>(
            tenantId,
            "list clinical encounters",
            ConcurrencyMessage,
            "Failed to list clinical encounters.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, ct);
                var exists = await session.DbContext.ClinicalRecords.AsNoTracking().AnyAsync(r => r.Id == clinicalRecordId, ct);
                if (!exists || !await ClinicalAccessScopeQueries.HasClinicalRecordAccessAsync(session.DbContext, clinicalRecordId, accessScope, ct))
                {
                    return null;
                }

                var query = session.DbContext.ClinicalEncounters
                    .AsNoTracking()
                    .Where(e => e.ClinicalRecordId == clinicalRecordId);

                var totalCount = await query.CountAsync(ct);
                var rows = await query
                    .OrderByDescending(e => e.StartedAtUtc)
                    .ThenByDescending(e => e.Id)
                    .Skip((page - 1) * pageSize)
                    .Take(pageSize)
                    .ToListAsync(ct);

                return new EncounterPage(
                    rows.Select(r => DecryptRow(tenantId, session.KeyScope, r)).ToArray(),
                    totalCount,
                    page,
                    pageSize);
            },
            cancellationToken);
    }

    public async Task<BillableEncounterPage> ListBillableAsync(
        Guid tenantId,
        ClinicalPatientAccessScope accessScope,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(accessScope);

        if (!accessScope.AllowAllTenantPatients && accessScope.AllowedSpecialistIds.Count == 0)
        {
            return new BillableEncounterPage([], 0, page, pageSize);
        }

        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            tenantId,
            "list billable clinical encounters",
            ConcurrencyMessage,
            "Failed to list billable clinical encounters.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, ct);

                var query =
                    from e in session.DbContext.ClinicalEncounters.AsNoTracking()
                    join r in session.DbContext.ClinicalRecords.AsNoTracking() on e.ClinicalRecordId equals r.Id
                    join p in session.DbContext.Patients.AsNoTracking() on r.PatientId equals p.Id
                    where e.Status == "FINALIZADA"
                    select new
                    {
                        e.Id,
                        e.ClinicalRecordId,
                        PatientId = p.Id,
                        p.PatientCode,
                        p.GivenNames,
                        p.FirstSurname,
                        p.SecondSurname,
                        e.SpecialistAccountId,
                        e.StartedAtUtc,
                        e.EndedAtUtc
                    };

                if (!accessScope.AllowAllTenantPatients)
                {
                    var allowedIds = accessScope.AllowedSpecialistIds.ToArray();
                    query = query.Where(x =>
                        session.DbContext.PrimarySpecialistAssignments.Any(
                            a => a.ClinicalRecordId == x.ClinicalRecordId
                                && a.EndedAtUtc == null
                                && allowedIds.Contains(a.SpecialistAccountId))
                        || session.DbContext.TreatingSpecialistAssignments.Any(
                            t => t.ClinicalRecordId == x.ClinicalRecordId
                                && t.EndedAtUtc == null
                                && allowedIds.Contains(t.SpecialistAccountId)));
                }

                var totalCount = await query.CountAsync(ct);
                var rows = await query
                    .OrderByDescending(x => x.EndedAtUtc ?? x.StartedAtUtc)
                    .ThenByDescending(x => x.Id)
                    .Skip((page - 1) * pageSize)
                    .Take(pageSize)
                    .ToListAsync(ct);

                var items = rows
                    .Select(x => new BillableEncounterItem(
                        x.Id,
                        x.PatientId,
                        x.PatientCode,
                        NameNormalizer.BuildFullName(x.GivenNames, x.FirstSurname, x.SecondSurname),
                        x.SpecialistAccountId,
                        x.StartedAtUtc,
                        x.EndedAtUtc))
                    .ToArray();

                return new BillableEncounterPage(items, totalCount, page, pageSize);
            },
            cancellationToken);
    }

    public async Task<ClinicalEncounter?> GetByIdAsync(
        Guid tenantId,
        Guid encounterId,
        ClinicalPatientAccessScope accessScope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(accessScope);

        return await ClinicalTransactionExecutor.ExecuteOperationAsync<ClinicalEncounter?>(
            tenantId,
            "get clinical encounter",
            ConcurrencyMessage,
            "Failed to retrieve clinical encounter.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, ct);
                var row = await session.DbContext.ClinicalEncounters
                    .AsNoTracking()
                    .SingleOrDefaultAsync(e => e.Id == encounterId, ct);

                if (row is null || !await ClinicalAccessScopeQueries.HasClinicalRecordAccessAsync(session.DbContext, row.ClinicalRecordId, accessScope, ct))
                {
                    return null;
                }

                return DecryptRow(tenantId, session.KeyScope, row);
            },
            cancellationToken);
    }

    public async Task<ClinicalEncounter> FinalizeAsync(
        Guid tenantId,
        Guid encounterId,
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
            "finalize clinical encounter",
            ConcurrencyMessage,
            "Failed to finalize clinical encounter.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, ct);
                return await ClinicalTransactionExecutor.ExecuteWriteTransactionAsync(
                    session.DbContext,
                    tenantId,
                    "finalize clinical encounter",
                    ConcurrencyMessage,
                    "Failed to finalize clinical encounter.",
                    logger,
                    async txCt =>
                    {
                        var recordId = await session.DbContext.ClinicalEncounters
                            .Where(e => e.Id == encounterId)
                            .Select(e => e.ClinicalRecordId)
                            .SingleOrDefaultAsync(txCt);

                        if (recordId == Guid.Empty)
                        {
                            throw ClinicalAccessScopeQueries.ResourceNotFound();
                        }

                        await ClinicalAccessScopeQueries.LockClinicalRecordByIdAsync(session.DbContext, recordId, txCt);
                        await ClinicalAccessScopeQueries.EnsureClinicalRecordAccessAsync(session.DbContext, recordId, accessScope, txCt);

                        var row = await session.DbContext.ClinicalEncounters
                            .SingleOrDefaultAsync(e => e.Id == encounterId, txCt)
                            ?? throw ClinicalAccessScopeQueries.ResourceNotFound();

                        if (row.SpecialistAccountId != actorAccountId)
                        {
                            throw new ClinicalApplicationException(
                                ClinicalErrorCode.PermissionDenied,
                                "Only the authoring specialist can finalize this clinical encounter.",
                                "CLINICAL_ENCOUNTER_AUTHOR_MISMATCH");
                        }

                        if (row.ConcurrencyStamp != expectedConcurrencyStamp)
                        {
                            throw new ClinicalApplicationException(
                                ClinicalErrorCode.ConcurrencyConflict,
                                ConcurrencyMessage,
                                "CLINICAL_ENCOUNTER_CONCURRENCY_CONFLICT");
                        }

                        var domain = DecryptRow(tenantId, session.KeyScope, row);
                        domain.Finalize(utcNow, actorAccountId, Guid.CreateVersion7());

                        session.DbContext.Entry(row).Property(x => x.ConcurrencyStamp).OriginalValue = expectedConcurrencyStamp;
                        row.Status = MapStatusToDb(domain.Status);
                        row.EndedAtUtc = domain.EndedAtUtc;
                        row.ConcurrencyStamp = domain.ConcurrencyStamp;

                        session.DbContext.ClinicalAuditEvents.Add(EfClinicalAuditWriter.ToRow(auditEvent));
                        await session.DbContext.SaveChangesAsync(txCt);
                        return domain;
                    },
                    ct);
            },
            cancellationToken);
    }

    private ClinicalEncounterRow EncryptForInsert(Guid tenantId, TenantKeyMaterial writeKey, ClinicalEncounter e)
    {
        var rowId = e.Id;
        const string rt = ClinicalEncryptedFields.ClinicalEncounterRecordType;

        return new ClinicalEncounterRow
        {
            Id = rowId,
            ClinicalRecordId = e.ClinicalRecordId,
            SpecialistAccountId = e.SpecialistAccountId,
            AppointmentId = e.AppointmentId,
            ReasonCipher = fieldProtector.EncryptRequired(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.ClinicalEncounter.Reason, e.Reason, ClinicalFieldSerializer.SerializeUtf8),
            Status = MapStatusToDb(e.Status),
            StartedAtUtc = e.StartedAtUtc,
            EndedAtUtc = e.EndedAtUtc,
            ConcurrencyStamp = e.ConcurrencyStamp
        };
    }

    private ClinicalEncounter DecryptRow(Guid tenantId, TenantKeyScope keyScope, ClinicalEncounterRow row)
    {
        var rowId = row.Id;
        const string rt = ClinicalEncryptedFields.ClinicalEncounterRecordType;

        var reason = fieldProtector.DecryptRequired(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.ClinicalEncounter.Reason, row.ReasonCipher, ClinicalFieldSerializer.DeserializeUtf8);
        return ClinicalEncounter.Rehydrate(
            row.Id,
            row.ClinicalRecordId,
            row.SpecialistAccountId,
            row.AppointmentId,
            reason,
            MapStatusFromDb(row.Status),
            row.StartedAtUtc,
            row.EndedAtUtc,
            row.ConcurrencyStamp);
    }

    private static string MapStatusToDb(EncounterStatus status) =>
        status switch
        {
            EncounterStatus.InProgress => "EN_CURSO",
            EncounterStatus.Completed => "FINALIZADA",
            _ => throw new ArgumentOutOfRangeException(nameof(status))
        };

    private static EncounterStatus MapStatusFromDb(string status) =>
        status switch
        {
            "EN_CURSO" => EncounterStatus.InProgress,
            "FINALIZADA" => EncounterStatus.Completed,
            _ => throw new InvalidOperationException($"Unsupported encounter status '{status}'.")
        };
}
