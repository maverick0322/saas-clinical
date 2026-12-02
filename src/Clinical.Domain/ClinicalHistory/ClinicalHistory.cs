using Clinical.Domain.Common;

namespace Clinical.Domain.ClinicalHistory;

/// <summary>
/// Common general clinical history header anchored 1:1 to a <see cref="ClinicalRecords.ClinicalRecord"/>.
/// Does not load allergies or medical history collections by default.
/// </summary>
public sealed class ClinicalHistory
{
    private ClinicalHistory(
        Guid clinicalRecordId,
        BloodType? bloodType,
        ClinicalInformationSource? bloodTypeSource,
        DateTimeOffset? bloodTypeRecordedAt,
        Guid? bloodTypeRecordedBy,
        bool? noKnownAllergies,
        DateTimeOffset? noKnownAllergiesRecordedAt,
        Guid? noKnownAllergiesRecordedBy,
        DateTimeOffset createdAt,
        Guid createdBy,
        DateTimeOffset? updatedAt,
        Guid? updatedBy,
        Guid concurrencyStamp)
    {
        ClinicalRecordId = clinicalRecordId;
        BloodType = bloodType;
        BloodTypeSource = bloodTypeSource;
        BloodTypeRecordedAt = bloodTypeRecordedAt;
        BloodTypeRecordedBy = bloodTypeRecordedBy;
        NoKnownAllergies = noKnownAllergies;
        NoKnownAllergiesRecordedAt = noKnownAllergiesRecordedAt;
        NoKnownAllergiesRecordedBy = noKnownAllergiesRecordedBy;
        CreatedAt = createdAt;
        CreatedBy = createdBy;
        UpdatedAt = updatedAt;
        UpdatedBy = updatedBy;
        ConcurrencyStamp = concurrencyStamp;
    }

    public Guid ClinicalRecordId { get; }
    public BloodType? BloodType { get; private set; }
    public ClinicalInformationSource? BloodTypeSource { get; private set; }
    public DateTimeOffset? BloodTypeRecordedAt { get; private set; }
    public Guid? BloodTypeRecordedBy { get; private set; }
    public bool? NoKnownAllergies { get; private set; }
    public DateTimeOffset? NoKnownAllergiesRecordedAt { get; private set; }
    public Guid? NoKnownAllergiesRecordedBy { get; private set; }
    public DateTimeOffset CreatedAt { get; }
    public Guid CreatedBy { get; }
    public DateTimeOffset? UpdatedAt { get; private set; }
    public Guid? UpdatedBy { get; private set; }
    public Guid ConcurrencyStamp { get; private set; }

    public static ClinicalHistory Create(
        Guid clinicalRecordId,
        DateTimeOffset utcNow,
        Guid createdBy,
        Guid concurrencyStamp)
    {
        DomainTextValidation.RequireNonEmptyGuid(clinicalRecordId, "INVALID_CLINICAL_RECORD_ID", "ClinicalRecordId");
        DomainTextValidation.RequireNonEmptyGuid(createdBy, "INVALID_ACTOR_ID", "CreatedBy");
        DomainTextValidation.RequireNonEmptyGuid(concurrencyStamp, "INVALID_CONCURRENCY_STAMP", "ConcurrencyStamp");

        return new ClinicalHistory(
            clinicalRecordId,
            bloodType: null,
            bloodTypeSource: null,
            bloodTypeRecordedAt: null,
            bloodTypeRecordedBy: null,
            noKnownAllergies: null,
            noKnownAllergiesRecordedAt: null,
            noKnownAllergiesRecordedBy: null,
            ClinicalClock.NormalizeUtc(utcNow),
            createdBy,
            updatedAt: null,
            updatedBy: null,
            concurrencyStamp);
    }

