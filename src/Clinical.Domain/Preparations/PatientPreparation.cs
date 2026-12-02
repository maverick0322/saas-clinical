using Clinical.Domain.Common;

namespace Clinical.Domain.Preparations;

public enum PreparationStatus
{
    PendingReview = 1,
    Reviewed = 2
}

public sealed record PreparationMeasurements(
    decimal? WeightKg = null,
    decimal? HeightCm = null,
    decimal? TemperatureCelsius = null,
    int? SystolicBloodPressureMmHg = null,
    int? DiastolicBloodPressureMmHg = null,
    int? HeartRateBpm = null,
    int? RespiratoryRateRpm = null,
    decimal? OxygenSaturationPercent = null,
    decimal? CapillaryGlucoseMgDl = null)
{
    public decimal? Bmi =>
        WeightKg.HasValue && HeightCm.HasValue && HeightCm.Value > 0m
            ? Math.Round(WeightKg.Value / ((HeightCm.Value / 100m) * (HeightCm.Value / 100m)), 2, MidpointRounding.AwayFromZero)
            : null;

    public PreparationMeasurements Validate()
    {
        ValidateRange(WeightKg, 0.2m, 500m, "INVALID_WEIGHT_KG", "WeightKg");
        ValidateRange(HeightCm, 20m, 280m, "INVALID_HEIGHT_CM", "HeightCm");
        ValidateRange(TemperatureCelsius, 25m, 46m, "INVALID_TEMPERATURE_C", "TemperatureCelsius");
        ValidateIntRange(SystolicBloodPressureMmHg, 30, 320, "INVALID_SYSTOLIC_BP", "SystolicBloodPressureMmHg");
        ValidateIntRange(DiastolicBloodPressureMmHg, 20, 220, "INVALID_DIASTOLIC_BP", "DiastolicBloodPressureMmHg");

        if (SystolicBloodPressureMmHg.HasValue != DiastolicBloodPressureMmHg.HasValue)
        {
            throw new ClinicalDomainException(
                "INCOMPLETE_BLOOD_PRESSURE",
                "Systolic and diastolic blood pressure must be provided together.");
        }

        if (SystolicBloodPressureMmHg.HasValue
            && DiastolicBloodPressureMmHg.HasValue
            && SystolicBloodPressureMmHg.Value <= DiastolicBloodPressureMmHg.Value)
        {
            throw new ClinicalDomainException(
                "INVALID_BLOOD_PRESSURE_COHERENCE",
                "Systolic blood pressure must be greater than diastolic blood pressure.");
        }

        ValidateIntRange(HeartRateBpm, 20, 300, "INVALID_HEART_RATE", "HeartRateBpm");
        ValidateIntRange(RespiratoryRateRpm, 4, 100, "INVALID_RESPIRATORY_RATE", "RespiratoryRateRpm");
        ValidateRange(OxygenSaturationPercent, 20m, 100m, "INVALID_OXYGEN_SATURATION", "OxygenSaturationPercent");
        ValidateRange(CapillaryGlucoseMgDl, 10m, 1500m, "INVALID_CAPILLARY_GLUCOSE", "CapillaryGlucoseMgDl");

        return new PreparationMeasurements(
            WeightKg.HasValue ? Math.Round(WeightKg.Value, 2, MidpointRounding.AwayFromZero) : null,
            HeightCm.HasValue ? Math.Round(HeightCm.Value, 2, MidpointRounding.AwayFromZero) : null,
            TemperatureCelsius.HasValue ? Math.Round(TemperatureCelsius.Value, 1, MidpointRounding.AwayFromZero) : null,
            SystolicBloodPressureMmHg,
            DiastolicBloodPressureMmHg,
            HeartRateBpm,
            RespiratoryRateRpm,
            OxygenSaturationPercent.HasValue ? Math.Round(OxygenSaturationPercent.Value, 1, MidpointRounding.AwayFromZero) : null,
            CapillaryGlucoseMgDl.HasValue ? Math.Round(CapillaryGlucoseMgDl.Value, 1, MidpointRounding.AwayFromZero) : null);
    }

    private static void ValidateRange(decimal? value, decimal min, decimal max, string code, string field)
    {
        if (value.HasValue && (value.Value < min || value.Value > max))
        {
            throw new ClinicalDomainException(code, $"{field} must be between {min} and {max}.");
        }
    }

    private static void ValidateIntRange(int? value, int min, int max, string code, string field)
    {
        if (value.HasValue && (value.Value < min || value.Value > max))
        {
            throw new ClinicalDomainException(code, $"{field} must be between {min} and {max}.");
        }
    }
}

public sealed class PatientPreparation
{
    public const int PreliminaryNotesMaxLength = 4000;

