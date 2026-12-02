using Clinical.Domain.Common;

namespace Clinical.Domain.ClinicalRecords;

/// <summary>
/// Represents the single clinical record associated with a patient inside a tenant database.
/// </summary>
public sealed class ClinicalRecord
{
    private ClinicalRecord(Guid id, Guid patientId, DateTimeOffset createdAt, Guid createdBy)
    {
        Id = id;
        PatientId = patientId;
        CreatedAt = createdAt;
        CreatedBy = createdBy;
    }

    public Guid Id { get; }
    public Guid PatientId { get; }
    public DateTimeOffset CreatedAt { get; }
    public Guid CreatedBy { get; }

    public static ClinicalRecord Create(Guid id, Guid patientId, DateTimeOffset utcNow, Guid createdBy)
    {
        DomainTextValidation.RequireNonEmptyGuid(id, "INVALID_CLINICAL_RECORD_ID", "ClinicalRecord Id");
        DomainTextValidation.RequireNonEmptyGuid(patientId, "INVALID_PATIENT_ID", "Patient Id");
        DomainTextValidation.RequireNonEmptyGuid(createdBy, "INVALID_ACTOR_ID", "CreatedBy");

        return new ClinicalRecord(id, patientId, ClinicalClock.NormalizeUtc(utcNow), createdBy);
    }
}
