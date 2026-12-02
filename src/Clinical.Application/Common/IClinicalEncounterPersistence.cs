using Clinical.Application.Authorization;
using Clinical.Domain.Encounters;
using Clinical.Domain.Preparations;

namespace Clinical.Application.Common;

public sealed record EncounterPage(
    IReadOnlyList<ClinicalEncounter> Items,
    int TotalCount,
    int Page,
    int PageSize);

public sealed record EncounterStartResult(
    ClinicalEncounter Encounter,
    PatientPreparation? ReviewedPreparation);

public interface IClinicalEncounterPersistence
{
    Task<Guid?> GetRecordPatientIdAuthorizedAsync(
        Guid tenantId,
        Guid clinicalRecordId,
        ClinicalPatientAccessScope accessScope,
        CancellationToken cancellationToken);

    Task<EncounterStartResult> StartAsync(
        Guid tenantId,
        Guid clinicalRecordId,
        ClinicalPatientAccessScope accessScope,
        ClinicalEncounter encounter,
        Guid? preparationIdToReview,
        Guid? expectedPreparationConcurrencyStamp,
        DateTimeOffset utcNow,
        ClinicalAuditEvent auditEvent,
        ClinicalAuditEvent? preparationReviewAuditEvent,
        CancellationToken cancellationToken);

    Task<EncounterPage?> ListByRecordAsync(
        Guid tenantId,
        Guid clinicalRecordId,
        ClinicalPatientAccessScope accessScope,
        int page,
        int pageSize,
        CancellationToken cancellationToken);

    Task<ClinicalEncounter?> GetByIdAsync(
        Guid tenantId,
        Guid encounterId,
        ClinicalPatientAccessScope accessScope,
        CancellationToken cancellationToken);

    Task<ClinicalEncounter> FinalizeAsync(
        Guid tenantId,
        Guid encounterId,
        Guid expectedConcurrencyStamp,
        Guid actorAccountId,
        ClinicalPatientAccessScope accessScope,
        DateTimeOffset utcNow,
        ClinicalAuditEvent auditEvent,
        CancellationToken cancellationToken);
}
