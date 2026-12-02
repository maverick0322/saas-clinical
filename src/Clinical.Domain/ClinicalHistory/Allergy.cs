using Clinical.Domain.Common;

namespace Clinical.Domain.ClinicalHistory;

/// <summary>
/// Recorded allergy entry belonging to a patient's general clinical history.
/// </summary>
public sealed class Allergy
{
    public const int AllergenMaxLength = 200;
    public const int ReactionMaxLength = 1000;
    public const int CorrectionReasonMaxLength = 1000;

    private Allergy(
        Guid id,
        Guid clinicalRecordId,
        string allergen,
        string? reaction,
        AllergySeverity? severity,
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
        Allergen = allergen;
        Reaction = reaction;
        Severity = severity;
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
    public string Allergen { get; }
    public string? Reaction { get; }
    public AllergySeverity? Severity { get; }
    public ClinicalInformationSource Source { get; }
    public DateTimeOffset RecordedAt { get; }
    public Guid RecordedBy { get; }
    public Guid? SupersedesId { get; }
    public Guid? SupersededById { get; private set; }
    public DateTimeOffset? SupersededAt { get; private set; }
    public Guid? SupersededBy { get; private set; }
    public string? CorrectionReason { get; }
    public bool IsCurrent => SupersededAt is null;

    public static Allergy Create(
        Guid id,
        Guid clinicalRecordId,
        string allergen,
        string? reaction,
        AllergySeverity? severity,
        ClinicalInformationSource source,
        DateTimeOffset utcNow,
        Guid recordedBy) =>
        CreateInternal(id, clinicalRecordId, allergen, reaction, severity, source, utcNow, recordedBy, supersedesId: null, correctionReason: null);

    public static Allergy CreateCorrection(
        Guid id,
        Guid clinicalRecordId,
        Guid supersedesId,
        string allergen,
        string? reaction,
        AllergySeverity? severity,
        ClinicalInformationSource source,
        string correctionReason,
        DateTimeOffset utcNow,
        Guid recordedBy)
    {
        DomainTextValidation.RequireNonEmptyGuid(supersedesId, "INVALID_SUPERSEDES_ID", "SupersedesId");
        var nReason = DomainTextValidation.RequireMultiLine(correctionReason, CorrectionReasonMaxLength, "INVALID_CORRECTION_REASON", "CorrectionReason");
        return CreateInternal(id, clinicalRecordId, allergen, reaction, severity, source, utcNow, recordedBy, supersedesId, nReason);
    }

    public static Allergy Rehydrate(
        Guid id,
        Guid clinicalRecordId,
        string allergen,
        string? reaction,
        AllergySeverity? severity,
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
            allergen,
            reaction,
            severity,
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
            throw new ClinicalDomainException("ALLERGY_ALREADY_SUPERSEDED", "This allergy entry has already been superseded.");
        }

        DomainTextValidation.RequireNonEmptyGuid(replacementId, "INVALID_REPLACEMENT_ID", "SupersededById");
        DomainTextValidation.RequireNonEmptyGuid(actorAccountId, "INVALID_ACTOR_ID", "SupersededBy");

        SupersededById = replacementId;
        SupersededAt = ClinicalClock.NormalizeUtc(utcNow);
        SupersededBy = actorAccountId;
    }

    private static Allergy CreateInternal(
        Guid id,
        Guid clinicalRecordId,
        string allergen,
        string? reaction,
        AllergySeverity? severity,
        ClinicalInformationSource source,
        DateTimeOffset utcNow,
        Guid recordedBy,
        Guid? supersedesId,
        string? correctionReason)
    {
        DomainTextValidation.RequireNonEmptyGuid(id, "INVALID_ALLERGY_ID", "Allergy Id");
        DomainTextValidation.RequireNonEmptyGuid(clinicalRecordId, "INVALID_CLINICAL_RECORD_ID", "ClinicalRecordId");
        DomainTextValidation.RequireNonEmptyGuid(recordedBy, "INVALID_ACTOR_ID", "RecordedBy");

        var nAllergen = DomainTextValidation.RequireSingleLine(allergen, AllergenMaxLength, "INVALID_ALLERGEN", "Allergen");
        var nReaction = DomainTextValidation.OptionalMultiLine(reaction, ReactionMaxLength, "INVALID_REACTION", "Reaction");

        if (severity.HasValue && !Enum.IsDefined(severity.Value))
        {
            throw new ClinicalDomainException("INVALID_ALLERGY_SEVERITY", "Allergy severity is not supported.");
        }

        if (!Enum.IsDefined(source))
        {
            throw new ClinicalDomainException("INVALID_INFORMATION_SOURCE", "Clinical information source is not supported.");
        }

        return new Allergy(
            id,
            clinicalRecordId,
            nAllergen,
            nReaction,
            severity,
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