    public static ClinicalHistory Rehydrate(
        Guid clinicalRecordId,
        BloodType? bloodType,
        DateTimeOffset? bloodTypeRecordedAt,
        Guid? bloodTypeRecordedBy,
        bool? noKnownAllergies,
        DateTimeOffset? noKnownAllergiesRecordedAt,
        Guid? noKnownAllergiesRecordedBy,
        DateTimeOffset createdAt,
        Guid createdBy,
        DateTimeOffset? updatedAt,
        Guid? updatedBy,
        Guid concurrencyStamp,
        ClinicalInformationSource? bloodTypeSource = null)
    {
        DomainTextValidation.RequireNonEmptyGuid(clinicalRecordId, "INVALID_CLINICAL_RECORD_ID", "ClinicalRecordId");
        DomainTextValidation.RequireNonEmptyGuid(createdBy, "INVALID_ACTOR_ID", "CreatedBy");
        DomainTextValidation.RequireNonEmptyGuid(concurrencyStamp, "INVALID_CONCURRENCY_STAMP", "ConcurrencyStamp");

        ValidateBloodTypeTraceability(bloodType, bloodTypeRecordedAt, bloodTypeRecordedBy);
        if (bloodTypeSource.HasValue && !Enum.IsDefined(bloodTypeSource.Value))
        {
            throw new ClinicalDomainException("INVALID_INFORMATION_SOURCE", "BloodTypeSource value is not supported.");
        }
        ValidateAllergyDeclarationTraceability(noKnownAllergies, noKnownAllergiesRecordedAt, noKnownAllergiesRecordedBy);

        var nCreatedAt = ClinicalClock.NormalizeUtc(createdAt);
        var nUpdatedAt = updatedAt.HasValue ? ClinicalClock.NormalizeUtc(updatedAt.Value) : (DateTimeOffset?)null;
        ValidateAuditPair(nCreatedAt, nUpdatedAt, updatedBy);

        return new ClinicalHistory(
            clinicalRecordId,
            bloodType,
            bloodTypeSource,
            bloodTypeRecordedAt.HasValue ? ClinicalClock.NormalizeUtc(bloodTypeRecordedAt.Value) : null,
            bloodTypeRecordedBy,
            noKnownAllergies,
            noKnownAllergiesRecordedAt.HasValue ? ClinicalClock.NormalizeUtc(noKnownAllergiesRecordedAt.Value) : null,
            noKnownAllergiesRecordedBy,
            nCreatedAt,
            createdBy,
            nUpdatedAt,
            updatedBy,
            concurrencyStamp);
    }

    private static void ValidateBloodTypeTraceability(
        BloodType? bloodType,
        DateTimeOffset? bloodTypeRecordedAt,
        Guid? bloodTypeRecordedBy)
    {
        if (bloodType.HasValue && !Enum.IsDefined(bloodType.Value))
        {
            throw new ClinicalDomainException("INVALID_BLOOD_TYPE", "Blood type value is not supported.");
        }

        if (bloodTypeRecordedAt.HasValue != bloodTypeRecordedBy.HasValue)
        {
            throw new ClinicalDomainException("INVALID_BLOOD_TYPE_TRACEABILITY", "BloodTypeRecordedAt and BloodTypeRecordedBy must be provided together.");
        }

        if (bloodTypeRecordedBy.HasValue && bloodTypeRecordedBy.Value == Guid.Empty)
        {
            throw new ClinicalDomainException("INVALID_ACTOR_ID", "BloodTypeRecordedBy cannot be empty.");
        }
    }

    private static void ValidateAllergyDeclarationTraceability(
        bool? noKnownAllergies,
        DateTimeOffset? recordedAt,
        Guid? recordedBy)
    {
        if (noKnownAllergies == false)
        {
            throw new ClinicalDomainException("INVALID_NO_KNOWN_ALLERGIES", "NoKnownAllergies cannot be false; use null when absent.");
        }

        if (recordedAt.HasValue != recordedBy.HasValue)
        {
            throw new ClinicalDomainException("INVALID_ALLERGY_DECLARATION_TRACEABILITY", "NoKnownAllergiesRecordedAt and NoKnownAllergiesRecordedBy must be provided together.");
        }

        if (noKnownAllergies == true && !recordedAt.HasValue)
        {
            throw new ClinicalDomainException("INVALID_ALLERGY_DECLARATION_TRACEABILITY", "NoKnownAllergies declaration requires timestamp and actor.");
        }

        if (noKnownAllergies is null && recordedAt.HasValue)
        {
            throw new ClinicalDomainException("INVALID_ALLERGY_DECLARATION_TRACEABILITY", "Declaration traceability cannot exist without an active declaration.");
        }

        if (recordedBy.HasValue && recordedBy.Value == Guid.Empty)
        {
            throw new ClinicalDomainException("INVALID_ACTOR_ID", "NoKnownAllergiesRecordedBy cannot be empty.");
        }
    }

