using Clinical.Application.Authorization;
using Clinical.Application.Common;

namespace Clinical.Application.Features.TreatingAssignments;

public sealed record EndTreatingSpecialistCommand(
    Guid ClinicalRecordId,
    Guid AssignmentId);

public sealed class EndTreatingSpecialistHandler(
    ITreatingAssignmentPersistence persistence,
    IClinicalAuditWriter auditWriter,
    TimeProvider timeProvider)
{
    public async Task<TreatingSpecialistAssignmentView> HandleAsync(
        ClinicalAuthorizationContext context,
        EndTreatingSpecialistCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(command);

        if (command.ClinicalRecordId == Guid.Empty)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.ValidationFailed,
                "ClinicalRecordId cannot be empty.",
                "CLINICAL_INVALID_RECORD_ID");
        }

        if (command.AssignmentId == Guid.Empty)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.ValidationFailed,
                "AssignmentId cannot be empty.",
                "CLINICAL_INVALID_ASSIGNMENT_ID");
        }

        if (context.Role != ClinicalOrgRole.AdminClinica)
        {
            const string code = "CLINICAL_TREATING_END_FORBIDDEN";
            await auditWriter.WriteAsync(
                context.TenantId,
                new ClinicalAuditEvent(
                    Guid.CreateVersion7(),
                    timeProvider.GetUtcNow(),
                    context.AccountId,
                    context.Role.ToString(),
                    "END_TREATING_SPECIALIST",
                    "TreatingSpecialistAssignment",
                    command.AssignmentId,
                    ClinicalAuditOutcome.Denied,
                    code,
                    context.CorrelationId),
                cancellationToken);

            ClinicalAuthorizationPolicy.EnsureIsClinicAdmin(
                context,
                code,
                "Only clinic administrators can end treating specialist assignments.");
        }

        var nowUtc = timeProvider.GetUtcNow();
        var ended = await persistence.EndAsync(
            context.TenantId,
            command.ClinicalRecordId,
            command.AssignmentId,
            context.AccountId,
            nowUtc,
            a => new ClinicalAuditEvent(
                Guid.CreateVersion7(),
                nowUtc,
                context.AccountId,
                context.Role.ToString(),
                "END_TREATING_SPECIALIST",
                "TreatingSpecialistAssignment",
                a.Id,
                ClinicalAuditOutcome.Succeeded,
                null,
                context.CorrelationId),
            cancellationToken);

        return TreatingSpecialistAssignmentView.FromDomain(ended);
    }
}
