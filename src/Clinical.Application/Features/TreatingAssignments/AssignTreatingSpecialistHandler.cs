using Clinical.Application.Authorization;
using Clinical.Application.Common;

namespace Clinical.Application.Features.TreatingAssignments;

public sealed record AssignTreatingSpecialistCommand(
    Guid ClinicalRecordId,
    Guid SpecialistAccountId);

public sealed class AssignTreatingSpecialistHandler(
    ITreatingAssignmentPersistence persistence,
    IIdentityDirectoryClient identityClient,
    IClinicalAuditWriter auditWriter,
    TimeProvider timeProvider)
{
    public async Task<TreatingSpecialistAssignmentView> HandleAsync(
        ClinicalAuthorizationContext context,
        AssignTreatingSpecialistCommand command,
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

        if (command.SpecialistAccountId == Guid.Empty)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.ValidationFailed,
                "SpecialistAccountId cannot be empty.",
                "CLINICAL_INVALID_SPECIALIST_ID");
        }

        if (context.Role != ClinicalOrgRole.AdminClinica)
        {
            const string code = "CLINICAL_TREATING_ASSIGN_FORBIDDEN";
            await auditWriter.WriteAsync(
                context.TenantId,
                new ClinicalAuditEvent(
                    Guid.CreateVersion7(),
                    timeProvider.GetUtcNow(),
                    context.AccountId,
                    context.Role.ToString(),
                    "ASSIGN_TREATING_SPECIALIST",
                    "ClinicalRecord",
                    command.ClinicalRecordId,
                    ClinicalAuditOutcome.Denied,
                    code,
                    context.CorrelationId),
                cancellationToken);

            ClinicalAuthorizationPolicy.EnsureIsClinicAdmin(
                context,
                code,
                "Only clinic administrators can assign treating specialists.");
        }

        var specialist = await identityClient.GetSpecialistAsync(
            context.TenantId,
            command.SpecialistAccountId,
            cancellationToken);

        if (specialist is not null
            && (specialist.TenantId != context.TenantId || specialist.SpecialistId != command.SpecialistAccountId))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TransientUnavailable,
                "Identity directory returned an incoherent specialist response.",
                "CLINICAL_IDENTITY_INCOHERENT_RESPONSE");
        }

        if (specialist is null || !specialist.Active)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.BusinessRuleConflict,
                "Selected specialist does not exist as an active specialist in this clinic.",
                "CLINICAL_INVALID_TARGET_SPECIALIST");
        }

        var nowUtc = timeProvider.GetUtcNow();
        var assignment = await persistence.AssignAsync(
            context.TenantId,
            command.ClinicalRecordId,
            command.SpecialistAccountId,
            context.AccountId,
            nowUtc,
            created => new ClinicalAuditEvent(
                Guid.CreateVersion7(),
                nowUtc,
                context.AccountId,
                context.Role.ToString(),
                "ASSIGN_TREATING_SPECIALIST",
                "TreatingSpecialistAssignment",
                created.Id,
                ClinicalAuditOutcome.Succeeded,
                null,
                context.CorrelationId),
            cancellationToken);

        return TreatingSpecialistAssignmentView.FromDomain(assignment);
    }
}
