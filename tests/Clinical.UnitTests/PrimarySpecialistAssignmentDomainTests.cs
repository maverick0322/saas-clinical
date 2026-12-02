using Clinical.Domain.ClinicalRecords;
using Clinical.Domain.Common;
using Xunit;

namespace Clinical.UnitTests;

public sealed class PrimarySpecialistAssignmentDomainTests
{
    [Fact]
    public void Create_WithValidArguments_InitializesActiveUtcAssignment()
    {
        var id = Guid.NewGuid();
        var recordId = Guid.NewGuid();
        var specialistId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var assignedAt = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.FromHours(-6));

        var assignment = PrimarySpecialistAssignment.Create(id, recordId, specialistId, assignedAt, actorId);

        Assert.Equal(id, assignment.Id);
        Assert.Equal(recordId, assignment.ClinicalRecordId);
        Assert.Equal(specialistId, assignment.SpecialistAccountId);
        Assert.Equal(actorId, assignment.AssignedByAccountId);
        Assert.Equal(TimeSpan.Zero, assignment.AssignedAtUtc.Offset);
        Assert.Equal(assignedAt.ToUniversalTime(), assignment.AssignedAtUtc);
        Assert.True(assignment.IsActive);
        Assert.Null(assignment.EndedAtUtc);
        Assert.Null(assignment.EndedByAccountId);
    }

    [Fact]
    public void Create_WithEmptyIds_ThrowsClinicalDomainException()
    {
        var now = DateTimeOffset.UtcNow;

        Assert.Throws<ClinicalDomainException>(() =>
            PrimarySpecialistAssignment.Create(Guid.Empty, Guid.NewGuid(), Guid.NewGuid(), now, Guid.NewGuid()));
        Assert.Throws<ClinicalDomainException>(() =>
            PrimarySpecialistAssignment.Create(Guid.NewGuid(), Guid.Empty, Guid.NewGuid(), now, Guid.NewGuid()));
        Assert.Throws<ClinicalDomainException>(() =>
            PrimarySpecialistAssignment.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.Empty, now, Guid.NewGuid()));
        Assert.Throws<ClinicalDomainException>(() =>
            PrimarySpecialistAssignment.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), now, Guid.Empty));
    }

    [Fact]
    public void End_ActiveAssignment_SetsEndedFieldsAndPreventsDoubleEnd()
    {
        var assignedAt = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
        var endedAt = assignedAt.AddMinutes(30);
        var endedBy = Guid.NewGuid();

        var assignment = PrimarySpecialistAssignment.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            assignedAt,
            Guid.NewGuid());

        assignment.End(endedAt, endedBy);

        Assert.False(assignment.IsActive);
        Assert.Equal(endedAt, assignment.EndedAtUtc);
        Assert.Equal(endedBy, assignment.EndedByAccountId);

        var ex = Assert.Throws<ClinicalDomainException>(() =>
            assignment.End(endedAt.AddMinutes(5), Guid.NewGuid()));
        Assert.Equal("ASSIGNMENT_ALREADY_ENDED", ex.Code);
    }

    [Fact]
    public void End_BeforeAssignedAtOrWithEmptyActor_ThrowsClinicalDomainException()
    {
        var assignedAt = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
        var assignment = PrimarySpecialistAssignment.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            assignedAt,
            Guid.NewGuid());

        var emptyActorEx = Assert.Throws<ClinicalDomainException>(() =>
            assignment.End(assignedAt.AddMinutes(1), Guid.Empty));
        Assert.Equal("INVALID_ACTOR", emptyActorEx.Code);

        var timeEx = Assert.Throws<ClinicalDomainException>(() =>
            assignment.End(assignedAt.AddSeconds(-1), Guid.NewGuid()));
        Assert.Equal("INVALID_ASSIGNMENT_END_TIME", timeEx.Code);
    }

    [Fact]
    public void Rehydrate_WithInconsistentEndAudit_ThrowsClinicalDomainException()
    {
        var now = DateTimeOffset.UtcNow;

        Assert.Throws<ClinicalDomainException>(() =>
            PrimarySpecialistAssignment.Rehydrate(
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                now,
                Guid.NewGuid(),
                now.AddMinutes(1),
                null));

        Assert.Throws<ClinicalDomainException>(() =>
            PrimarySpecialistAssignment.Rehydrate(
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                now,
                Guid.NewGuid(),
                null,
                Guid.NewGuid()));
    }
}
