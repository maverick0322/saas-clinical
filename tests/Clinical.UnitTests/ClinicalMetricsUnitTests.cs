using Clinical.Application.Authorization;
using Clinical.Application.Common;
using Clinical.Application.Features.Metrics;
using Xunit;

namespace Clinical.UnitTests;

public sealed class ClinicalMetricsUnitTests
{
    private sealed class FakeMetricsPersistence : IClinicalMetricsPersistence
    {
        public CompletedEncountersMetricsSnapshot Snapshot { get; set; } =
            new(0, []);

        public DateTimeOffset? LastFromUtc { get; private set; }
        public DateTimeOffset? LastToExclusiveUtc { get; private set; }

        public Task<int> CountCompletedEncountersAsync(
            Guid tenantId,
            DateTimeOffset? fromUtc,
            DateTimeOffset? toExclusiveUtc,
            CancellationToken cancellationToken) =>
            Task.FromResult(Snapshot.CompletedEncounters);

        public Task<CompletedEncountersMetricsSnapshot> GetCompletedEncountersMetricsAsync(
            Guid tenantId,
            DateTimeOffset? fromUtc,
            DateTimeOffset? toExclusiveUtc,
            CancellationToken cancellationToken)
        {
            LastFromUtc = fromUtc;
            LastToExclusiveUtc = toExclusiveUtc;
            return Task.FromResult(Snapshot);
        }
    }

    private sealed class FakeAuditWriter : IClinicalAuditWriter
    {
        public List<(Guid TenantId, ClinicalAuditEvent Event)> Events { get; } = [];

        public Task WriteAsync(Guid tenantId, ClinicalAuditEvent auditEvent, CancellationToken cancellationToken)
        {
            Events.Add((tenantId, auditEvent));
            return Task.CompletedTask;
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private static ClinicalAuthorizationContext MakeAuth(ClinicalOrgRole role) =>
        new(
            Guid.Parse("10000000-0000-0000-0000-000000000001"),
            Guid.Parse("20000000-0000-0000-0000-000000000001"),
            role,
            CanPrescribe: false,
            CanRegisterPatients: true,
            CanAssignInitialPrimary: true,
            CanUploadStudies: false,
            LinkedSpecialistIds: new HashSet<Guid>(),
            CorrelationId: "corr-1");

    [Fact]
    public async Task HandleAsync_AdminClinica_ReturnsOrderedBySpecialistCoherentTotalGmt6AndAudit()
    {
        var spec1 = Guid.Parse("30000000-0000-0000-0000-000000000001");
        var spec2 = Guid.Parse("30000000-0000-0000-0000-000000000002");

        var persistence = new FakeMetricsPersistence
        {
            Snapshot = new CompletedEncountersMetricsSnapshot(
                5,
                [
                    new SpecialistCompletedEncountersCount(spec2, 2),
                    new SpecialistCompletedEncountersCount(spec1, 3),
                ]),
        };
        var audit = new FakeAuditWriter();
        var clock = new FixedTimeProvider(DateTimeOffset.Parse("2026-12-02T20:10:00-06:00"));

        var handler = new GetClinicEncountersMetricHandler(persistence, audit, clock);
        var result = await handler.HandleAsync(MakeAuth(ClinicalOrgRole.AdminClinica), "2026-11-01", "2026-11-30", CancellationToken.None);

        Assert.Equal("COMPLETED_ENCOUNTERS", result.KpiKey);
        Assert.Equal("AVAILABLE", result.Status);
        Assert.Equal("2026-12-02T20:10:00-06:00", result.EvaluatedAtGmt6);
        Assert.Equal("2026-11-01", result.PeriodStartGmt6);
        Assert.Equal("2026-11-30", result.PeriodEndGmt6);
        Assert.NotNull(result.Data);
        Assert.Equal(5, result.Data.CompletedEncounters);
        Assert.Equal(result.Data.CompletedEncounters, result.Data.BySpecialist.Sum(s => s.CompletedEncounters));
        Assert.Equal(spec1, result.Data.BySpecialist[0].SpecialistId);
        Assert.Equal(3, result.Data.BySpecialist[0].CompletedEncounters);
        Assert.Equal(spec2, result.Data.BySpecialist[1].SpecialistId);
        Assert.Equal(2, result.Data.BySpecialist[1].CompletedEncounters);

        Assert.Equal(DateTimeOffset.Parse("2026-11-01T00:00:00-06:00").ToUniversalTime(), persistence.LastFromUtc);
        Assert.Equal(DateTimeOffset.Parse("2026-12-01T00:00:00-06:00").ToUniversalTime(), persistence.LastToExclusiveUtc);

        var evt = Assert.Single(audit.Events);
        Assert.Equal(ClinicalAuditOutcome.Succeeded, evt.Event.Outcome);
        Assert.Equal("GET_CLINIC_ENCOUNTERS_METRIC", evt.Event.Operation);
    }

    [Fact]
    public async Task HandleAsync_ZeroEncounters_ReturnsEmptyBySpecialistAndZeroTotal()
    {
        var persistence = new FakeMetricsPersistence();
        var audit = new FakeAuditWriter();
        var clock = new FixedTimeProvider(DateTimeOffset.Parse("2026-12-02T20:10:00-06:00"));

        var handler = new GetClinicEncountersMetricHandler(persistence, audit, clock);
        var result = await handler.HandleAsync(MakeAuth(ClinicalOrgRole.AdminClinica), null, null, CancellationToken.None);

        Assert.Equal("AVAILABLE", result.Status);
        Assert.NotNull(result.Data);
        Assert.Equal(0, result.Data.CompletedEncounters);
        Assert.Empty(result.Data.BySpecialist);
    }

    [Theory]
    [InlineData(ClinicalOrgRole.Especialista)]
    [InlineData(ClinicalOrgRole.Auxiliar)]
    public async Task HandleAsync_NonAdminRole_Throws403AndAuditsDenied(ClinicalOrgRole role)
    {
        var persistence = new FakeMetricsPersistence();
        var audit = new FakeAuditWriter();
        var clock = new FixedTimeProvider(DateTimeOffset.Parse("2026-12-02T20:10:00-06:00"));

        var handler = new GetClinicEncountersMetricHandler(persistence, audit, clock);

        var ex = await Assert.ThrowsAsync<ClinicalApplicationException>(() =>
            handler.HandleAsync(MakeAuth(role), null, null, CancellationToken.None));

        Assert.Equal(ClinicalErrorCode.PermissionDenied, ex.ErrorCode);
        var evt = Assert.Single(audit.Events);
        Assert.Equal(ClinicalAuditOutcome.Denied, evt.Event.Outcome);
        Assert.Equal("FORBIDDEN_METRICS_ROLE", evt.Event.ReasonCode);
    }
}
