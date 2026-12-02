using Clinical.Application.Authorization;
using Clinical.Domain.Preparations;

namespace Clinical.Application.Common;

public sealed record PatientPreparationDetails(
    PatientPreparation Preparation,
    IReadOnlyList<PatientPreparationAddendum> Addenda);

public sealed record PatientPreparationPage(
    IReadOnlyList<PatientPreparation> Items,
    int TotalCount,
    int Page,
    int PageSize);

public interface IPatientPreparationPersistence
{
    Task<PatientPreparation> CreateAsync(
        Guid tenantId,
        Guid clinicalRecordId,
        ClinicalPatientAccessScope accessScope,
        PatientPreparation preparation,
        ClinicalAuditEvent auditEvent,
        CancellationToken cancellationToken);

    Task<PatientPreparationPage?> ListByRecordAsync(
        Guid tenantId,
        Guid clinicalRecordId,
        ClinicalPatientAccessScope accessScope,
        int page,
        int pageSize,
        CancellationToken cancellationToken);

    Task<PatientPreparationDetails?> GetByIdAsync(
        Guid tenantId,
        Guid preparationId,
        ClinicalPatientAccessScope accessScope,
        CancellationToken cancellationToken);

    Task<PatientPreparation> UpdatePendingAsync(
        Guid tenantId,
        Guid preparationId,
        Guid expectedConcurrencyStamp,
        ClinicalPatientAccessScope accessScope,
        string? preliminaryNotes,
        PreparationMeasurements? measurements,
        DateTimeOffset utcNow,
        Guid actorAccountId,
        ClinicalAuditEvent auditEvent,
        CancellationToken cancellationToken);

    Task<PatientPreparation> ReviewAndLinkToEncounterAsync(
        Guid tenantId,
        Guid preparationId,
        Guid encounterId,
        Guid expectedConcurrencyStamp,
        Guid reviewerAccountId,
        ClinicalPatientAccessScope accessScope,
        DateTimeOffset utcNow,
        ClinicalAuditEvent auditEvent,
        CancellationToken cancellationToken);

    Task<PatientPreparationAddendum> AddAddendumAsync(
        Guid tenantId,
        Guid preparationId,
        ClinicalPatientAccessScope accessScope,
        DateTimeOffset utcNow,
        Guid authorAccountId,
        string reason,
        string content,
        Func<PatientPreparationAddendum, ClinicalAuditEvent> auditFactory,
        CancellationToken cancellationToken);
}
