using Clinical.Domain.Common;

namespace Clinical.Domain.ClinicalRecords;

/// <summary>
/// Represents an immutable-history primary specialist assignment on a clinical record.
/// An active assignment is uniquely identified by <see cref="EndedAtUtc"/> being <see langword="null"/>.
/// </summary>
public sealed class PrimarySpecialistAssignment
{
    private PrimarySpecialistAssignment(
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

    public static PrimarySpecialistAssignment Create(
        Guid id,
        Guid clinicalRecordId,
        Guid specialistAccountId,
        DateTimeOffset assignedAtUtc,
        Guid assignedByAccountId)
    {
        if (id == Guid.Empty)
        {
            throw new ClinicalDomainException("INVALID_ASSIGNMENT_ID", "Assignment ID cannot be empty.");
        }

        if (clinicalRecordId == Guid.Empty)
        {
            throw new ClinicalDomainException("INVALID_CLINICAL_RECORD_ID", "ClinicalRecordId cannot be empty.");
        }

        if (specialistAccountId == Guid.Empty)
        {
            throw new ClinicalDomainException("INVALID_SPECIALIST_ID", "SpecialistAccountId cannot be empty.");
        }

        if (assignedByAccountId == Guid.Empty)
        {
            throw new ClinicalDomainException("INVALID_ACTOR", "AssignedByAccountId cannot be empty.");
        }

        return new PrimarySpecialistAssignment(
            id,
            clinicalRecordId,
            specialistAccountId,
            assignedAtUtc.ToUniversalTime(),
            assignedByAccountId,
            endedAtUtc: null,
            endedByAccountId: null);
    }

    public static PrimarySpecialistAssignment Rehydrate(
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
                "CORRUPT_ASSIGNMENT_END_AUDIT",
                "EndedAtUtc and EndedByAccountId must be both present or both null.");
        }

        return new PrimarySpecialistAssignment(
            id,
            clinicalRecordId,
            specialistAccountId,
            assignedAtUtc.ToUniversalTime(),
            assignedByAccountId,
            endedAtUtc?.ToUniversalTime(),
            endedByAccountId);
    }

    public void End(DateTimeOffset endedAtUtc, Guid endedByAccountId)
    {
        if (!IsActive)
        {
            throw new ClinicalDomainException(
                "ASSIGNMENT_ALREADY_ENDED",
                "This primary specialist assignment has already been ended.");
        }

        if (endedByAccountId == Guid.Empty)
        {
            throw new ClinicalDomainException("INVALID_ACTOR", "EndedByAccountId cannot be empty.");
        }

        var normalizedEnd = endedAtUtc.ToUniversalTime();
        if (normalizedEnd < AssignedAtUtc)
        {
            throw new ClinicalDomainException(
                "INVALID_ASSIGNMENT_END_TIME",
                "EndedAtUtc cannot precede AssignedAtUtc.");
        }

        EndedAtUtc = normalizedEnd;
        EndedByAccountId = endedByAccountId;
    }
}
