using Clinical.Domain.Common;

namespace Clinical.Domain.ClinicalRecords;

/// <summary>
/// Represents an immutable-history additional treating specialist assignment on a clinical record.
/// An active assignment is identified by <see cref="EndedAtUtc"/> being <see langword="null"/>.
/// </summary>
public sealed class TreatingSpecialistAssignment
{
    private TreatingSpecialistAssignment(
        Guid id,
        Guid clinicalRecordId,
        Guid specialistAccountId,
        DateTimeOffset assignedAtUtc,
        Guid assignedByAccountId,
        DateTimeOffset? endedAtUtc,
        Guid? endedByAccountId)
    {
        Id = id;
        ClinicalRecordId = clinicalRecordId;
        SpecialistAccountId = specialistAccountId;
        AssignedAtUtc = assignedAtUtc;
        AssignedByAccountId = assignedByAccountId;
        EndedAtUtc = endedAtUtc;
        EndedByAccountId = endedByAccountId;
    }

    public Guid Id { get; }
    public Guid ClinicalRecordId { get; }
    public Guid SpecialistAccountId { get; }
    public DateTimeOffset AssignedAtUtc { get; }
    public Guid AssignedByAccountId { get; }
    public DateTimeOffset? EndedAtUtc { get; private set; }
    public Guid? EndedByAccountId { get; private set; }

    public bool IsActive => EndedAtUtc is null;

    public static TreatingSpecialistAssignment Create(
        Guid id,
        Guid clinicalRecordId,
        Guid specialistAccountId,
        DateTimeOffset assignedAtUtc,
        Guid assignedByAccountId)
    {
        DomainTextValidation.RequireNonEmptyGuid(id, "INVALID_TREATING_ASSIGNMENT_ID", "Treating assignment Id");
        DomainTextValidation.RequireNonEmptyGuid(clinicalRecordId, "INVALID_CLINICAL_RECORD_ID", "ClinicalRecordId");
        DomainTextValidation.RequireNonEmptyGuid(specialistAccountId, "INVALID_SPECIALIST_ID", "SpecialistAccountId");
        DomainTextValidation.RequireNonEmptyGuid(assignedByAccountId, "INVALID_ACTOR", "AssignedByAccountId");

        return new TreatingSpecialistAssignment(
            id,
            clinicalRecordId,
            specialistAccountId,
            ClinicalClock.NormalizeUtc(assignedAtUtc),
            assignedByAccountId,
            endedAtUtc: null,
            endedByAccountId: null);
    }

    public static TreatingSpecialistAssignment Rehydrate(
        Guid id,
        Guid clinicalRecordId,
        Guid specialistAccountId,
        DateTimeOffset assignedAtUtc,
        Guid assignedByAccountId,
        DateTimeOffset? endedAtUtc,
        Guid? endedByAccountId)
    {
        if (endedAtUtc.HasValue != endedByAccountId.HasValue)
        {
            throw new ClinicalDomainException(
                "CORRUPT_TREATING_ASSIGNMENT_END_AUDIT",
                "EndedAtUtc and EndedByAccountId must be both present or both null.");
        }

        if (endedByAccountId.HasValue && endedByAccountId.Value == Guid.Empty)
        {
            throw new ClinicalDomainException("INVALID_ACTOR", "EndedByAccountId cannot be empty.");
        }

        return new TreatingSpecialistAssignment(
            id,
            clinicalRecordId,
            specialistAccountId,
            ClinicalClock.NormalizeUtc(assignedAtUtc),
            assignedByAccountId,
            endedAtUtc.HasValue ? ClinicalClock.NormalizeUtc(endedAtUtc.Value) : null,
            endedByAccountId);
    }

    public void End(DateTimeOffset endedAtUtc, Guid endedByAccountId)
    {
        if (!IsActive)
        {
            throw new ClinicalDomainException(
                "TREATING_ASSIGNMENT_ALREADY_ENDED",
                "This treating specialist assignment has already been ended.");
        }

        DomainTextValidation.RequireNonEmptyGuid(endedByAccountId, "INVALID_ACTOR", "EndedByAccountId");

        var normalizedEnd = ClinicalClock.NormalizeUtc(endedAtUtc);
        if (normalizedEnd < AssignedAtUtc)
        {
            throw new ClinicalDomainException(
                "INVALID_TREATING_ASSIGNMENT_END_TIME",
                "EndedAtUtc cannot precede AssignedAtUtc.");
        }

        EndedAtUtc = normalizedEnd;
        EndedByAccountId = endedByAccountId;
    }
}