    private static void ValidateAuditPair(
        DateTimeOffset createdAt,
        DateTimeOffset? updatedAt,
        Guid? updatedBy)
    {
        if (updatedAt.HasValue != updatedBy.HasValue)
        {
            throw new ClinicalDomainException("INVALID_AUDIT_METADATA", "UpdatedAt and UpdatedBy must be provided together.");
        }

        if (updatedAt.HasValue && updatedAt.Value < createdAt)
        {
            throw new ClinicalDomainException("INVALID_UPDATE_TIMESTAMP", "Updated timestamp cannot precede creation timestamp.");
        }

        if (updatedBy.HasValue && updatedBy.Value == Guid.Empty)
        {
            throw new ClinicalDomainException("INVALID_ACTOR_ID", "UpdatedBy cannot be empty.");
        }
    }

    public void RecordBloodType(
        BloodType? bloodType,
        DateTimeOffset utcNow,
        Guid recordedBy,
        Guid newConcurrencyStamp,
        ClinicalInformationSource? source = null)
    {
        if (bloodType.HasValue && !Enum.IsDefined(bloodType.Value))
        {
            throw new ClinicalDomainException("INVALID_BLOOD_TYPE", "Blood type value is not supported.");
        }

        if (source.HasValue && !Enum.IsDefined(source.Value))
        {
            throw new ClinicalDomainException("INVALID_INFORMATION_SOURCE", "Clinical information source is not supported.");
        }

        var normalizedNow = NormalizeAndValidateMutationTimestamp(utcNow, recordedBy, newConcurrencyStamp);

        BloodType = bloodType;
        BloodTypeSource = source;
        BloodTypeRecordedAt = normalizedNow;
        BloodTypeRecordedBy = recordedBy;
        UpdatedAt = normalizedNow;
        UpdatedBy = recordedBy;
        ConcurrencyStamp = newConcurrencyStamp;
    }

    public void DeclareNoKnownAllergies(
        int existingAllergyCount,
        DateTimeOffset utcNow,
        Guid declaredBy,
        Guid newConcurrencyStamp)
    {
        if (existingAllergyCount < 0)
        {
            throw new ClinicalDomainException("INVALID_ALLERGY_COUNT", "Allergy count cannot be negative.");
        }

        if (existingAllergyCount > 0)
        {
            throw new ClinicalDomainException(
                "ALLERGIES_ALREADY_RECORDED",
                "Cannot declare no known allergies when recorded allergies already exist.");
        }

        var normalizedNow = NormalizeAndValidateMutationTimestamp(utcNow, declaredBy, newConcurrencyStamp);

        NoKnownAllergies = true;
        NoKnownAllergiesRecordedAt = normalizedNow;
        NoKnownAllergiesRecordedBy = declaredBy;
        UpdatedAt = normalizedNow;
        UpdatedBy = declaredBy;
        ConcurrencyStamp = newConcurrencyStamp;
    }

    public void TouchForNewAllergy(
        DateTimeOffset utcNow,
        Guid recordedBy,
        Guid newConcurrencyStamp)
    {
        var normalizedNow = NormalizeAndValidateMutationTimestamp(utcNow, recordedBy, newConcurrencyStamp);

        if (NoKnownAllergies == true)
        {
            NoKnownAllergies = null;
            NoKnownAllergiesRecordedAt = null;
            NoKnownAllergiesRecordedBy = null;
        }

        UpdatedAt = normalizedNow;
        UpdatedBy = recordedBy;
        ConcurrencyStamp = newConcurrencyStamp;
    }

    public AllergyStatus ResolveAllergyStatus(int recordedAllergyCount)
    {
        if (recordedAllergyCount > 0)
        {
            return AllergyStatus.HasRecordedAllergies;
        }

        return NoKnownAllergies == true
            ? AllergyStatus.NoKnownAllergies
            : AllergyStatus.Unknown;
    }

    private DateTimeOffset NormalizeAndValidateMutationTimestamp(
        DateTimeOffset utcNow,
        Guid actorAccountId,
        Guid newConcurrencyStamp)
    {
        DomainTextValidation.RequireNonEmptyGuid(actorAccountId, "INVALID_ACTOR_ID", "ActorAccountId");
        DomainTextValidation.RequireNonEmptyGuid(newConcurrencyStamp, "INVALID_CONCURRENCY_STAMP", "ConcurrencyStamp");

        var normalizedNow = ClinicalClock.NormalizeUtc(utcNow);
        if (normalizedNow < CreatedAt)
        {
            throw new ClinicalDomainException("INVALID_UPDATE_TIMESTAMP", "Updated timestamp cannot precede creation timestamp.");
        }

        return normalizedNow;
    }
}
