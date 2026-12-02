using Clinical.Application.Authorization;
using Clinical.Domain.ClinicalRecords;
using Clinical.Domain.Patients;

namespace Clinical.Application.Common;

public sealed record PatientRecordLookup(Patient Patient, Guid ClinicalRecordId);

public sealed record PatientSearchCriteria(
    string? ExactPatientCode,
    IReadOnlyList<string> NameTokens,
    int Page,
    int PageSize);

public sealed record PatientSearchItem(
    Guid PatientId,
    Guid ClinicalRecordId,
    string PatientCode,
    string FullName,
    int BirthYear);

public sealed record PatientSearchPage(
    IReadOnlyList<PatientSearchItem> Items,
    int TotalCount,
    int Page,
    int PageSize);

public sealed record DuplicateCandidateSnapshot(
    Guid PatientId,
    Guid ClinicalRecordId,
    string PatientCode,
    string FullName,
    DateOnly BirthDate);

public sealed record DuplicateCandidatesPage(
    IReadOnlyList<DuplicateCandidateSnapshot> Candidates,
    bool IsInconclusive);

public interface IPatientPersistence
{
    Task<(Patient Patient, ClinicalRecord ClinicalRecord)> RegisterWithClinicalRecordAsync(
        TenantExecutionContext context,
        Func<string, (Patient Patient, ClinicalRecord ClinicalRecord)> factory,
        CancellationToken cancellationToken,
        ClinicalAuditEvent? auditEvent = null);

    Task<PatientRecordLookup?> GetByIdAsync(
        TenantExecutionContext context,
        Guid patientId,
        CancellationToken cancellationToken,
        ClinicalPatientAccessScope? accessScope = null);

    Task<PatientRecordLookup?> GetByCodeAsync(
        TenantExecutionContext context,
        string patientCode,
        CancellationToken cancellationToken);

    Task<PatientSearchPage> SearchAsync(
        TenantExecutionContext context,
        PatientSearchCriteria criteria,
        CancellationToken cancellationToken,
        ClinicalPatientAccessScope? accessScope = null);

    Task<DuplicateCandidatesPage> FindCandidatesBySearchNameAsync(
        TenantExecutionContext context,
        string normalizedSearchName,
        int maxCandidates,
        CancellationToken cancellationToken,
        ClinicalPatientAccessScope? accessScope = null);

    Task<PatientRecordLookup> UpdateAdministrativeAsync(
        TenantExecutionContext context,
        Guid patientId,
        Guid expectedConcurrencyStamp,
        Action<Patient> applyUpdate,
        CancellationToken cancellationToken,
        ClinicalAuditEvent? auditEvent = null,
        ClinicalPatientAccessScope? accessScope = null);
}
