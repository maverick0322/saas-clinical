using Clinical.Domain.ClinicalRecords;

namespace Clinical.Application.Common;

public sealed record TreatingSpecialistsLookup(
    bool RecordExists,
    IReadOnlyList<TreatingSpecialistAssignment> Assignments);

public interface ITreatingAssignmentPersistence
{
    Task<TreatingSpecialistsLookup> ListAsync(
        Guid tenantId,
        Guid clinicalRecordId,
        CancellationToken cancellationToken);

    Task<TreatingSpecialistAssignment> AssignAsync(
        Guid tenantId,
        Guid clinicalRecordId,
        Guid specialistAccountId,
        Guid actorAccountId,
        DateTimeOffset utcNow,
        Func<TreatingSpecialistAssignment, ClinicalAuditEvent> auditFactory,
        CancellationToken cancellationToken);

    Task<TreatingSpecialistAssignment> EndAsync(
        Guid tenantId,
        Guid clinicalRecordId,
        Guid assignmentId,
        Guid actorAccountId,
        DateTimeOffset utcNow,
        Func<TreatingSpecialistAssignment, ClinicalAuditEvent> auditFactory,
        CancellationToken cancellationToken);
}
