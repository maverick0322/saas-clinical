using Clinical.Application.Authorization;
using Clinical.Application.Common;
using Clinical.Domain.ClinicalRecords;

namespace Clinical.Application.Features.TreatingAssignments;

public sealed record TreatingSpecialistAssignmentView(
    Guid Id,
    Guid ClinicalRecordId,
    Guid SpecialistAccountId,
    DateTimeOffset AssignedAtUtc,
    Guid AssignedByAccountId,
    DateTimeOffset? EndedAtUtc,
    Guid? EndedByAccountId,
    bool IsActive)
{
    internal static TreatingSpecialistAssignmentView FromDomain(TreatingSpecialistAssignment assignment) =>
        new(
            assignment.Id,
            assignment.ClinicalRecordId,
            assignment.SpecialistAccountId,
            assignment.AssignedAtUtc,
            assignment.AssignedByAccountId,
            assignment.EndedAtUtc,
            assignment.EndedByAccountId,
            assignment.IsActive);
}

public sealed record TreatingSpecialistsListView(
    Guid ClinicalRecordId,
    IReadOnlyList<TreatingSpecialistAssignmentView> Assignments);

public sealed class ListTreatingSpecialistsHandler(
    ITreatingAssignmentPersistence persistence,
    IClinicalAuditWriter auditWriter,
    TimeProvider timeProvider)
{
    public async Task<TreatingSpecialistsListView> HandleAsync(
        ClinicalAuthorizationContext context,
        Guid clinicalRecordId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (clinicalRecordId == Guid.Empty)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.ValidationFailed,
                "ClinicalRecordId cannot be empty.",
                "CLINICAL_INVALID_RECORD_ID");
        }

        if (context.Role != ClinicalOrgRole.AdminClinica)
        {
            await auditWriter.WriteAsync(
                context.TenantId,
                new ClinicalAuditEvent(
                    Guid.CreateVersion7(),
                    timeProvider.GetUtcNow(),
                    context.AccountId,
                    context.Role.ToString(),
                    "LIST_TREATING_SPECIALISTS",
                    "ClinicalRecord",
                    clinicalRecordId,
                    ClinicalAuditOutcome.Denied,
                    "CLINICAL_TREATING_LIST_FORBIDDEN",
                    context.CorrelationId),
                cancellationToken);

            ClinicalAuthorizationPolicy.EnsureIsClinicAdmin(
                context,
                "CLINICAL_TREATING_LIST_FORBIDDEN",
                "Only clinic administrators can list treating specialist assignments.");
        }

        var lookup = await persistence.ListAsync(context.TenantId, clinicalRecordId, cancellationToken);
        if (!lookup.RecordExists)
        {
            throw ClinicalAuthorizationPolicy.ResourceNotAccessible();
        }

        await auditWriter.WriteAsync(
            context.TenantId,
            new ClinicalAuditEvent(
                Guid.CreateVersion7(),
                timeProvider.GetUtcNow(),
                context.AccountId,
                context.Role.ToString(),
                "LIST_TREATING_SPECIALISTS",
                "ClinicalRecord",
                clinicalRecordId,
                ClinicalAuditOutcome.Succeeded,
                null,
                context.CorrelationId),
            cancellationToken);

        return new TreatingSpecialistsListView(
            clinicalRecordId,
            lookup.Assignments.Select(TreatingSpecialistAssignmentView.FromDomain).ToArray());
    }
}
