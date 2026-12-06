namespace Clinical.Application.Common;

public sealed record SpecialistCompletedEncountersCount(
    Guid SpecialistId,
    int CompletedEncounters);

public sealed record CompletedEncountersMetricsSnapshot(
    int CompletedEncounters,
    IReadOnlyList<SpecialistCompletedEncountersCount> BySpecialist);

public interface IClinicalMetricsPersistence
{
    Task<int> CountCompletedEncountersAsync(
        Guid tenantId,
        DateTimeOffset? fromUtc,
        DateTimeOffset? toExclusiveUtc,
        CancellationToken cancellationToken);

    Task<CompletedEncountersMetricsSnapshot> GetCompletedEncountersMetricsAsync(
        Guid tenantId,
        DateTimeOffset? fromUtc,
        DateTimeOffset? toExclusiveUtc,
        CancellationToken cancellationToken);
}
