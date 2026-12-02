using Clinical.Application.Authorization;
using Clinical.Application.Common;
using Clinical.Domain.ClinicalRecords;
using Clinical.Domain.Patients;

namespace Clinical.Application.Features.Patients.RegisterPatient;

public sealed record RegisterPatientCommand(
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

public sealed record PatientAddressInput(
    string? Street = null,
    string? ExteriorNumber = null,
    string? InteriorNumber = null,
    string? Neighborhood = null,
    string? Municipality = null,
    string? State = null,
    string? PostalCode = null,
    string? Country = null)
{
    internal PatientAddress? ToDomain() =>
        PatientAddress.Create(
            Street,
            ExteriorNumber,
            InteriorNumber,
            Neighborhood,
            Municipality,
            State,
            PostalCode,
            Country);
}

public sealed record EmergencyContactInput(
    string? Name = null,
    string? Relationship = null,
    string? Phone = null)
{
    internal EmergencyContact? ToDomain() =>
        EmergencyContact.Create(Name, Relationship, Phone);
}

public sealed record RegisterPatientResult(
    Guid PatientId,
    Guid ClinicalRecordId,
    string PatientCode,
    string FullName,
    DateTimeOffset CreatedAtUtc,
    Guid ConcurrencyStamp);

public sealed class RegisterPatientHandler(
    IPatientPersistence persistence,
    TimeProvider timeProvider)
{
    public Task<RegisterPatientResult> HandleAsync(
        TenantExecutionContext context,
        RegisterPatientCommand command,
        CancellationToken cancellationToken) =>
        RegisterCoreAsync(context, command, auditEventFactory: null, cancellationToken);

    public async Task<RegisterPatientResult> HandleAuthorizedAsync(
        ClinicalAuthorizationContext authorization,
        RegisterPatientCommand command,
        IClinicalAuditWriter auditWriter,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(authorization);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(auditWriter);

        try
        {
            ClinicalAuthorizationPolicy.EnsureCanRegisterPatient(authorization);
        }
        catch (ClinicalApplicationException ex)
        {
            await auditWriter.WriteAsync(
                authorization.TenantId,
                new ClinicalAuditEvent(
                    Guid.CreateVersion7(),
                    timeProvider.GetUtcNow(),
                    authorization.AccountId,
                    authorization.Role.ToString(),
                    "REGISTER_PATIENT",
                    "Patient",
                    null,
                    ClinicalAuditOutcome.Denied,
                    ex.StableErrorCode ?? ex.ErrorCode.ToString(),
                    authorization.CorrelationId),
                cancellationToken);
            throw;
        }

        return await RegisterCoreAsync(
            authorization.ToExecutionContext(),
            command,
            (patientId, nowUtc) => new ClinicalAuditEvent(
                Guid.CreateVersion7(),
                nowUtc,
                authorization.AccountId,
                authorization.Role.ToString(),
                "REGISTER_PATIENT",
                "Patient",
                patientId,
                ClinicalAuditOutcome.Succeeded,
                null,
                authorization.CorrelationId),
            cancellationToken);
    }

    private async Task<RegisterPatientResult> RegisterCoreAsync(
        TenantExecutionContext context,
        RegisterPatientCommand command,
        Func<Guid, DateTimeOffset, ClinicalAuditEvent>? auditEventFactory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(command);

        var address = command.Address?.ToDomain();
        var emergencyContact = command.EmergencyContact?.ToDomain();

        var nowUtc = timeProvider.GetUtcNow();
        var patientId = Guid.CreateVersion7();
        var clinicalRecordId = Guid.CreateVersion7();
        var concurrencyStamp = Guid.CreateVersion7();

        // Pre-validate domain invariants before opening database/sequence work.
        _ = Patient.Create(
            patientId,
            PatientCode.Format(1),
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
            concurrencyStamp);

        var auditEvent = auditEventFactory?.Invoke(patientId, nowUtc);
        var (patient, record) = await persistence.RegisterWithClinicalRecordAsync(
            context,
            patientCode =>
            {
                var createdPatient = Patient.Create(
                    patientId,
                    patientCode,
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
                    concurrencyStamp);

                var createdRecord = ClinicalRecord.Create(
                    clinicalRecordId,
                    createdPatient.Id,
                    nowUtc,
                    context.ActorAccountId);

                return (createdPatient, createdRecord);
            },
            cancellationToken,
            auditEvent);

        return new RegisterPatientResult(
            patient.Id,
            record.Id,
            patient.PatientCode,
            patient.FullName,
            patient.CreatedAt,
            patient.ConcurrencyStamp);
    }
}
