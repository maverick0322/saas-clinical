using Clinical.Application.Authorization;
using Clinical.Domain.ClinicalHistory;

namespace Clinical.Application.Common;

public sealed record ClinicalHistoryDetails(
    Domain.ClinicalHistory.ClinicalHistory History,
    IReadOnlyList<Allergy> Allergies,
    IReadOnlyList<MedicalHistoryEntry> MedicalHistoryEntries,
    IReadOnlyList<ClinicalHistoryBloodTypeChange>? BloodTypeChanges = null,
    bool IsPersisted = true,
    int? TotalCurrentAllergyCount = null);

public sealed record ClinicalHistoryHeaderMutationResult(
    Domain.ClinicalHistory.ClinicalHistory History,
    int TotalCurrentAllergyCount);

public interface IClinicalHistoryPersistence
{
    Task<bool> ClinicalRecordExistsAsync(
        TenantExecutionContext context,
        Guid clinicalRecordId,
        CancellationToken cancellationToken);

    Task<ClinicalHistoryDetails?> GetByClinicalRecordIdAsync(
        TenantExecutionContext context,
        Guid clinicalRecordId,
        CancellationToken cancellationToken);

    Task<Domain.ClinicalHistory.ClinicalHistory> RecordBloodTypeAsync(
        TenantExecutionContext context,
        Guid clinicalRecordId,
        Guid? expectedConcurrencyStamp,
        DateTimeOffset utcNow,
        Action<Domain.ClinicalHistory.ClinicalHistory> applyMutation,
        CancellationToken cancellationToken);

    Task<Domain.ClinicalHistory.ClinicalHistory> DeclareNoKnownAllergiesAsync(
        TenantExecutionContext context,
        Guid clinicalRecordId,
        Guid? expectedConcurrencyStamp,
        DateTimeOffset utcNow,
        Action<Domain.ClinicalHistory.ClinicalHistory, int> applyMutation,
        CancellationToken cancellationToken);

    Task<(Domain.ClinicalHistory.ClinicalHistory History, Allergy Allergy, int AllergyCount)> AddAllergyAsync(
        TenantExecutionContext context,
        Guid clinicalRecordId,
        Guid? expectedHistoryConcurrencyStamp,
        DateTimeOffset utcNow,
        Func<Domain.ClinicalHistory.ClinicalHistory, Allergy> createAndTouchHistory,
        CancellationToken cancellationToken);

    Task<(Domain.ClinicalHistory.ClinicalHistory History, MedicalHistoryEntry Entry)> AddMedicalHistoryEntryAsync(
        TenantExecutionContext context,
        Guid clinicalRecordId,
        DateTimeOffset utcNow,
        Func<Domain.ClinicalHistory.ClinicalHistory, MedicalHistoryEntry> createEntry,
        CancellationToken cancellationToken);

    Task<ClinicalHistoryDetails?> GetByClinicalRecordIdAuthorizedAsync(
        TenantExecutionContext context,
        Guid clinicalRecordId,
        ClinicalPatientAccessScope accessScope,
        bool includeProfessionalEntries,
        CancellationToken cancellationToken);

    Task<ClinicalHistoryHeaderMutationResult> RecordBloodTypeAuthorizedAsync(
        TenantExecutionContext context,
        Guid clinicalRecordId,
        ClinicalPatientAccessScope accessScope,
        Guid? expectedConcurrencyStamp,
        BloodType? bloodType,
        ClinicalInformationSource source,
        string? changeReason,
        DateTimeOffset utcNow,
        ClinicalAuditEvent auditEvent,
        CancellationToken cancellationToken);

    Task<ClinicalHistoryHeaderMutationResult> DeclareNoKnownAllergiesAuthorizedAsync(
        TenantExecutionContext context,
        Guid clinicalRecordId,
        ClinicalPatientAccessScope accessScope,
        Guid? expectedConcurrencyStamp,
        DateTimeOffset utcNow,
        ClinicalAuditEvent auditEvent,
        CancellationToken cancellationToken);

    Task<(Domain.ClinicalHistory.ClinicalHistory History, Allergy Allergy, int CurrentAllergyCount)> AddAllergyAuthorizedAsync(
        TenantExecutionContext context,
        Guid clinicalRecordId,
        ClinicalPatientAccessScope accessScope,
        Guid? expectedHistoryConcurrencyStamp,
        DateTimeOffset utcNow,
        Func<Domain.ClinicalHistory.ClinicalHistory, Allergy> createAndTouchHistory,
        Func<Allergy, ClinicalAuditEvent> auditFactory,
        CancellationToken cancellationToken);

    Task<(Domain.ClinicalHistory.ClinicalHistory History, MedicalHistoryEntry Entry)> AddMedicalHistoryEntryAuthorizedAsync(
        TenantExecutionContext context,
        Guid clinicalRecordId,
        ClinicalPatientAccessScope accessScope,
        DateTimeOffset utcNow,
        Func<Domain.ClinicalHistory.ClinicalHistory, MedicalHistoryEntry> createEntry,
        Func<MedicalHistoryEntry, ClinicalAuditEvent> auditFactory,
        CancellationToken cancellationToken);

    Task<(Allergy Superseded, Allergy Replacement)> CorrectAllergyAuthorizedAsync(
        TenantExecutionContext context,
        Guid clinicalRecordId,
        Guid allergyId,
        ClinicalPatientAccessScope accessScope,
        bool allowProfessionalSource,
        string allergen,
        string? reaction,
        AllergySeverity? severity,
        ClinicalInformationSource source,
        string correctionReason,
        DateTimeOffset utcNow,
        Func<Allergy, ClinicalAuditEvent> auditFactory,
        CancellationToken cancellationToken);

    Task<(MedicalHistoryEntry Superseded, MedicalHistoryEntry Replacement)> CorrectMedicalHistoryEntryAuthorizedAsync(
        TenantExecutionContext context,
        Guid clinicalRecordId,
        Guid entryId,
        ClinicalPatientAccessScope accessScope,
        bool allowProfessionalSource,
        MedicalHistoryCategory category,
        string description,
        ClinicalInformationSource source,
        string correctionReason,
        DateTimeOffset utcNow,
        Func<MedicalHistoryEntry, ClinicalAuditEvent> auditFactory,
        CancellationToken cancellationToken);
}
