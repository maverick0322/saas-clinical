using Clinical.Application.Authorization;
using Clinical.Application.Common;
using Clinical.Domain.ClinicalRecords;

namespace Clinical.Application.Features.ClinicalRecords.GetClinicalRecordHeader;

public sealed record PrimarySpecialistAssignmentView(
    Guid Id,
    Guid ClinicalRecordId,
    Guid SpecialistAccountId,
    DateTimeOffset AssignedAtUtc,
    Guid AssignedByAccountId,
    DateTimeOffset? EndedAtUtc,
    Guid? EndedByAccountId,
    bool IsActive)
{
    internal static PrimarySpecialistAssignmentView FromDomain(PrimarySpecialistAssignment assignment) =>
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

public sealed record ClinicalRecordHeaderView(
    Guid ClinicalRecordId,
    Guid PatientId,
    string PatientCode,
    string PatientFullName,
    DateTimeOffset CreatedAtUtc,
    Guid CreatedBy,
    PrimarySpecialistAssignmentView? ActivePrimaryAssignment);

public sealed class GetClinicalRecordHeaderHandler(
    IPrimaryAssignmentPersistence persistence,
    IClinicalAuditWriter auditWriter,
    TimeProvider timeProvider)
{
    public async Task<ClinicalRecordHeaderView> HandleAsync(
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

        var header = await persistence.GetRecordHeaderAsync(context.TenantId, clinicalRecordId, cancellationToken);
        var activePrimaryId = header?.ActivePrimaryAssignment?.SpecialistAccountId;

        if (header is null || !ClinicalAuthorizationPolicy.HasResourceAccess(context, activePrimaryId))
        {
            await auditWriter.WriteAsync(
                context.TenantId,
                new ClinicalAuditEvent(
                    Guid.CreateVersion7(),
                    timeProvider.GetUtcNow(),
                    context.AccountId,
                    context.Role.ToString(),
                    "GET_CLINICAL_RECORD_HEADER",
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
                "GET_CLINICAL_RECORD_HEADER",
                "ClinicalRecord",
                clinicalRecordId,
                ClinicalAuditOutcome.Succeeded,
                null,
                context.CorrelationId),
            cancellationToken);

        return new ClinicalRecordHeaderView(
            header.ClinicalRecordId,
            header.PatientId,
            header.PatientCode,
            header.PatientFullName,
            header.CreatedAtUtc,
            header.CreatedBy,
            header.ActivePrimaryAssignment is null
                ? null
                : PrimarySpecialistAssignmentView.FromDomain(header.ActivePrimaryAssignment));
    }
}
