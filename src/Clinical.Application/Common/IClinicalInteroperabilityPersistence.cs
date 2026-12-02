using Clinical.Application.Authorization;
using Clinical.Domain.Encounters;

namespace Clinical.Application.Common;

public sealed record PatientAccessTargetInfo(
    bool PatientExists,
    Guid? RecordId,
    bool EncounterExists,
    Guid? ActivePrimarySpecialistId,
    IReadOnlySet<Guid> ActiveClinicalSpecialistIds);

public sealed record EncounterSummaryInfo(
    Guid EncounterId,
    Guid TenantId,
    Guid RecordId,
    Guid PatientId,
    Guid SpecialistId,
    EncounterStatus Status,
    DateTimeOffset? EndedAtUtc);

public interface IClinicalInteroperabilityPersistence
{
    Task<PatientAccessTargetInfo> GetPatientAccessTargetAsync(
        Guid tenantId,
        Guid patientId,
        Guid? expectedRecordId,
        Guid? expectedEncounterId,
        CancellationToken cancellationToken);

    Task<IReadOnlySet<Guid>> GetAuthorizedPatientIdsAsync(
        Guid tenantId,
        ClinicalPatientAccessScope accessScope,
        int maxLimit,
        CancellationToken cancellationToken);

    Task<EncounterSummaryInfo?> GetEncounterSummaryAsync(
        Guid tenantId,
        Guid encounterId,
        CancellationToken cancellationToken);
}
