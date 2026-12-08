using Clinical.Application.Authorization;
using Clinical.Application.Common;
using Clinical.Application.Features.Interoperability;
using Clinical.Domain.Common;
using Clinical.Domain.Encounters;
using Xunit;

namespace Clinical.UnitTests;

public sealed class ClinicalInteroperabilityUnitTests
{
    [Fact]
    public void Gmt6DateFilter_ParsesStrictDatesAndComputesHalfOpenUtcBounds()
    {
        var range = ClinicalGmt6DateFilter.ParseRange("2026-12-01", "2026-12-02");
        Assert.Equal("2026-12-01", range.NormalizedFromDateGmt6);
        Assert.Equal("2026-12-02", range.NormalizedToDateGmt6);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 6, 0, 0, TimeSpan.Zero), range.FromUtc);
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 6, 0, 0, TimeSpan.Zero), range.ToExclusiveUtc);

        Assert.Throws<ClinicalApplicationException>(() => ClinicalGmt6DateFilter.ParseRange("2026-12-05", "2026-12-01"));
        Assert.Throws<ClinicalApplicationException>(() => ClinicalGmt6DateFilter.ParseRange("2026/12/01", null));
    }

    [Fact]
    public async Task EvaluateInternalAccessHandler_EnforcesRoleCapabilityMatrix()
    {
        var tenantId = Guid.NewGuid();
        var specId = Guid.NewGuid();
        var otherSpecId = Guid.NewGuid();
        var auxId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        var patientId = Guid.NewGuid();
        var recordId = Guid.NewGuid();

        var handler = new EvaluateInternalAccessHandler(
            new EffectiveAuthorizationResolver(
                new StubPlatformClient(tenantId),
                new StubIdentityClient(tenantId, specId, auxId, adminId)),
            new StubInteropPersistence(patientId, recordId, specId));

        // Especialista with primary link: allowed to read agenda & upload/read documents, forbidden to manage appointments or billing
        Assert.Equal(
            InternalAccessOutcome.Allowed,
            (await handler.EvaluatePatientAccessAsync(tenantId, specId, "ESPECIALISTA", patientId, null, null, InternalAccessCapability.AgendaReadAppointment, "c1", CancellationToken.None)).Outcome);
        Assert.Equal(
            InternalAccessOutcome.Denied,
            (await handler.EvaluatePatientAccessAsync(tenantId, specId, "ESPECIALISTA", patientId, null, null, InternalAccessCapability.AgendaManageAppointment, "c2", CancellationToken.None)).Outcome);
        Assert.Equal(
            InternalAccessOutcome.Denied,
            (await handler.EvaluatePatientAccessAsync(tenantId, specId, "ESPECIALISTA", patientId, null, null, InternalAccessCapability.BillingReadPatientBilling, "c3", CancellationToken.None)).Outcome);
        Assert.Equal(
            InternalAccessOutcome.Allowed,
            (await handler.EvaluatePatientAccessAsync(tenantId, specId, "ESPECIALISTA", patientId, null, null, InternalAccessCapability.DocumentsUploadStudy, "c4", CancellationToken.None)).Outcome);

        // Auxiliar linked to specId: allowed to read documents & billing & agenda, forbidden to upload documents
        Assert.Equal(
            InternalAccessOutcome.Allowed,
            (await handler.EvaluatePatientAccessAsync(tenantId, auxId, "AUXILIAR", patientId, null, null, InternalAccessCapability.DocumentsReadStudy, "c5", CancellationToken.None)).Outcome);
        Assert.Equal(
            InternalAccessOutcome.Denied,
            (await handler.EvaluatePatientAccessAsync(tenantId, auxId, "AUXILIAR", patientId, null, null, InternalAccessCapability.DocumentsUploadStudy, "c6", CancellationToken.None)).Outcome);
        Assert.Equal(
            InternalAccessOutcome.Allowed,
            (await handler.EvaluatePatientAccessAsync(tenantId, auxId, "AUXILIAR", patientId, null, null, InternalAccessCapability.BillingManageBilling, "c7", CancellationToken.None)).Outcome);

        // AdminClinica: allowed for Agenda read and Billing, forbidden for AgendaManageAppointment and Documents
        Assert.Equal(
            InternalAccessOutcome.Allowed,
            (await handler.EvaluatePatientAccessAsync(tenantId, adminId, "ADMIN_CLINICA", patientId, null, null, InternalAccessCapability.AgendaReadAppointment, "c8a", CancellationToken.None)).Outcome);
        var adminManage = await handler.EvaluatePatientAccessAsync(tenantId, adminId, "ADMIN_CLINICA", patientId, null, null, InternalAccessCapability.AgendaManageAppointment, "c8b", CancellationToken.None);
        Assert.Equal(InternalAccessOutcome.Denied, adminManage.Outcome);
        Assert.Equal("FORBIDDEN_AGENDA_ROLE", adminManage.ReasonCode);
        Assert.Equal(
            InternalAccessOutcome.Denied,
            (await handler.EvaluatePatientAccessAsync(tenantId, adminId, "ADMIN_CLINICA", patientId, null, null, InternalAccessCapability.DocumentsReadStudy, "c9", CancellationToken.None)).Outcome);

        // Auxiliar linked to specId: allowed to manage appointment when primary specialist is assigned
        var auxManage = await handler.EvaluatePatientAccessAsync(tenantId, auxId, "AUXILIAR", patientId, null, null, InternalAccessCapability.AgendaManageAppointment, "c9b", CancellationToken.None);
        Assert.Equal(InternalAccessOutcome.Allowed, auxManage.Outcome);

        // Auxiliar cannot manage appointment when patient has no active primary specialist
        var unassignedHandler = new EvaluateInternalAccessHandler(
            new EffectiveAuthorizationResolver(
                new StubPlatformClient(tenantId),
                new StubIdentityClient(tenantId, specId, auxId, adminId)),
            new StubInteropPersistence(patientId, recordId, null));
        var auxUnassigned = await unassignedHandler.EvaluatePatientAccessAsync(tenantId, auxId, "AUXILIAR", patientId, null, null, InternalAccessCapability.AgendaManageAppointment, "c9c", CancellationToken.None);
        Assert.Equal(InternalAccessOutcome.Denied, auxUnassigned.Outcome);
        Assert.Equal("PRIMARY_ASSIGNMENT_REQUIRED", auxUnassigned.ReasonCode);

        // Unlinked specialist denied
        Assert.Equal(
            InternalAccessOutcome.Denied,
            (await handler.EvaluatePatientAccessAsync(tenantId, otherSpecId, "ESPECIALISTA", patientId, null, null, InternalAccessCapability.DocumentsReadStudy, "c10", CancellationToken.None)).Outcome);
    }

    private sealed class StubPlatformClient(Guid tenantId) : IPlatformTenantAccessClient
    {
        public Task<PlatformTenantAccessDecision> GetTenantAccessStateAsync(Guid requestedTenantId, CancellationToken cancellationToken) =>
            Task.FromResult(new PlatformTenantAccessDecision(tenantId, "ACTIVA", true));
    }

    private sealed class StubIdentityClient(Guid tenantId, Guid specId, Guid auxId, Guid adminId) : IIdentityDirectoryClient
    {
        public Task<IdentityAccountContext> GetAccountAuthorizationContextAsync(Guid requestedTenantId, Guid accountId, CancellationToken cancellationToken)
        {
            if (accountId == adminId)
            {
                return Task.FromResult(new IdentityAccountContext(tenantId, adminId, ClinicalOrgRole.AdminClinica, true, false, true, true, true, true, new HashSet<Guid>()));
            }
            if (accountId == auxId)
            {
                return Task.FromResult(new IdentityAccountContext(tenantId, auxId, ClinicalOrgRole.Auxiliar, true, false, true, true, false, false, new HashSet<Guid> { specId }));
            }
            var role = ClinicalOrgRole.Especialista;
            return Task.FromResult(new IdentityAccountContext(tenantId, accountId, role, true, false, true, false, false, true, new HashSet<Guid>()));
        }

        public Task<IdentitySpecialistSummary?> GetSpecialistAsync(Guid requestedTenantId, Guid specialistId, CancellationToken cancellationToken) =>
            Task.FromResult<IdentitySpecialistSummary?>(null);
    }

    private sealed class StubInteropPersistence(Guid patientId, Guid recordId, Guid? specId) : IClinicalInteroperabilityPersistence
    {
        public Task<PatientAccessTargetInfo> GetPatientAccessTargetAsync(Guid tenantId, Guid requestedPatientId, Guid? expectedRecordId, Guid? expectedEncounterId, CancellationToken cancellationToken) =>
            Task.FromResult(requestedPatientId == patientId
                ? new PatientAccessTargetInfo(
                    true,
                    recordId,
                    true,
                    specId,
                    specId.HasValue ? new HashSet<Guid> { specId.Value } : new HashSet<Guid>())
                : new PatientAccessTargetInfo(false, null, false, null, new HashSet<Guid>()));

        public Task<IReadOnlySet<Guid>> GetAuthorizedPatientIdsAsync(Guid tenantId, ClinicalPatientAccessScope accessScope, int maxLimit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlySet<Guid>>(new HashSet<Guid>());

        public Task<EncounterSummaryInfo?> GetEncounterSummaryAsync(Guid tenantId, Guid encounterId, CancellationToken cancellationToken) =>
            Task.FromResult<EncounterSummaryInfo?>(null);
    }
}
