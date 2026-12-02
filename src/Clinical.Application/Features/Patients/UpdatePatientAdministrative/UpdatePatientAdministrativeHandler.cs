using Clinical.Application.Authorization;
using Clinical.Application.Common;
using Clinical.Application.Features.Patients.GetPatient;
using Clinical.Application.Features.Patients.RegisterPatient;
using Clinical.Domain.Patients;

namespace Clinical.Application.Features.Patients.UpdatePatientAdministrative;

public sealed record UpdatePatientAdministrativeCommand(
    Guid PatientId,
    Guid ExpectedConcurrencyStamp,
    string GivenNames,
    string? FirstSurname,
    string? SecondSurname,
    DateOnly BirthDate,
    string? Curp = null,
    Sex? Sex = null,
    string? Gender = null,
    MaritalStatus? MaritalStatus = null,
    string? Occupation = null,
    string? Phone = null,
    string? Email = null,
    PatientAddressInput? Address = null,
    EmergencyContactInput? EmergencyContact = null);

public sealed class UpdatePatientAdministrativeHandler(
    IPatientPersistence persistence,
    TimeProvider timeProvider)
{
    public Task<PatientAdministrativeView> HandleAsync(
        TenantExecutionContext context,
        UpdatePatientAdministrativeCommand command,
        CancellationToken cancellationToken) =>
        UpdateCoreAsync(context, command, auditEvent: null, accessScope: null, cancellationToken);

    public async Task<PatientAdministrativeView> HandleAuthorizedAsync(
        ClinicalAuthorizationContext authorization,
        UpdatePatientAdministrativeCommand command,
        IClinicalAuditWriter auditWriter,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(authorization);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(auditWriter);

        ValidateCommandIds(command);

        if (authorization.Role == ClinicalOrgRole.Especialista)
        {
            const string code = "CLINICAL_UPDATE_PATIENT_FORBIDDEN";
            await auditWriter.WriteAsync(
                authorization.TenantId,
                new ClinicalAuditEvent(
                    Guid.CreateVersion7(),
                    timeProvider.GetUtcNow(),
                    authorization.AccountId,
                    authorization.Role.ToString(),
                    "UPDATE_PATIENT_ADMINISTRATIVE",
                    "Patient",
                    command.PatientId,
                    ClinicalAuditOutcome.Denied,
                    code,
                    authorization.CorrelationId),
                cancellationToken);

            throw new ClinicalApplicationException(
                ClinicalErrorCode.PermissionDenied,
                "Specialists cannot update administrative patient records in CLINICAL-04.",
                code);
        }

        var scope = ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(authorization);
        var auditEvent = new ClinicalAuditEvent(
            Guid.CreateVersion7(),
            timeProvider.GetUtcNow(),
            authorization.AccountId,
            authorization.Role.ToString(),
            "UPDATE_PATIENT_ADMINISTRATIVE",
            "Patient",
            command.PatientId,
            ClinicalAuditOutcome.Succeeded,
            null,
            authorization.CorrelationId);

        try
        {
            return await UpdateCoreAsync(authorization.ToExecutionContext(), command, auditEvent, scope, cancellationToken);
        }
        catch (ClinicalApplicationException ex) when (ex.ErrorCode == ClinicalErrorCode.NotFound)
        {
            await auditWriter.WriteAsync(
                authorization.TenantId,
                new ClinicalAuditEvent(
                    Guid.CreateVersion7(),
                    timeProvider.GetUtcNow(),
                    authorization.AccountId,
                    authorization.Role.ToString(),
                    "UPDATE_PATIENT_ADMINISTRATIVE",
                    "Patient",
                    command.PatientId,
                    ClinicalAuditOutcome.Denied,
                    "CLINICAL_RESOURCE_NOT_FOUND",
                    authorization.CorrelationId),
                cancellationToken);
            throw;
        }
    }

    private async Task<PatientAdministrativeView> UpdateCoreAsync(
        TenantExecutionContext context,
        UpdatePatientAdministrativeCommand command,
        ClinicalAuditEvent? auditEvent,
        ClinicalPatientAccessScope? accessScope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(command);

        ValidateCommandIds(command);

        var address = command.Address?.ToDomain();
        var emergencyContact = command.EmergencyContact?.ToDomain();

        var nowUtc = timeProvider.GetUtcNow();
        var newConcurrencyStamp = Guid.CreateVersion7();

        var updated = await persistence.UpdateAdministrativeAsync(
            context,
            command.PatientId,
            command.ExpectedConcurrencyStamp,
            patient => patient.UpdateAdministrativeData(
                command.GivenNames,
                command.FirstSurname,
                command.SecondSurname,
                command.BirthDate,
                command.Curp,
                command.Sex,
                command.Gender,
                command.MaritalStatus,
                command.Occupation,
                command.Phone,
                command.Email,
                address,
                emergencyContact,
                nowUtc,
                context.ActorAccountId,
                newConcurrencyStamp),
            cancellationToken,
            auditEvent,
            accessScope);

        return PatientAdministrativeView.FromLookup(updated);
    }

    private static void ValidateCommandIds(UpdatePatientAdministrativeCommand command)
    {
        if (command.PatientId == Guid.Empty)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.ValidationFailed,
                "PatientId cannot be empty.",
                "CLINICAL_INVALID_PATIENT_ID");
        }

        if (command.ExpectedConcurrencyStamp == Guid.Empty)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.ValidationFailed,
                "ExpectedConcurrencyStamp cannot be empty.",
                "CLINICAL_INVALID_CONCURRENCY_STAMP");
        }
    }
}
