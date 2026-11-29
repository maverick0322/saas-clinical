using Clinical.Domain.ClinicalHistory;

namespace Clinical.Application.Common;

public sealed record ClinicalHistoryDetails(
    Domain.ClinicalHistory.ClinicalHistory History,
    IReadOnlyList<Allergy> Allergies,
    IReadOnlyList<MedicalHistoryEntry> MedicalHistoryEntries);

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
}
