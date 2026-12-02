using Clinical.Domain.Common;

namespace Clinical.Domain.ClinicalHistory;

/// <summary>
/// Immutable traceable audit/history entry for blood type changes in common clinical history.
/// </summary>
public sealed class ClinicalHistoryBloodTypeChange
{
    public const int ReasonMaxLength = 1000;

    private ClinicalHistoryBloodTypeChange(
        Guid id,
        Guid clinicalRecordId,
        BloodType? previousBloodType,
        BloodType? newBloodType,
        ClinicalInformationSource? previousSource,
        ClinicalInformationSource source,
        string? reason,
        DateTimeOffset changedAtUtc,
        Guid changedByAccountId)
    {
        Id = id;
        ClinicalRecordId = clinicalRecordId;
        PreviousBloodType = previousBloodType;
        NewBloodType = newBloodType;
        PreviousSource = previousSource;
        Source = source;
        Reason = reason;
        ChangedAtUtc = changedAtUtc;
        ChangedByAccountId = changedByAccountId;
    }

    public Guid Id { get; }
    public Guid ClinicalRecordId { get; }
    public BloodType? PreviousBloodType { get; }
    public BloodType? NewBloodType { get; }
    public ClinicalInformationSource? PreviousSource { get; }
    public ClinicalInformationSource Source { get; }
    public string? Reason { get; }
    public DateTimeOffset ChangedAtUtc { get; }
    public Guid ChangedByAccountId { get; }

    public static ClinicalHistoryBloodTypeChange Create(
        Guid id,
        Guid clinicalRecordId,
        BloodType? previousBloodType,
        BloodType? newBloodType,
        ClinicalInformationSource? previousSource,
        ClinicalInformationSource source,
        string? reason,
        DateTimeOffset utcNow,
        Guid changedByAccountId)
    {
        DomainTextValidation.RequireNonEmptyGuid(id, "INVALID_BLOOD_TYPE_CHANGE_ID", "BloodTypeChange Id");
        DomainTextValidation.RequireNonEmptyGuid(clinicalRecordId, "INVALID_CLINICAL_RECORD_ID", "ClinicalRecordId");
        DomainTextValidation.RequireNonEmptyGuid(changedByAccountId, "INVALID_ACTOR_ID", "ChangedByAccountId");

        if (previousBloodType.HasValue && !Enum.IsDefined(previousBloodType.Value))
        {
            throw new ClinicalDomainException("INVALID_BLOOD_TYPE", "Previous blood type value is not supported.");
        }

        if (newBloodType.HasValue && !Enum.IsDefined(newBloodType.Value))
        {
            throw new ClinicalDomainException("INVALID_BLOOD_TYPE", "New blood type value is not supported.");
        }

        if (previousSource.HasValue && !Enum.IsDefined(previousSource.Value))
        {
            throw new ClinicalDomainException("INVALID_INFORMATION_SOURCE", "Previous clinical information source is not supported.");
        }

        if (!Enum.IsDefined(source))
        {
            throw new ClinicalDomainException("INVALID_INFORMATION_SOURCE", "Clinical information source is not supported.");
        }

        var isInitialRecord = !previousBloodType.HasValue && !previousSource.HasValue;
        var nReason = isInitialRecord
            ? DomainTextValidation.OptionalMultiLine(reason, ReasonMaxLength, "INVALID_CORRECTION_REASON", "Reason")
            : DomainTextValidation.RequireMultiLine(reason, ReasonMaxLength, "INVALID_CORRECTION_REASON", "Reason");

        return new ClinicalHistoryBloodTypeChange(
            id,
            clinicalRecordId,
            previousBloodType,
            newBloodType,
            previousSource,
            source,
            nReason,
            ClinicalClock.NormalizeUtc(utcNow),
            changedByAccountId);
    }

    public static ClinicalHistoryBloodTypeChange Rehydrate(
        Guid id,
        Guid clinicalRecordId,
        BloodType? previousBloodType,
        BloodType? newBloodType,
        ClinicalInformationSource? previousSource,
        ClinicalInformationSource source,
        string? reason,
        DateTimeOffset changedAtUtc,
        Guid changedByAccountId) =>
        new(
            id,
            clinicalRecordId,
            previousBloodType,
            newBloodType,
            previousSource,
            source,
            reason,
            ClinicalClock.NormalizeUtc(changedAtUtc),
            changedByAccountId);
}
