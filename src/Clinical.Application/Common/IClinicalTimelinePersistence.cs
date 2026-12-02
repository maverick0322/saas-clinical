using Clinical.Application.Authorization;

namespace Clinical.Application.Common;

public sealed record ClinicalTimelineItem(
    Guid EventId,
    string EventType,
    DateTimeOffset OccurredAtUtc,
    Guid AuthorAccountId,
    string ResourceType,
    Guid ResourceId,
    Guid? EncounterId,
    string DetailPath);

public sealed record ClinicalTimelinePage(
    Guid ClinicalRecordId,
    IReadOnlyList<ClinicalTimelineItem> Items,
    int TotalCount,
    int Page,
    int PageSize);

public interface IClinicalTimelinePersistence
{
    Task<ClinicalTimelinePage?> GetTimelineAsync(
        Guid tenantId,
        Guid clinicalRecordId,
        ClinicalPatientAccessScope accessScope,
        DateTimeOffset? fromUtc,
        DateTimeOffset? toExclusiveUtc,
        int page,
        int pageSize,
        CancellationToken cancellationToken);
}
