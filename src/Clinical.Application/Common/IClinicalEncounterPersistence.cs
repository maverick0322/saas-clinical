using Clinical.Application.Authorization;
using Clinical.Domain.Encounters;
using Clinical.Domain.Preparations;

namespace Clinical.Application.Common;

public sealed record EncounterPage(
    IReadOnlyList<ClinicalEncounter> Items,
    int TotalCount,
    int Page,
    int PageSize);

public sealed record BillableEncounterItem(
    Guid EncounterId,
    Guid PatientId,
    string PatientCode,
    string PatientFullName,
    Guid SpecialistAccountId,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? FinalizedAtUtc);

public sealed record BillableEncounterPage(
    IReadOnlyList<BillableEncounterItem> Items,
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

    Task<BillableEncounterPage> ListBillableAsync(
        Guid tenantId,
        ClinicalPatientAccessScope accessScope,
        int page,
        int pageSize,
        CancellationToken cancellationToken);
}
