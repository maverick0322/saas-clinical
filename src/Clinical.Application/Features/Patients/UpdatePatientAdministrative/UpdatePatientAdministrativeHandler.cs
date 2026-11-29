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
    public async Task<PatientAdministrativeView> HandleAsync(
        TenantExecutionContext context,
        UpdatePatientAdministrativeCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(command);

        if (command.PatientId == Guid.Empty)
        {
            throw new ClinicalApplicationException(ClinicalErrorCode.ValidationFailed, "PatientId cannot be empty.");
        }

        if (command.ExpectedConcurrencyStamp == Guid.Empty)
        {
            throw new ClinicalApplicationException(ClinicalErrorCode.ValidationFailed, "ExpectedConcurrencyStamp cannot be empty.");
        }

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
            cancellationToken);

        return PatientAdministrativeView.FromLookup(updated);
    }
}
