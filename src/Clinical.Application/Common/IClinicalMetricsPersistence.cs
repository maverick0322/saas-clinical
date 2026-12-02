namespace Clinical.Application.Common;

public interface IClinicalMetricsPersistence
{
    Task<int> CountCompletedEncountersAsync(
        Guid tenantId,
        DateTimeOffset? fromUtc,
        DateTimeOffset? toExclusiveUtc,
        CancellationToken cancellationToken);
}
