using System.Data;
using Clinical.Application.Authorization;
using Clinical.Application.Common;
using Clinical.Domain.Encounters;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Clinical.Infrastructure.Persistence;

internal sealed class EfClinicalInteroperabilityPersistence(
    TenantDatabaseSessionFactory sessionFactory,
    ILogger<EfClinicalInteroperabilityPersistence> logger) : IClinicalInteroperabilityPersistence
{
    public async Task<PatientAccessTargetInfo> GetPatientAccessTargetAsync(
        Guid tenantId,
        Guid patientId,
        Guid? expectedRecordId,
        Guid? expectedEncounterId,
        CancellationToken cancellationToken)
    {
        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            tenantId,
            "evaluate internal patient access target",
            "Patient access target read encountered a concurrency conflict.",
            "Failed to evaluate patient access target.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, ct);
                await using var tx = await session.DbContext.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
                await session.DbContext.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY;", ct);

                var recordId = await session.DbContext.ClinicalRecords
                    .AsNoTracking()
                    .Where(r => r.PatientId == patientId)
                    .Select(r => r.Id)
                    .SingleOrDefaultAsync(ct);

                if (recordId == Guid.Empty || (expectedRecordId.HasValue && recordId != expectedRecordId.Value))
                {
                    await tx.CommitAsync(ct);
                    return new PatientAccessTargetInfo(false, null, false, null, new HashSet<Guid>());
                }

                var encounterExists = true;
                if (expectedEncounterId.HasValue)
                {
                    encounterExists = await session.DbContext.ClinicalEncounters
                        .AsNoTracking()
                        .AnyAsync(e => e.Id == expectedEncounterId.Value && e.ClinicalRecordId == recordId, ct);
                }

                var primarySpecialistId = await session.DbContext.PrimarySpecialistAssignments
                    .AsNoTracking()
                    .Where(a => a.ClinicalRecordId == recordId && a.EndedAtUtc == null)
                    .Select(a => (Guid?)a.SpecialistAccountId)
                    .SingleOrDefaultAsync(ct);

                var treatingIds = await session.DbContext.TreatingSpecialistAssignments
                    .AsNoTracking()
                    .Where(a => a.ClinicalRecordId == recordId && a.EndedAtUtc == null)
                    .Select(a => a.SpecialistAccountId)
                    .ToListAsync(ct);

                await tx.CommitAsync(ct);

                var activeSet = new HashSet<Guid>(treatingIds);
                if (primarySpecialistId.HasValue)
                {
                    activeSet.Add(primarySpecialistId.Value);
                }

                return new PatientAccessTargetInfo(true, recordId, encounterExists, primarySpecialistId, activeSet);
            },
            cancellationToken);
    }

    public async Task<IReadOnlySet<Guid>> GetAuthorizedPatientIdsAsync(
        Guid tenantId,
        ClinicalPatientAccessScope accessScope,
        int maxLimit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(accessScope);

        if (accessScope.AllowAllTenantPatients || accessScope.AllowedSpecialistIds.Count == 0)
        {
            return new HashSet<Guid>();
        }

        return await ClinicalTransactionExecutor.ExecuteOperationAsync<IReadOnlySet<Guid>>(
            tenantId,
            "get authorized patient scope",
            "Authorized patient scope read encountered a concurrency conflict.",
            "Failed to query authorized patient scope.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, ct);
                var allowedIds = accessScope.AllowedSpecialistIds;

                var patientIds = await (
                    from r in session.DbContext.ClinicalRecords.AsNoTracking()
                    where session.DbContext.PrimarySpecialistAssignments.Any(a =>
                              a.ClinicalRecordId == r.Id &&
                              a.EndedAtUtc == null &&
                              allowedIds.Contains(a.SpecialistAccountId)) ||
                          session.DbContext.TreatingSpecialistAssignments.Any(t =>
                              t.ClinicalRecordId == r.Id &&
                              t.EndedAtUtc == null &&
                              allowedIds.Contains(t.SpecialistAccountId))
                    select r.PatientId)
                    .Distinct()
                    .Take(maxLimit + 1)
                    .ToListAsync(ct);

                if (patientIds.Count > maxLimit)
                {
                    throw new ClinicalApplicationException(
                        ClinicalErrorCode.ResourceExhausted,
                        $"Authorized patient scope exceeds the maximum supported limit of {maxLimit}.",
                        "CLINICAL_SCOPE_LIMIT_EXCEEDED");
                }

                return new HashSet<Guid>(patientIds);
            },
            cancellationToken);
    }

    public async Task<EncounterSummaryInfo?> GetEncounterSummaryAsync(
        Guid tenantId,
        Guid encounterId,
        CancellationToken cancellationToken)
    {
        return await ClinicalTransactionExecutor.ExecuteOperationAsync<EncounterSummaryInfo?>(
            tenantId,
            "get encounter summary",
            "Encounter summary read encountered a concurrency conflict.",
            "Failed to retrieve encounter summary.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, ct);
                var row = await (
                    from e in session.DbContext.ClinicalEncounters.AsNoTracking()
                    join r in session.DbContext.ClinicalRecords.AsNoTracking() on e.ClinicalRecordId equals r.Id
                    where e.Id == encounterId
                    select new
                    {
                        e.Id,
                        e.ClinicalRecordId,
                        r.PatientId,
                        e.SpecialistAccountId,
                        e.Status,
                        e.EndedAtUtc
                    })
                    .SingleOrDefaultAsync(ct);

                if (row is null)
                {
                    return null;
                }

                var status = row.Status switch
                {
                    "EN_CURSO" => EncounterStatus.InProgress,
                    "FINALIZADA" => EncounterStatus.Completed,
                    _ => throw new InvalidOperationException($"Unsupported encounter status '{row.Status}'.")
                };

                return new EncounterSummaryInfo(
                    row.Id,
                    tenantId,
                    row.ClinicalRecordId,
                    row.PatientId,
                    row.SpecialistAccountId,
                    status,
                    row.EndedAtUtc);
            },
            cancellationToken);
    }
}
