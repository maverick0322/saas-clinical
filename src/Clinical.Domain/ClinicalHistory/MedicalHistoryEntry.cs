using Clinical.Domain.Common;

namespace Clinical.Domain.ClinicalHistory;

/// <summary>
/// General medical history or usual medication entry anchored to a patient's clinical history.
/// </summary>
public sealed class MedicalHistoryEntry
{
    public const int DescriptionMaxLength = 4000;
    public const int CorrectionReasonMaxLength = 1000;

    private MedicalHistoryEntry(
        Guid id,
        Guid clinicalRecordId,
        MedicalHistoryCategory category,
        string description,
        ClinicalInformationSource source,
        DateTimeOffset recordedAt,
        Guid recordedBy,
        Guid? supersedesId,
        Guid? supersededById,
        DateTimeOffset? supersededAt,
        Guid? supersededBy,
        string? correctionReason)
    {
        Id = id;
        ClinicalRecordId = clinicalRecordId;
        Category = category;
        Description = description;
        Source = source;
        RecordedAt = recordedAt;
        RecordedBy = recordedBy;
        SupersedesId = supersedesId;
        SupersededById = supersededById;
        SupersededAt = supersededAt;
        SupersededBy = supersededBy;
        CorrectionReason = correctionReason;
    }

    public Guid Id { get; }
    public Guid ClinicalRecordId { get; }
    public MedicalHistoryCategory Category { get; }
    public string Description { get; }
    public ClinicalInformationSource Source { get; }
    public DateTimeOffset RecordedAt { get; }
    public Guid RecordedBy { get; }
    public Guid? SupersedesId { get; }
    public Guid? SupersededById { get; private set; }
    public DateTimeOffset? SupersededAt { get; private set; }
    public Guid? SupersededBy { get; private set; }
    public string? CorrectionReason { get; }
    public bool IsCurrent => SupersededAt is null;

    public static MedicalHistoryEntry Create(
        Guid id,
        Guid clinicalRecordId,
        MedicalHistoryCategory category,
        string description,
        ClinicalInformationSource source,
        DateTimeOffset utcNow,
        Guid recordedBy) =>
        CreateInternal(id, clinicalRecordId, category, description, source, utcNow, recordedBy, supersedesId: null, correctionReason: null);

    public static MedicalHistoryEntry CreateCorrection(
        Guid id,
        Guid clinicalRecordId,
        Guid supersedesId,
        MedicalHistoryCategory category,
        string description,
        ClinicalInformationSource source,
        string correctionReason,
        DateTimeOffset utcNow,
        Guid recordedBy)
    {
        DomainTextValidation.RequireNonEmptyGuid(supersedesId, "INVALID_SUPERSEDES_ID", "SupersedesId");
        var nReason = DomainTextValidation.RequireMultiLine(correctionReason, CorrectionReasonMaxLength, "INVALID_CORRECTION_REASON", "CorrectionReason");
        return CreateInternal(id, clinicalRecordId, category, description, source, utcNow, recordedBy, supersedesId, nReason);
    }

    public static MedicalHistoryEntry Rehydrate(
        Guid id,
        Guid clinicalRecordId,
        MedicalHistoryCategory category,
        string description,
        ClinicalInformationSource source,
        DateTimeOffset recordedAt,
        Guid recordedBy,
        Guid? supersedesId = null,
        Guid? supersededById = null,
        DateTimeOffset? supersededAt = null,
        Guid? supersededBy = null,
        string? correctionReason = null) =>
        new(
            id,
            clinicalRecordId,
            category,
            description,
            source,
            ClinicalClock.NormalizeUtc(recordedAt),
            recordedBy,
            supersedesId,
            supersededById,
            supersededAt.HasValue ? ClinicalClock.NormalizeUtc(supersededAt.Value) : null,
            supersededBy,
            correctionReason);

    public void MarkSuperseded(Guid replacementId, DateTimeOffset utcNow, Guid actorAccountId)
    {
        if (!IsCurrent)
        {
            throw new ClinicalDomainException("MEDICAL_ENTRY_ALREADY_SUPERSEDED", "This medical history entry has already been superseded.");
        }

        DomainTextValidation.RequireNonEmptyGuid(replacementId, "INVALID_REPLACEMENT_ID", "SupersededById");
        DomainTextValidation.RequireNonEmptyGuid(actorAccountId, "INVALID_ACTOR_ID", "SupersededBy");

        SupersededById = replacementId;
        SupersededAt = ClinicalClock.NormalizeUtc(utcNow);
        SupersededBy = actorAccountId;
    }

    private static MedicalHistoryEntry CreateInternal(
        Guid id,
        Guid clinicalRecordId,
        MedicalHistoryCategory category,
        string description,
        ClinicalInformationSource source,
        DateTimeOffset utcNow,
        Guid recordedBy,
        Guid? supersedesId,
        string? correctionReason)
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
            recordedBy,
            supersedesId,
            supersededById: null,
            supersededAt: null,
            supersededBy: null,
            correctionReason);
    }
}
