using Clinical.Application.Common;
using Clinical.Domain.Patients;

namespace Clinical.Application.Features.Patients.GetPatient;

public sealed record PatientAdministrativeView(
    Guid PatientId,
    Guid ClinicalRecordId,
    string PatientCode,
    string GivenNames,
    string? FirstSurname,
    string? SecondSurname,
    string FullName,
    DateOnly BirthDate,
    string? Curp,
    Sex? Sex,
    string? Gender,
    MaritalStatus? MaritalStatus,
    string? Occupation,
    string? Phone,
    string? Email,
    PatientAddress? Address,
    EmergencyContact? EmergencyContact,
    DateTimeOffset CreatedAtUtc,
    Guid CreatedBy,
    DateTimeOffset? UpdatedAtUtc,
    Guid? UpdatedBy,
    Guid ConcurrencyStamp)
{
    internal static PatientAdministrativeView FromLookup(PatientRecordLookup lookup)
    {
        var p = lookup.Patient;
        return new PatientAdministrativeView(
            p.Id,
            lookup.ClinicalRecordId,
            p.PatientCode,
            p.GivenNames,
            p.FirstSurname,
            p.SecondSurname,
            p.FullName,
            p.BirthDate,
            p.Curp,
            p.Sex,
            p.Gender,
            p.MaritalStatus,
            p.Occupation,
            p.Phone,
            p.Email,
            p.Address,
            p.EmergencyContact,
            p.CreatedAt,
            p.CreatedBy,
            p.UpdatedAt,
            p.UpdatedBy,
            p.ConcurrencyStamp);
    }
}

public sealed class GetPatientHandler(IPatientPersistence persistence)
{
    public async Task<PatientAdministrativeView?> GetByIdAsync(
        TenantExecutionContext context,
        Guid patientId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (patientId == Guid.Empty)
        {
            throw new ClinicalApplicationException(ClinicalErrorCode.ValidationFailed, "PatientId cannot be empty.");
        }

        var lookup = await persistence.GetByIdAsync(context, patientId, cancellationToken);
        return lookup is null ? null : PatientAdministrativeView.FromLookup(lookup);
    }

    public async Task<PatientAdministrativeView?> GetByCodeAsync(
        TenantExecutionContext context,
        string patientCode,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var validatedCode = PatientCode.Validate(patientCode);

        var lookup = await persistence.GetByCodeAsync(context, validatedCode, cancellationToken);
        return lookup is null ? null : PatientAdministrativeView.FromLookup(lookup);
    }
}
