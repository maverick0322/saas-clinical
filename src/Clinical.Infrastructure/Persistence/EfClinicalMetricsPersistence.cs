using Clinical.Application.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Clinical.Infrastructure.Persistence;

internal sealed class EfClinicalMetricsPersistence(
    TenantDatabaseSessionFactory sessionFactory,
    ILogger<EfClinicalMetricsPersistence> logger) : IClinicalMetricsPersistence
{
    public async Task<int> CountCompletedEncountersAsync(
        Guid tenantId,
        DateTimeOffset? fromUtc,
        DateTimeOffset? toExclusiveUtc,
        CancellationToken cancellationToken)
    {
        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            tenantId,
            "count completed clinical encounters",
            "Encounter metrics read encountered a concurrency conflict.",
            "Failed to aggregate completed clinical encounters.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, ct);

                var query = session.DbContext.ClinicalEncounters
                    .AsNoTracking()
                    .Where(e => e.Status == "FINALIZADA" && e.EndedAtUtc != null);

                if (fromUtc.HasValue)
                {
                    query = query.Where(e => e.EndedAtUtc >= fromUtc.Value);
                }

                if (toExclusiveUtc.HasValue)
                {
                    query = query.Where(e => e.EndedAtUtc < toExclusiveUtc.Value);
                }

                return await query.CountAsync(ct);
            },
            cancellationToken);
    }

    public async Task<CompletedEncountersMetricsSnapshot> GetCompletedEncountersMetricsAsync(
        Guid tenantId,
        DateTimeOffset? fromUtc,
        DateTimeOffset? toExclusiveUtc,
        CancellationToken cancellationToken)
    {
        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            tenantId,
            "aggregate completed clinical encounters by specialist",
            "Encounter metrics read encountered a concurrency conflict.",
            "Failed to aggregate completed clinical encounters by specialist.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, ct);

                var query = session.DbContext.ClinicalEncounters
                    .AsNoTracking()
                    .Where(e => e.Status == "FINALIZADA" && e.EndedAtUtc != null);

                if (fromUtc.HasValue)
                {
                    query = query.Where(e => e.EndedAtUtc >= fromUtc.Value);
                }

                if (toExclusiveUtc.HasValue)
                {
                    query = query.Where(e => e.EndedAtUtc < toExclusiveUtc.Value);
                }

                var rows = await query
                    .GroupBy(e => e.SpecialistAccountId)
                    .Select(g => new { SpecialistId = g.Key, Count = g.Count() })
                    .ToListAsync(ct);

                var grouped = rows
                    .OrderBy(x => x.SpecialistId)
                    .Select(x => new SpecialistCompletedEncountersCount(x.SpecialistId, x.Count))
                    .ToList();

                var total = checked(grouped.Sum(g => g.CompletedEncounters));
                return new CompletedEncountersMetricsSnapshot(total, grouped);
            },
            cancellationToken);
    }
}
