using Clinical.Domain.Common;

namespace Clinical.Domain.ClinicalHistory;

/// <summary>
/// Recorded allergy entry belonging to a patient's general clinical history.
/// </summary>
public sealed class Allergy
{
    public const int AllergenMaxLength = 200;
    public const int ReactionMaxLength = 1000;

    private Allergy(
        Guid id,
        Guid clinicalRecordId,
        string allergen,
        string? reaction,
        AllergySeverity? severity,
        ClinicalInformationSource source,
        DateTimeOffset recordedAt,
        Guid recordedBy)
    {
        Id = id;
        ClinicalRecordId = clinicalRecordId;
        Allergen = allergen;
        Reaction = reaction;
        Severity = severity;
        Source = source;
        RecordedAt = recordedAt;
        RecordedBy = recordedBy;
    }

    public Guid Id { get; }
    public Guid ClinicalRecordId { get; }
    public string Allergen { get; }
    public string? Reaction { get; }
    public AllergySeverity? Severity { get; }
    public ClinicalInformationSource Source { get; }
    public DateTimeOffset RecordedAt { get; }
    public Guid RecordedBy { get; }

    public static Allergy Create(
        Guid id,
        Guid clinicalRecordId,
        string allergen,
        string? reaction,
        AllergySeverity? severity,
        ClinicalInformationSource source,
        DateTimeOffset utcNow,
        Guid recordedBy)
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
            recordedBy);
    }
}
