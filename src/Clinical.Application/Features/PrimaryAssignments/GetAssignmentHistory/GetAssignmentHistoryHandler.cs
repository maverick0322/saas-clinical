using Clinical.Application.Authorization;
using Clinical.Application.Common;
using Clinical.Application.Features.ClinicalRecords.GetClinicalRecordHeader;

namespace Clinical.Application.Features.PrimaryAssignments.GetAssignmentHistory;

public sealed record AssignmentHistoryView(
    Guid ClinicalRecordId,
    IReadOnlyList<PrimarySpecialistAssignmentView> Assignments);

public sealed class GetAssignmentHistoryHandler(
    IPrimaryAssignmentPersistence persistence,
    IClinicalAuditWriter auditWriter,
    TimeProvider timeProvider)
{
    public async Task<AssignmentHistoryView> HandleAsync(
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

        if (context.Role == ClinicalOrgRole.Auxiliar)
        {
            await auditWriter.WriteAsync(
                context.TenantId,
                new ClinicalAuditEvent(
                    Guid.CreateVersion7(),
                    timeProvider.GetUtcNow(),
                    context.AccountId,
                    context.Role.ToString(),
                    "GET_ASSIGNMENT_HISTORY",
                    "ClinicalRecord",
                    clinicalRecordId,
                    ClinicalAuditOutcome.Denied,
                    "CLINICAL_ASSIGNMENT_HISTORY_FORBIDDEN",
                    context.CorrelationId),
                cancellationToken);

            throw new ClinicalApplicationException(
                ClinicalErrorCode.PermissionDenied,
                "Auxiliaries are not authorized to read primary assignment history.",
                "CLINICAL_ASSIGNMENT_HISTORY_FORBIDDEN");
        }

        var lookup = await persistence.GetHistoryAsync(context.TenantId, clinicalRecordId, cancellationToken);
        if (lookup.Header is null)
        {
            throw ClinicalAuthorizationPolicy.ResourceNotAccessible();
        }

        var activePrimaryId = lookup.Header.ActivePrimaryAssignment?.SpecialistAccountId;
        if (!ClinicalAuthorizationPolicy.CanReadAssignmentHistory(context, activePrimaryId))
        {
            await auditWriter.WriteAsync(
                context.TenantId,
                new ClinicalAuditEvent(
                    Guid.CreateVersion7(),
                    timeProvider.GetUtcNow(),
                    context.AccountId,
                    context.Role.ToString(),
                    "GET_ASSIGNMENT_HISTORY",
                    "ClinicalRecord",
                    clinicalRecordId,
                    ClinicalAuditOutcome.Denied,
                    "CLINICAL_RESOURCE_NOT_FOUND",
                    context.CorrelationId),
                cancellationToken);

            throw ClinicalAuthorizationPolicy.ResourceNotAccessible();
        }

        await auditWriter.WriteAsync(
            context.TenantId,
            new ClinicalAuditEvent(
                Guid.CreateVersion7(),
                timeProvider.GetUtcNow(),
                context.AccountId,
                context.Role.ToString(),
                "GET_ASSIGNMENT_HISTORY",
                "ClinicalRecord",
                clinicalRecordId,
                ClinicalAuditOutcome.Succeeded,
                null,
                context.CorrelationId),
            cancellationToken);

        return new AssignmentHistoryView(
            clinicalRecordId,
            lookup.History.Select(PrimarySpecialistAssignmentView.FromDomain).ToArray());
    }
}
