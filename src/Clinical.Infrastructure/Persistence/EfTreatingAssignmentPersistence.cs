using Clinical.Application.Common;
using Clinical.Domain.ClinicalRecords;
using Clinical.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Clinical.Infrastructure.Persistence;

internal sealed class EfTreatingAssignmentPersistence(
    TenantDatabaseSessionFactory sessionFactory,
    ILogger<EfTreatingAssignmentPersistence> logger) : ITreatingAssignmentPersistence
{
    public async Task<TreatingSpecialistsLookup> ListAsync(
        Guid tenantId,
        Guid clinicalRecordId,
        CancellationToken cancellationToken)
    {
        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            tenantId,
            "list treating specialist assignments",
            "Treating specialist assignment read encountered a concurrency conflict.",
            "Failed to list treating specialist assignments.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, ct);
                var exists = await session.DbContext.ClinicalRecords
                    .AsNoTracking()
                    .AnyAsync(r => r.Id == clinicalRecordId, ct);

                if (!exists)
                {
                    return new TreatingSpecialistsLookup(false, []);
                }

                var rows = await session.DbContext.TreatingSpecialistAssignments
                    .AsNoTracking()
                    .Where(a => a.ClinicalRecordId == clinicalRecordId)
                    .OrderByDescending(a => a.EndedAtUtc == null)
                    .ThenByDescending(a => a.AssignedAtUtc)
                    .ThenByDescending(a => a.Id)
                    .ToListAsync(ct);

                return new TreatingSpecialistsLookup(true, rows.Select(ToDomain).ToArray());
            },
            cancellationToken);
    }

    public async Task<TreatingSpecialistAssignment> AssignAsync(
        Guid tenantId,
        Guid clinicalRecordId,
        Guid specialistAccountId,
        Guid actorAccountId,
        DateTimeOffset utcNow,
        Func<TreatingSpecialistAssignment, ClinicalAuditEvent> auditFactory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(auditFactory);

        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            tenantId,
            "assign treating specialist",
            "Concurrent treating specialist assignment conflict.",
            "Failed to assign treating specialist.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, ct);
                return await ClinicalTransactionExecutor.ExecuteWriteTransactionAsync(
                    session.DbContext,
                    tenantId,
                    "assign treating specialist",
                    "Concurrent treating specialist assignment conflict.",
                    "Failed to assign treating specialist.",
                    logger,
                    async txCt =>
                    {
                        await ClinicalAccessScopeQueries.LockClinicalRecordByIdAsync(session.DbContext, clinicalRecordId, txCt);

                        var alreadyActive = await session.DbContext.TreatingSpecialistAssignments
                            .AnyAsync(
                                a => a.ClinicalRecordId == clinicalRecordId
                                    && a.SpecialistAccountId == specialistAccountId
                                    && a.EndedAtUtc == null,
                                txCt);

                        if (alreadyActive)
                        {
                            throw new ClinicalApplicationException(
                                ClinicalErrorCode.BusinessRuleConflict,
                                "Specialist already has an active treating assignment on this clinical record.",
                                "CLINICAL_TREATING_ASSIGNMENT_ALREADY_EXISTS");
                        }

                        var assignment = TreatingSpecialistAssignment.Create(
                            Guid.CreateVersion7(),
                            clinicalRecordId,
                            specialistAccountId,
                            utcNow,
                            actorAccountId);

                        session.DbContext.TreatingSpecialistAssignments.Add(ToRow(assignment));
                        session.DbContext.ClinicalAuditEvents.Add(EfClinicalAuditWriter.ToRow(auditFactory(assignment)));
                        await session.DbContext.SaveChangesAsync(txCt);

                        return assignment;
                    },
                    ct);
            },
            cancellationToken);
    }

    public async Task<TreatingSpecialistAssignment> EndAsync(
        Guid tenantId,
        Guid clinicalRecordId,
        Guid assignmentId,
        Guid actorAccountId,
        DateTimeOffset utcNow,
        Func<TreatingSpecialistAssignment, ClinicalAuditEvent> auditFactory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(auditFactory);

        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            tenantId,
            "end treating specialist assignment",
            "Concurrent treating specialist assignment termination conflict.",
            "Failed to end treating specialist assignment.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, ct);
                return await ClinicalTransactionExecutor.ExecuteWriteTransactionAsync(
                    session.DbContext,
                    tenantId,
                    "end treating specialist assignment",
                    "Concurrent treating specialist assignment termination conflict.",
                    "Failed to end treating specialist assignment.",
                    logger,
                    async txCt =>
                    {
                        await ClinicalAccessScopeQueries.LockClinicalRecordByIdAsync(session.DbContext, clinicalRecordId, txCt);

                        var row = await session.DbContext.TreatingSpecialistAssignments
                            .SingleOrDefaultAsync(
                                a => a.Id == assignmentId && a.ClinicalRecordId == clinicalRecordId,
                                txCt);

                        if (row is null)
                        {
                            throw ClinicalAccessScopeQueries.ResourceNotFound();
                        }

                        if (row.EndedAtUtc is not null)
                        {
                            throw new ClinicalApplicationException(
                                ClinicalErrorCode.BusinessRuleConflict,
                                "This treating specialist assignment has already been ended.",
                                "CLINICAL_TREATING_ASSIGNMENT_ALREADY_ENDED");
                        }

                        var domain = ToDomain(row);
                        domain.End(utcNow, actorAccountId);
                        row.EndedAtUtc = domain.EndedAtUtc;
                        row.EndedByAccountId = domain.EndedByAccountId;

                        session.DbContext.ClinicalAuditEvents.Add(EfClinicalAuditWriter.ToRow(auditFactory(domain)));
                        await session.DbContext.SaveChangesAsync(txCt);

                        return domain;
                    },
                    ct);
            },
            cancellationToken);
    }

    private static TreatingSpecialistAssignmentRow ToRow(TreatingSpecialistAssignment assignment) =>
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

    private static TreatingSpecialistAssignment ToDomain(TreatingSpecialistAssignmentRow row) =>
        TreatingSpecialistAssignment.Rehydrate(
            row.Id,
            row.ClinicalRecordId,
            row.SpecialistAccountId,
            row.AssignedAtUtc,
            row.AssignedByAccountId,
            row.EndedAtUtc,
            row.EndedByAccountId);
}
