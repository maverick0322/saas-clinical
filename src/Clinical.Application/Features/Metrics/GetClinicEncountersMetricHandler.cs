using Clinical.Application.Authorization;
using Clinical.Application.Common;

namespace Clinical.Application.Features.Metrics;

public sealed record SpecialistCompletedEncountersView(
    Guid SpecialistId,
    int CompletedEncounters);

public sealed record ClinicEncountersKpiData(
    int CompletedEncounters,
    IReadOnlyList<SpecialistCompletedEncountersView> BySpecialist);

public sealed record ClinicalKpiEnvelopeView(
    string KpiKey,
    string Status,
    ClinicEncountersKpiData? Data,
    string EvaluatedAtGmt6,
    string? PeriodStartGmt6,
    string? PeriodEndGmt6,
    string? Reason);

public sealed class GetClinicEncountersMetricHandler(
    IClinicalMetricsPersistence persistence,
    IClinicalAuditWriter auditWriter,
    TimeProvider timeProvider)
{
    public async Task<ClinicalKpiEnvelopeView> HandleAsync(
        ClinicalAuthorizationContext auth,
        string? fromDateGmt6,
        string? toDateGmt6,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(auth);

        if (auth.Role != ClinicalOrgRole.AdminClinica)
        {
            const string code = "FORBIDDEN_METRICS_ROLE";
            await WriteAuditSafeAsync(auth, ClinicalAuditOutcome.Denied, code, ct);
            ClinicalAuthorizationPolicy.EnsureIsClinicAdmin(auth, code, "Only clinic administrators can query clinic encounter metrics.");
        }

        var range = ClinicalGmt6DateFilter.ParseRange(fromDateGmt6, toDateGmt6);
        var snapshot = await persistence.GetCompletedEncountersMetricsAsync(
            auth.TenantId,
            range.FromUtc,
            range.ToExclusiveUtc,
            ct);

        await WriteAuditSafeAsync(auth, ClinicalAuditOutcome.Succeeded, null, ct);

        var bySpecialist = snapshot.BySpecialist
            .OrderBy(s => s.SpecialistId)
            .Select(s => new SpecialistCompletedEncountersView(s.SpecialistId, s.CompletedEncounters))
            .ToList();

        return new ClinicalKpiEnvelopeView(
            "COMPLETED_ENCOUNTERS",
            "AVAILABLE",
            new ClinicEncountersKpiData(snapshot.CompletedEncounters, bySpecialist),
            ClinicalGmt6DateFilter.FormatIsoGmt6(timeProvider.GetUtcNow()),
            range.NormalizedFromDateGmt6,
            range.NormalizedToDateGmt6,
            null);
    }

    private async Task WriteAuditSafeAsync(
        ClinicalAuthorizationContext auth,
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
                    "GET_CLINIC_ENCOUNTERS_METRIC",
                    "TenantMetrics",
                    auth.TenantId,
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
