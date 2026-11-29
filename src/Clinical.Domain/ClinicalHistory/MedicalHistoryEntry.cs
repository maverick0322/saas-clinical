using Clinical.Domain.Common;

namespace Clinical.Domain.ClinicalHistory;

/// <summary>
/// General medical history or usual medication entry anchored to a patient's clinical history.
/// </summary>
public sealed class MedicalHistoryEntry
{
    public const int DescriptionMaxLength = 4000;

    private MedicalHistoryEntry(
        Guid id,
        Guid clinicalRecordId,
        MedicalHistoryCategory category,
        string description,
        ClinicalInformationSource source,
        DateTimeOffset recordedAt,
        Guid recordedBy)
    {
        Id = id;
        ClinicalRecordId = clinicalRecordId;
        Category = category;
        Description = description;
        Source = source;
        RecordedAt = recordedAt;
        RecordedBy = recordedBy;
    }

    public Guid Id { get; }
    public Guid ClinicalRecordId { get; }
    public MedicalHistoryCategory Category { get; }
    public string Description { get; }
    public ClinicalInformationSource Source { get; }
    public DateTimeOffset RecordedAt { get; }
    public Guid RecordedBy { get; }

    public static MedicalHistoryEntry Create(
        Guid id,
        Guid clinicalRecordId,
        MedicalHistoryCategory category,
        string description,
        ClinicalInformationSource source,
        DateTimeOffset utcNow,
        Guid recordedBy)
    {
        DomainTextValidation.RequireNonEmptyGuid(id, "INVALID_MEDICAL_HISTORY_ENTRY_ID", "MedicalHistoryEntry Id");
        DomainTextValidation.RequireNonEmptyGuid(clinicalRecordId, "INVALID_CLINICAL_RECORD_ID", "ClinicalRecordId");
        DomainTextValidation.RequireNonEmptyGuid(recordedBy, "INVALID_ACTOR_ID", "RecordedBy");

        if (!Enum.IsDefined(category))
        {
            throw new ClinicalDomainException("INVALID_MEDICAL_HISTORY_CATEGORY", "Medical history category is not supported.");
        }

        if (!Enum.IsDefined(source))
        {
            throw new ClinicalDomainException("INVALID_INFORMATION_SOURCE", "Clinical information source is not supported.");
        }

        var nDescription = DomainTextValidation.RequireMultiLine(
            description,
            DescriptionMaxLength,
            "INVALID_MEDICAL_HISTORY_DESCRIPTION",
            "Description");

        return new MedicalHistoryEntry(
            id,
            clinicalRecordId,
            category,
            nDescription,
            source,
            ClinicalClock.NormalizeUtc(utcNow),
            recordedBy);
    }
}
