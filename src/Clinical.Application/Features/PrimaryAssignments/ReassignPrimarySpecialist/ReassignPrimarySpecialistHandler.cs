using Clinical.Application.Authorization;
using Clinical.Application.Common;
using Clinical.Application.Features.ClinicalRecords.GetClinicalRecordHeader;

namespace Clinical.Application.Features.PrimaryAssignments.ReassignPrimarySpecialist;

public sealed record ReassignPrimarySpecialistCommand(
    Guid ClinicalRecordId,
    Guid SpecialistAccountId,
    Guid ExpectedActiveAssignmentId);

public sealed class ReassignPrimarySpecialistHandler(
    IPrimaryAssignmentPersistence persistence,
    IIdentityDirectoryClient identityClient,
    IClinicalAuditWriter auditWriter,
    TimeProvider timeProvider)
{
    public async Task<PrimarySpecialistAssignmentView> HandleAsync(
        ClinicalAuthorizationContext context,
        ReassignPrimarySpecialistCommand command,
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

        if (command.ExpectedActiveAssignmentId == Guid.Empty)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.ValidationFailed,
                "ExpectedActiveAssignmentId cannot be empty.",
                "CLINICAL_INVALID_EXPECTED_ASSIGNMENT_ID");
        }

        try
        {
            ClinicalAuthorizationPolicy.EnsureCanReassignPrimary(context);
        }
        catch (ClinicalApplicationException ex)
        {
            await auditWriter.WriteAsync(
                context.TenantId,
                new ClinicalAuditEvent(
                    Guid.CreateVersion7(),
                    timeProvider.GetUtcNow(),
                    context.AccountId,
                    context.Role.ToString(),
                    "REASSIGN_PRIMARY_SPECIALIST",
                    "ClinicalRecord",
                    command.ClinicalRecordId,
                    ClinicalAuditOutcome.Denied,
                    ex.StableErrorCode ?? ex.ErrorCode.ToString(),
                    context.CorrelationId),
                cancellationToken);
            throw;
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
        var assignment = await persistence.ReassignAsync(
            context.TenantId,
            command.ClinicalRecordId,
            command.ExpectedActiveAssignmentId,
            command.SpecialistAccountId,
            context.AccountId,
            nowUtc,
            created => new ClinicalAuditEvent(
                Guid.CreateVersion7(),
                nowUtc,
                context.AccountId,
                context.Role.ToString(),
                "REASSIGN_PRIMARY_SPECIALIST",
                "PrimarySpecialistAssignment",
                created.Id,
                ClinicalAuditOutcome.Succeeded,
                null,
                context.CorrelationId),
            cancellationToken);

        return PrimarySpecialistAssignmentView.FromDomain(assignment);
    }
}