    private PatientPreparation(
        Guid id,
        Guid clinicalRecordId,
        Guid? encounterId,
        PreparationStatus status,
        string? preliminaryNotes,
        PreparationMeasurements measurements,
        DateTimeOffset createdAtUtc,
        Guid createdByAccountId,
        DateTimeOffset? updatedAtUtc,
        Guid? updatedByAccountId,
        DateTimeOffset? reviewedAtUtc,
        Guid? reviewedByAccountId,
        Guid concurrencyStamp)
    {
        Id = id;
        ClinicalRecordId = clinicalRecordId;
        EncounterId = encounterId;
        Status = status;
        PreliminaryNotes = preliminaryNotes;
        Measurements = measurements;
        CreatedAtUtc = createdAtUtc;
        CreatedByAccountId = createdByAccountId;
        UpdatedAtUtc = updatedAtUtc;
        UpdatedByAccountId = updatedByAccountId;
        ReviewedAtUtc = reviewedAtUtc;
        ReviewedByAccountId = reviewedByAccountId;
        ConcurrencyStamp = concurrencyStamp;
    }

    public Guid Id { get; }
    public Guid ClinicalRecordId { get; }
    public Guid? EncounterId { get; private set; }
    public PreparationStatus Status { get; private set; }
    public string? PreliminaryNotes { get; private set; }
    public PreparationMeasurements Measurements { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; }
    public Guid CreatedByAccountId { get; }
    public DateTimeOffset? UpdatedAtUtc { get; private set; }
    public Guid? UpdatedByAccountId { get; private set; }
    public DateTimeOffset? ReviewedAtUtc { get; private set; }
    public Guid? ReviewedByAccountId { get; private set; }
    public Guid ConcurrencyStamp { get; private set; }

    public static PatientPreparation Create(
        Guid id,
        Guid clinicalRecordId,
        string? preliminaryNotes,
        PreparationMeasurements? measurements,
        DateTimeOffset utcNow,
        Guid createdByAccountId,
        Guid concurrencyStamp)
    {
        DomainTextValidation.RequireNonEmptyGuid(id, "INVALID_PREPARATION_ID", "Preparation Id");
        DomainTextValidation.RequireNonEmptyGuid(clinicalRecordId, "INVALID_CLINICAL_RECORD_ID", "ClinicalRecordId");
        DomainTextValidation.RequireNonEmptyGuid(createdByAccountId, "INVALID_ACTOR_ID", "CreatedByAccountId");
        DomainTextValidation.RequireNonEmptyGuid(concurrencyStamp, "INVALID_CONCURRENCY_STAMP", "ConcurrencyStamp");

        var nNotes = DomainTextValidation.OptionalMultiLine(preliminaryNotes, PreliminaryNotesMaxLength, "INVALID_PRELIMINARY_NOTES", "PreliminaryNotes");
        var validMeasurements = (measurements ?? new PreparationMeasurements()).Validate();

        return new PatientPreparation(
            id,
            clinicalRecordId,
            encounterId: null,
            PreparationStatus.PendingReview,
            nNotes,
            validMeasurements,
            ClinicalClock.NormalizeUtc(utcNow),
            createdByAccountId,
            updatedAtUtc: null,
            updatedByAccountId: null,
            reviewedAtUtc: null,
            reviewedByAccountId: null,
            concurrencyStamp);
    }

    public static PatientPreparation Rehydrate(
        Guid id,
        Guid clinicalRecordId,
        Guid? encounterId,
        PreparationStatus status,
        string? preliminaryNotes,
        PreparationMeasurements measurements,
        DateTimeOffset createdAtUtc,
        Guid createdByAccountId,
        DateTimeOffset? updatedAtUtc,
        Guid? updatedByAccountId,
        DateTimeOffset? reviewedAtUtc,
        Guid? reviewedByAccountId,
        Guid concurrencyStamp) =>
        new(
            id,
            clinicalRecordId,
            encounterId,
            status,
            preliminaryNotes,
            measurements,
            ClinicalClock.NormalizeUtc(createdAtUtc),
            createdByAccountId,
            updatedAtUtc.HasValue ? ClinicalClock.NormalizeUtc(updatedAtUtc.Value) : null,
            updatedByAccountId,
            reviewedAtUtc.HasValue ? ClinicalClock.NormalizeUtc(reviewedAtUtc.Value) : null,
            reviewedByAccountId,
            concurrencyStamp);

