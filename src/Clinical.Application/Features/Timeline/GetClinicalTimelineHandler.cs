using Clinical.Application.Authorization;
using Clinical.Application.Common;

namespace Clinical.Application.Features.Timeline;

public sealed record ClinicalTimelineItemView(
    Guid EventId,
    string EventType,
    DateTimeOffset OccurredAtUtc,
    Guid AuthorAccountId,
    string ResourceType,
    Guid ResourceId,
    Guid? EncounterId,
    string DetailPath);

public sealed record ClinicalTimelinePageView(
    Guid ClinicalRecordId,
    IReadOnlyList<ClinicalTimelineItemView> Items,
    int TotalCount,
    int Page,
    int PageSize,
    string? PeriodStartGmt6,
    string? PeriodEndGmt6);

public sealed class GetClinicalTimelineHandler(
    IClinicalTimelinePersistence persistence,
    IClinicalAuditWriter auditWriter,
    TimeProvider timeProvider)
{
    public async Task<ClinicalTimelinePageView> HandleAsync(
        ClinicalAuthorizationContext auth,
        Guid clinicalRecordId,
        string? fromDateGmt6,
        string? toDateGmt6,
        int page,
        int pageSize,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(auth);
        if (clinicalRecordId == Guid.Empty)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.ValidationFailed,
                "ClinicalRecordId cannot be empty.",
                "CLINICAL_INVALID_RECORD_ID");
        }

        if (auth.Role != ClinicalOrgRole.Especialista)
        {
            const string code = "CLINICAL_TIMELINE_FORBIDDEN";
            await WriteAuditSafeAsync(auth, "GET_CLINICAL_TIMELINE", "ClinicalRecord", clinicalRecordId, ClinicalAuditOutcome.Denied, code, ct);
            ClinicalAuthorizationPolicy.EnsureIsSpecialist(auth, code, "Only authorized specialists can view the chronological clinical timeline.");
        }

        var range = ClinicalGmt6DateFilter.ParseRange(fromDateGmt6, toDateGmt6);
        var normalizedPage = page < 1 ? 1 : page;
        var normalizedSize = Math.Clamp(pageSize, 1, 50);
        var scope = ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(auth);

        var result = await persistence.GetTimelineAsync(
            auth.TenantId,
            clinicalRecordId,
            scope,
            range.FromUtc,
            range.ToExclusiveUtc,
            normalizedPage,
            normalizedSize,
            ct);

        if (result is null)
        {
            await WriteAuditSafeAsync(auth, "GET_CLINICAL_TIMELINE", "ClinicalRecord", clinicalRecordId, ClinicalAuditOutcome.Denied, "CLINICAL_RESOURCE_NOT_FOUND", ct);
            throw ClinicalAuthorizationPolicy.ResourceNotAccessible();
        }

        await WriteAuditSafeAsync(auth, "GET_CLINICAL_TIMELINE", "ClinicalRecord", clinicalRecordId, ClinicalAuditOutcome.Succeeded, null, ct);

        return new ClinicalTimelinePageView(
            result.ClinicalRecordId,
            result.Items.Select(x => new ClinicalTimelineItemView(
                x.EventId,
                x.EventType,
                x.OccurredAtUtc,
                x.AuthorAccountId,
                x.ResourceType,
                x.ResourceId,
                x.EncounterId,
                x.DetailPath)).ToArray(),
            result.TotalCount,
            result.Page,
            result.PageSize,
            range.NormalizedFromDateGmt6,
            range.NormalizedToDateGmt6);
    }

    private async Task WriteAuditSafeAsync(
        ClinicalAuthorizationContext auth,
        string operation,
        string resourceType,
        Guid resourceId,
        ClinicalAuditOutcome outcome,
        string? reasonCode,
        CancellationToken ct)
    {
        try
        {
            await auditWriter.WriteAsync(
                auth.TenantId,
                new ClinicalAuditEvent(
                    Guid.CreateVersion7(),
                    timeProvider.GetUtcNow(),
                    auth.AccountId,
                    auth.Role.ToString(),
                    operation,
                    resourceType,
                    resourceId,
                    outcome,
                    reasonCode,
                    auth.CorrelationId),
                ct);
        }
        catch when (outcome == ClinicalAuditOutcome.Denied)
        {
            // Never let audit failure convert a denial into success.
        }
    }
}
