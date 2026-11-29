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
    string? Country = null);

public sealed record EmergencyContactInput(
    string? Name = null,
    string? Relationship = null,
    string? Phone = null);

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
    public async Task<RegisterPatientResult> HandleAsync(
        TenantExecutionContext context,
        RegisterPatientCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(command);

        var address = command.Address is null
            ? null
            : PatientAddress.Create(
                command.Address.Street,
                command.Address.ExteriorNumber,
                command.Address.InteriorNumber,
                command.Address.Neighborhood,
                command.Address.Municipality,
                command.Address.State,
                command.Address.PostalCode,
                command.Address.Country);

        var emergencyContact = command.EmergencyContact is null
            ? null
            : EmergencyContact.Create(
                command.EmergencyContact.Name,
                command.EmergencyContact.Relationship,
                command.EmergencyContact.Phone);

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
            cancellationToken);

        return new RegisterPatientResult(
            patient.Id,
            record.Id,
            patient.PatientCode,
            patient.FullName,
            patient.CreatedAt,
            patient.ConcurrencyStamp);
    }
}
