using Clinical.Application.Authorization;
using Clinical.Application.Common;
using Microsoft.EntityFrameworkCore;

namespace Clinical.Infrastructure.Persistence;

/// <summary>
/// Shared SQL-level authorization scope and row-locking helpers for clinical records.
/// Ensures consistent evaluation of both active primary and active treating specialist assignments.
/// </summary>
internal static class ClinicalAccessScopeQueries
{
    public static async Task<Guid> LockClinicalRecordByIdAsync(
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
            throw ResourceNotFound();
        }

        return lockedId;
    }

    public static async Task<Guid> LockClinicalRecordByPatientIdAsync(
        ClinicalDbContext dbContext,
        Guid patientId,
        CancellationToken ct)
    {
        var lockedId = await dbContext.ClinicalRecords
            .FromSqlInterpolated($"SELECT * FROM clinical.clinical_records WHERE patient_id = {patientId} FOR UPDATE")
            .Select(r => r.Id)
            .SingleOrDefaultAsync(ct);

        if (lockedId == Guid.Empty)
        {
            throw ResourceNotFound();
        }

        return lockedId;
    }

    public static async Task<bool> HasClinicalRecordAccessAsync(
        ClinicalDbContext dbContext,
        Guid clinicalRecordId,
        ClinicalPatientAccessScope? accessScope,
        CancellationToken ct)
    {
        if (accessScope is null || accessScope.AllowAllTenantPatients)
        {
            return true;
        }

        if (accessScope.AllowedSpecialistIds.Count == 0)
        {
            return false;
        }

        var allowedIds = accessScope.AllowedSpecialistIds.ToArray();
        var hasPrimary = await dbContext.PrimarySpecialistAssignments
            .AnyAsync(
                a => a.ClinicalRecordId == clinicalRecordId
                    && a.EndedAtUtc == null
                    && allowedIds.Contains(a.SpecialistAccountId),
                ct);

        if (hasPrimary)
        {
            return true;
        }

        return await dbContext.TreatingSpecialistAssignments
            .AnyAsync(
                a => a.ClinicalRecordId == clinicalRecordId
                    && a.EndedAtUtc == null
                    && allowedIds.Contains(a.SpecialistAccountId),
                ct);
    }

    public static async Task EnsureClinicalRecordAccessAsync(
        ClinicalDbContext dbContext,
        Guid clinicalRecordId,
        ClinicalPatientAccessScope? accessScope,
        CancellationToken ct)
    {
        if (!await HasClinicalRecordAccessAsync(dbContext, clinicalRecordId, accessScope, ct))
        {
            throw ResourceNotFound();
        }
    }

    public static async Task<HashSet<Guid>> GetActiveClinicalSpecialistIdsAsync(
        ClinicalDbContext dbContext,
        Guid clinicalRecordId,
        CancellationToken ct)
    {
        var primaryIds = await dbContext.PrimarySpecialistAssignments
            .AsNoTracking()
            .Where(a => a.ClinicalRecordId == clinicalRecordId && a.EndedAtUtc == null)
            .Select(a => a.SpecialistAccountId)
            .ToListAsync(ct);

        var treatingIds = await dbContext.TreatingSpecialistAssignments
            .AsNoTracking()
            .Where(a => a.ClinicalRecordId == clinicalRecordId && a.EndedAtUtc == null)
            .Select(a => a.SpecialistAccountId)
            .ToListAsync(ct);

        var result = new HashSet<Guid>(primaryIds);
        result.UnionWith(treatingIds);
        return result;
    }

    public static ClinicalApplicationException ResourceNotFound() =>
        new(
            ClinicalErrorCode.NotFound,
            "The requested clinical resource was not found.",
            "CLINICAL_RESOURCE_NOT_FOUND");
}