    public void UpdatePreliminary(
        string? preliminaryNotes,
        PreparationMeasurements? measurements,
        DateTimeOffset utcNow,
        Guid updatedByAccountId,
        Guid newConcurrencyStamp)
    {
        if (Status != PreparationStatus.PendingReview)
        {
            throw new ClinicalDomainException(
                "PREPARATION_ALREADY_REVIEWED",
                "A reviewed preparation cannot be edited directly; record an addendum instead.");
        }

        DomainTextValidation.RequireNonEmptyGuid(updatedByAccountId, "INVALID_ACTOR_ID", "UpdatedByAccountId");
        DomainTextValidation.RequireNonEmptyGuid(newConcurrencyStamp, "INVALID_CONCURRENCY_STAMP", "ConcurrencyStamp");

        var normalizedNow = ClinicalClock.NormalizeUtc(utcNow);
        if (normalizedNow < CreatedAtUtc)
        {
            throw new ClinicalDomainException("INVALID_UPDATE_TIMESTAMP", "Updated timestamp cannot precede creation timestamp.");
        }

        PreliminaryNotes = DomainTextValidation.OptionalMultiLine(preliminaryNotes, PreliminaryNotesMaxLength, "INVALID_PRELIMINARY_NOTES", "PreliminaryNotes");
        Measurements = (measurements ?? new PreparationMeasurements()).Validate();
        UpdatedAtUtc = normalizedNow;
        UpdatedByAccountId = updatedByAccountId;
        ConcurrencyStamp = newConcurrencyStamp;
    }

    public void MarkReviewedAndLink(
        Guid encounterId,
        DateTimeOffset utcNow,
        Guid reviewedByAccountId,
        Guid newConcurrencyStamp)
    {
        if (Status != PreparationStatus.PendingReview || EncounterId.HasValue)
        {
            throw new ClinicalDomainException(
                "PREPARATION_ALREADY_REVIEWED",
                "This preparation has already been reviewed or linked to an encounter.");
        }

        DomainTextValidation.RequireNonEmptyGuid(encounterId, "INVALID_ENCOUNTER_ID", "EncounterId");
        DomainTextValidation.RequireNonEmptyGuid(reviewedByAccountId, "INVALID_ACTOR_ID", "ReviewedByAccountId");
        DomainTextValidation.RequireNonEmptyGuid(newConcurrencyStamp, "INVALID_CONCURRENCY_STAMP", "ConcurrencyStamp");

        var normalizedNow = ClinicalClock.NormalizeUtc(utcNow);
        if (normalizedNow < CreatedAtUtc)
        {
            throw new ClinicalDomainException("INVALID_REVIEW_TIMESTAMP", "Review timestamp cannot precede creation timestamp.");
        }

        EncounterId = encounterId;
        Status = PreparationStatus.Reviewed;
        ReviewedAtUtc = normalizedNow;
        ReviewedByAccountId = reviewedByAccountId;
        ConcurrencyStamp = newConcurrencyStamp;
    }
}

public sealed class PatientPreparationAddendum
{
    public const int ReasonMaxLength = 1000;
    public const int ContentMaxLength = 4000;

    private PatientPreparationAddendum(
        Guid id,
        Guid patientPreparationId,
        Guid authorAccountId,
        DateTimeOffset createdAtUtc,
        string reason,
        string content)
    {
        Id = id;
        PatientPreparationId = patientPreparationId;
        AuthorAccountId = authorAccountId;
        CreatedAtUtc = createdAtUtc;
        Reason = reason;
        Content = content;
    }

    public Guid Id { get; }
    public Guid PatientPreparationId { get; }
    public Guid AuthorAccountId { get; }
    public DateTimeOffset CreatedAtUtc { get; }
    public string Reason { get; }
    public string Content { get; }

    public static PatientPreparationAddendum Create(
        Guid id,
        Guid patientPreparationId,
        Guid authorAccountId,
        DateTimeOffset utcNow,
        string reason,
        string content)
    {
        DomainTextValidation.RequireNonEmptyGuid(id, "INVALID_ADDENDUM_ID", "Addendum Id");
        DomainTextValidation.RequireNonEmptyGuid(patientPreparationId, "INVALID_PREPARATION_ID", "PatientPreparationId");
        DomainTextValidation.RequireNonEmptyGuid(authorAccountId, "INVALID_ACTOR_ID", "AuthorAccountId");

        var nReason = DomainTextValidation.RequireMultiLine(reason, ReasonMaxLength, "INVALID_ADDENDUM_REASON", "Reason");
        var nContent = DomainTextValidation.RequireMultiLine(content, ContentMaxLength, "INVALID_ADDENDUM_CONTENT", "Content");

        return new PatientPreparationAddendum(
            id,
            patientPreparationId,
            authorAccountId,
            ClinicalClock.NormalizeUtc(utcNow),
            nReason,
            nContent);
    }

    public static PatientPreparationAddendum Rehydrate(
        Guid id,
        Guid patientPreparationId,
        Guid authorAccountId,
        DateTimeOffset createdAtUtc,
        string reason,
        string content) =>
        new(
            id,
            patientPreparationId,
            authorAccountId,
            ClinicalClock.NormalizeUtc(createdAtUtc),
            reason,
            content);
}
