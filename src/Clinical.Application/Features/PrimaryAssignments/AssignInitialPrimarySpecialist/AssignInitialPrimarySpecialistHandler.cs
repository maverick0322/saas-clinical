using Clinical.Application.Authorization;
using Clinical.Application.Common;
using Clinical.Application.Features.ClinicalRecords.GetClinicalRecordHeader;

namespace Clinical.Application.Features.PrimaryAssignments.AssignInitialPrimarySpecialist;

public sealed record AssignInitialPrimarySpecialistCommand(
    Guid ClinicalRecordId,
    Guid SpecialistAccountId);

public sealed class AssignInitialPrimarySpecialistHandler(
    IPrimaryAssignmentPersistence persistence,
    IIdentityDirectoryClient identityClient,
    IClinicalAuditWriter auditWriter,
    TimeProvider timeProvider)
{
    public async Task<PrimarySpecialistAssignmentView> HandleAsync(
        ClinicalAuthorizationContext context,
        AssignInitialPrimarySpecialistCommand command,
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

        if (context.Role == ClinicalOrgRole.Especialista || !context.CanAssignInitialPrimary)
        {
            const string code = "CLINICAL_ASSIGN_PRIMARY_FORBIDDEN";
            await auditWriter.WriteAsync(
                context.TenantId,
                new ClinicalAuditEvent(
                    Guid.CreateVersion7(),
                    timeProvider.GetUtcNow(),
                    context.AccountId,
                    context.Role.ToString(),
                    "ASSIGN_INITIAL_PRIMARY_SPECIALIST",
                    "ClinicalRecord",
                    command.ClinicalRecordId,
                    ClinicalAuditOutcome.Denied,
                    code,
                    context.CorrelationId),
                cancellationToken);

            throw new ClinicalApplicationException(
                ClinicalErrorCode.PermissionDenied,
                "Current account is not authorized to assign an initial primary specialist.",
                code);
        }

        var header = await persistence.GetRecordHeaderAsync(context.TenantId, command.ClinicalRecordId, cancellationToken);
        if (header is null)
        {
            throw ClinicalAuthorizationPolicy.ResourceNotAccessible();
        }

        if (context.Role == ClinicalOrgRole.Auxiliar)
        {
            if (header.CreatedBy != context.AccountId)
            {
                await WriteDeniedAuditAsync(context, command.ClinicalRecordId, "CLINICAL_RESOURCE_NOT_FOUND", cancellationToken);
                throw ClinicalAuthorizationPolicy.ResourceNotAccessible();
            }

            if (header.ActivePrimaryAssignment is not null)
            {
                if (!context.LinkedSpecialistIds.Contains(header.ActivePrimaryAssignment.SpecialistAccountId))
                {
                    await WriteDeniedAuditAsync(context, command.ClinicalRecordId, "CLINICAL_RESOURCE_NOT_FOUND", cancellationToken);
                    throw ClinicalAuthorizationPolicy.ResourceNotAccessible();
                }

                throw new ClinicalApplicationException(
                    ClinicalErrorCode.BusinessRuleConflict,
                    "Clinical record already has an active primary specialist assignment.",
                    "CLINICAL_PRIMARY_ASSIGNMENT_ALREADY_EXISTS");
            }
        }

        try
        {
            ClinicalAuthorizationPolicy.EnsureCanAssignInitialPrimary(
                context,
                header.CreatedBy,
                header.ActivePrimaryAssignment is not null,
                command.SpecialistAccountId);
        }
        catch (ClinicalApplicationException ex)
        {
            await WriteDeniedAuditAsync(
                context,
                command.ClinicalRecordId,
                ex.StableErrorCode ?? ex.ErrorCode.ToString(),
                cancellationToken);
            throw;
        }

        if (header.ActivePrimaryAssignment is not null)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.BusinessRuleConflict,
                "Clinical record already has an active primary specialist assignment.",
                "CLINICAL_PRIMARY_ASSIGNMENT_ALREADY_EXISTS");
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
        var assignment = await persistence.AssignInitialAsync(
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
                "ASSIGN_INITIAL_PRIMARY_SPECIALIST",
                "PrimarySpecialistAssignment",
                created.Id,
                ClinicalAuditOutcome.Succeeded,
                null,
                context.CorrelationId),
            cancellationToken);

        return PrimarySpecialistAssignmentView.FromDomain(assignment);
    }

    private Task WriteDeniedAuditAsync(
        ClinicalAuthorizationContext context,
        Guid clinicalRecordId,
        string reasonCode,
        CancellationToken cancellationToken) =>
        auditWriter.WriteAsync(
            context.TenantId,
            new ClinicalAuditEvent(
                Guid.CreateVersion7(),
                timeProvider.GetUtcNow(),
                context.AccountId,
                context.Role.ToString(),
                "ASSIGN_INITIAL_PRIMARY_SPECIALIST",
                "ClinicalRecord",
                clinicalRecordId,
                ClinicalAuditOutcome.Denied,
                reasonCode,
                context.CorrelationId),
            cancellationToken);
}
