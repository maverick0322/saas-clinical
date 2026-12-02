using Clinical.Domain.ClinicalRecords;

namespace Clinical.Application.Common;

public sealed record ClinicalRecordHeaderLookup(
    Guid ClinicalRecordId,
    Guid PatientId,
    string PatientCode,
    string PatientFullName,
    DateTimeOffset CreatedAtUtc,
    Guid CreatedBy,
    PrimarySpecialistAssignment? ActivePrimaryAssignment,
    IReadOnlySet<Guid>? ActiveTreatingSpecialistIds = null)
{
    public IReadOnlySet<Guid> ActiveClinicalSpecialistIds
    {
        get
        {
            var set = new HashSet<Guid>();
            if (ActivePrimaryAssignment is not null)
            {
                set.Add(ActivePrimaryAssignment.SpecialistAccountId);
            }

            if (ActiveTreatingSpecialistIds is not null)
            {
                foreach (var id in ActiveTreatingSpecialistIds)
                {
                    set.Add(id);
                }
            }

            return set;
        }
    }
}

public sealed record AssignmentHistoryLookup(
    ClinicalRecordHeaderLookup? Header,
    IReadOnlyList<PrimarySpecialistAssignment> History);

public interface IPrimaryAssignmentPersistence
{
    Task<ClinicalRecordHeaderLookup?> GetRecordHeaderAsync(
        Guid tenantId,
        Guid clinicalRecordId,
        CancellationToken cancellationToken);

    Task<Guid?> GetActivePrimarySpecialistByPatientAsync(
        Guid tenantId,
        Guid patientId,
        CancellationToken cancellationToken);

    Task<PrimarySpecialistAssignment> AssignInitialAsync(
        Guid tenantId,
        Guid clinicalRecordId,
        Guid specialistAccountId,
        Guid actorAccountId,
        DateTimeOffset utcNow,
        Func<PrimarySpecialistAssignment, ClinicalAuditEvent> auditFactory,
        CancellationToken cancellationToken);

    Task<PrimarySpecialistAssignment> ReassignAsync(
        Guid tenantId,
        Guid clinicalRecordId,
        Guid expectedActiveAssignmentId,
        Guid newSpecialistAccountId,
        Guid actorAccountId,
        DateTimeOffset utcNow,
        Func<PrimarySpecialistAssignment, ClinicalAuditEvent> auditFactory,
        CancellationToken cancellationToken);

    Task<AssignmentHistoryLookup> GetHistoryAsync(
        Guid tenantId,
        Guid clinicalRecordId,
        CancellationToken cancellationToken);
}
