using System.Data;
using Clinical.Application.Common;
using Clinical.Domain.ClinicalRecords;
using Clinical.Domain.Common;
using Clinical.Domain.Patients;
using Clinical.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Clinical.Infrastructure.Persistence;

internal sealed class EfPrimaryAssignmentPersistence(
    TenantDatabaseSessionFactory sessionFactory,
    ILogger<EfPrimaryAssignmentPersistence> logger) : IPrimaryAssignmentPersistence
{
    public async Task<ClinicalRecordHeaderLookup?> GetRecordHeaderAsync(
        Guid tenantId,
        Guid clinicalRecordId,
        CancellationToken cancellationToken)
    {
        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            tenantId,
            "get clinical record header",
            "Clinical record header read encountered a concurrency conflict.",
            "Failed to retrieve clinical record header.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, ct);
                await using var tx = await session.DbContext.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
                await session.DbContext.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY;", ct);
                var header = await LoadHeaderCoreAsync(session.DbContext, clinicalRecordId, ct);
                await tx.CommitAsync(ct);
                return header;
            },
            cancellationToken);
    }

    public async Task<Guid?> GetActivePrimarySpecialistByPatientAsync(
        Guid tenantId,
        Guid patientId,
        CancellationToken cancellationToken)
    {
        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            tenantId,
            "resolve active primary specialist by patient",
            "Primary specialist lookup encountered a concurrency conflict.",
            "Failed to resolve active primary specialist.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, ct);
                return await (
                    from r in session.DbContext.ClinicalRecords.AsNoTracking()
                    join a in session.DbContext.PrimarySpecialistAssignments.AsNoTracking()
                        on r.Id equals a.ClinicalRecordId
                    where r.PatientId == patientId && a.EndedAtUtc == null
                    select (Guid?)a.SpecialistAccountId)
                    .SingleOrDefaultAsync(ct);
            },
            cancellationToken);
    }

    public async Task<PrimarySpecialistAssignment> AssignInitialAsync(
        Guid tenantId,
        Guid clinicalRecordId,
        Guid specialistAccountId,
        Guid actorAccountId,
        DateTimeOffset utcNow,
        Func<PrimarySpecialistAssignment, ClinicalAuditEvent> auditFactory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(auditFactory);

        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            tenantId,
            "assign initial primary specialist",
            "Concurrent primary specialist assignment conflict.",
            "Failed to assign initial primary specialist.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, ct);
                return await ClinicalTransactionExecutor.ExecuteWriteTransactionAsync(
                    session.DbContext,
                    tenantId,
                    "assign initial primary specialist",
                    "Concurrent primary specialist assignment conflict.",
                    "Failed to assign initial primary specialist.",
                    logger,
                    async txCt =>
                    {
                        await LockClinicalRecordAsync(session.DbContext, clinicalRecordId, txCt);

                        var hasActive = await session.DbContext.PrimarySpecialistAssignments
                            .AnyAsync(a => a.ClinicalRecordId == clinicalRecordId && a.EndedAtUtc == null, txCt);

                        if (hasActive)
                        {
                            throw new ClinicalApplicationException(
                                ClinicalErrorCode.BusinessRuleConflict,
                                "Clinical record already has an active primary specialist assignment.",
                                "CLINICAL_PRIMARY_ASSIGNMENT_ALREADY_EXISTS");
                        }

                        var assignment = PrimarySpecialistAssignment.Create(
                            Guid.CreateVersion7(),
                            clinicalRecordId,
                            specialistAccountId,
                            utcNow,
                            actorAccountId);

                        session.DbContext.PrimarySpecialistAssignments.Add(ToRow(assignment));
                        session.DbContext.ClinicalAuditEvents.Add(EfClinicalAuditWriter.ToRow(auditFactory(assignment)));
                        await session.DbContext.SaveChangesAsync(txCt);

                        return assignment;
                    },
                    ct);
            },
            cancellationToken);
    }

    public async Task<PrimarySpecialistAssignment> ReassignAsync(
        Guid tenantId,
        Guid clinicalRecordId,
        Guid expectedActiveAssignmentId,
        Guid newSpecialistAccountId,
        Guid actorAccountId,
        DateTimeOffset utcNow,
        Func<PrimarySpecialistAssignment, ClinicalAuditEvent> auditFactory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(auditFactory);

        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            tenantId,
            "reassign primary specialist",
            "Concurrent primary specialist reassignment conflict.",
            "Failed to reassign primary specialist.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, ct);
                return await ClinicalTransactionExecutor.ExecuteWriteTransactionAsync(
                    session.DbContext,
                    tenantId,
                    "reassign primary specialist",
                    "Concurrent primary specialist reassignment conflict.",
                    "Failed to reassign primary specialist.",
                    logger,
                    async txCt =>
                    {
                        await LockClinicalRecordAsync(session.DbContext, clinicalRecordId, txCt);

                        var activeRow = await session.DbContext.PrimarySpecialistAssignments
                            .SingleOrDefaultAsync(
                                a => a.ClinicalRecordId == clinicalRecordId && a.EndedAtUtc == null,
                                txCt);

                        if (activeRow is null)
                        {
                            throw new ClinicalApplicationException(
                                ClinicalErrorCode.BusinessRuleConflict,
                                "Clinical record does not have an active primary specialist to reassign.",
                                "CLINICAL_PRIMARY_ASSIGNMENT_NOT_FOUND");
                        }

                        if (activeRow.Id != expectedActiveAssignmentId)
                        {
                            throw new ClinicalApplicationException(
                                ClinicalErrorCode.ConcurrencyConflict,
                                "The active primary specialist assignment was modified concurrently.",
                                "CLINICAL_PRIMARY_ASSIGNMENT_CONCURRENCY_CONFLICT");
                        }

                        if (activeRow.SpecialistAccountId == newSpecialistAccountId)
                        {
                            throw new ClinicalApplicationException(
                                ClinicalErrorCode.BusinessRuleConflict,
                                "The selected specialist is already the active primary specialist.",
                                "CLINICAL_PRIMARY_ASSIGNMENT_UNCHANGED");
                        }

                        var previous = ToDomain(activeRow);
                        previous.End(utcNow, actorAccountId);
                        activeRow.EndedAtUtc = previous.EndedAtUtc;
                        activeRow.EndedByAccountId = previous.EndedByAccountId;
                        await session.DbContext.SaveChangesAsync(txCt);

                        var nextAssignment = PrimarySpecialistAssignment.Create(
                            Guid.CreateVersion7(),
                            clinicalRecordId,
                            newSpecialistAccountId,
                            utcNow,
                            actorAccountId);

                        session.DbContext.PrimarySpecialistAssignments.Add(ToRow(nextAssignment));
                        session.DbContext.ClinicalAuditEvents.Add(EfClinicalAuditWriter.ToRow(auditFactory(nextAssignment)));
                        await session.DbContext.SaveChangesAsync(txCt);

                        return nextAssignment;
                    },
                    ct);
            },
            cancellationToken);
    }

    public async Task<AssignmentHistoryLookup> GetHistoryAsync(
        Guid tenantId,
        Guid clinicalRecordId,
        CancellationToken cancellationToken)
    {
        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            tenantId,
            "get primary specialist assignment history",
            "Assignment history read encountered a concurrency conflict.",
            "Failed to retrieve primary specialist assignment history.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, ct);
                await using var tx = await session.DbContext.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
                await session.DbContext.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY;", ct);

                var header = await LoadHeaderCoreAsync(session.DbContext, clinicalRecordId, ct);
                if (header is null)
                {
                    await tx.CommitAsync(ct);
                    return new AssignmentHistoryLookup(null, []);
                }

                var rows = await session.DbContext.PrimarySpecialistAssignments
                    .AsNoTracking()
                    .Where(a => a.ClinicalRecordId == clinicalRecordId)
                    .OrderByDescending(a => a.AssignedAtUtc)
                    .ThenByDescending(a => a.Id)
                    .ToListAsync(ct);

                await tx.CommitAsync(ct);
                return new AssignmentHistoryLookup(header, rows.Select(ToDomain).ToArray());
            },
            cancellationToken);
    }

    private static async Task<ClinicalRecordHeaderLookup?> LoadHeaderCoreAsync(
        ClinicalDbContext dbContext,
        Guid clinicalRecordId,
        CancellationToken ct)
    {
        var recordRow = await (
            from r in dbContext.ClinicalRecords.AsNoTracking()
            join p in dbContext.Patients.AsNoTracking() on r.PatientId equals p.Id
            where r.Id == clinicalRecordId
            select new
            {
                r.Id,
                r.PatientId,
                p.PatientCode,
                p.GivenNames,
                p.FirstSurname,
                p.SecondSurname,
                r.CreatedAtUtc,
                r.CreatedBy
            })
            .SingleOrDefaultAsync(ct);

        if (recordRow is null)
        {
            return null;
        }

        var activeRow = await dbContext.PrimarySpecialistAssignments
            .AsNoTracking()
            .SingleOrDefaultAsync(
                a => a.ClinicalRecordId == clinicalRecordId && a.EndedAtUtc == null,
                ct);

        var activeTreatingIds = await dbContext.TreatingSpecialistAssignments
            .AsNoTracking()
            .Where(a => a.ClinicalRecordId == clinicalRecordId && a.EndedAtUtc == null)
            .Select(a => a.SpecialistAccountId)
            .ToListAsync(ct);

        var fullName = NameNormalizer.BuildFullName(
            recordRow.GivenNames,
            recordRow.FirstSurname,
            recordRow.SecondSurname);

        return new ClinicalRecordHeaderLookup(
            recordRow.Id,
            recordRow.PatientId,
            recordRow.PatientCode,
            fullName,
            recordRow.CreatedAtUtc,
            recordRow.CreatedBy,
            activeRow is null ? null : ToDomain(activeRow),
            new HashSet<Guid>(activeTreatingIds));
    }

    private static async Task LockClinicalRecordAsync(
        ClinicalDbContext dbContext,
        Guid clinicalRecordId,
        CancellationToken ct)
    {
        var lockedId = await dbContext.ClinicalRecords
            .FromSqlInterpolated($"SELECT * FROM clinical.clinical_records WHERE id = {clinicalRecordId} FOR UPDATE")
            .Select(r => r.Id)
            .SingleOrDefaultAsync(ct);

        if (lockedId == Guid.Empty)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.NotFound,
                "The requested clinical record was not found.",
                "CLINICAL_RESOURCE_NOT_FOUND");
        }
    }

    private static PrimarySpecialistAssignmentRow ToRow(PrimarySpecialistAssignment assignment) =>
        new()
        {
            Id = assignment.Id,
            ClinicalRecordId = assignment.ClinicalRecordId,
            SpecialistAccountId = assignment.SpecialistAccountId,
            AssignedAtUtc = assignment.AssignedAtUtc,
            AssignedByAccountId = assignment.AssignedByAccountId,
            EndedAtUtc = assignment.EndedAtUtc,
            EndedByAccountId = assignment.EndedByAccountId
        };

    private static PrimarySpecialistAssignment ToDomain(PrimarySpecialistAssignmentRow row) =>
        PrimarySpecialistAssignment.Rehydrate(
            row.Id,
            row.ClinicalRecordId,
            row.SpecialistAccountId,
            row.AssignedAtUtc,
            row.AssignedByAccountId,
            row.EndedAtUtc,
            row.EndedByAccountId);
}
