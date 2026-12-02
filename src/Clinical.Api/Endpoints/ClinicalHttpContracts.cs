using Clinical.Application.Features.ClinicalRecords.GetClinicalRecordHeader;
using Clinical.Application.Features.Patients.GetPatient;
using Clinical.Application.Features.Patients.RegisterPatient;
using Clinical.Domain.Patients;

namespace Clinical.Api.Endpoints;

public sealed record PatientAddressHttpDto(
    string? Street = null,
    string? ExteriorNumber = null,
    string? InteriorNumber = null,
    string? Neighborhood = null,
    string? Municipality = null,
    string? State = null,
    string? PostalCode = null,
    string? Country = null)
{
    internal PatientAddressInput ToInput() =>
        new(Street, ExteriorNumber, InteriorNumber, Neighborhood, Municipality, State, PostalCode, Country);

    internal static PatientAddressHttpDto? FromDomain(PatientAddress? address) =>
        address is null
            ? null
            : new(
                address.Street,
                address.ExteriorNumber,
                address.InteriorNumber,
                address.Neighborhood,
                address.Municipality,
                address.State,
                address.PostalCode,
                address.Country);
}

public sealed record EmergencyContactHttpDto(
    string? Name = null,
    string? Relationship = null,
    string? Phone = null)
{
    internal EmergencyContactInput ToInput() => new(Name, Relationship, Phone);

    internal static EmergencyContactHttpDto? FromDomain(EmergencyContact? contact) =>
        contact is null
            ? null
            : new(contact.Name, contact.Relationship, contact.Phone);
}

public sealed record RegisterPatientHttpRequest(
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
    PatientAddressHttpDto? Address = null,
    EmergencyContactHttpDto? EmergencyContact = null);

public sealed record RegisterPatientHttpResponse(
    Guid PatientId,
    Guid ClinicalRecordId,
    string PatientCode,
    string FullName,
    DateTimeOffset CreatedAtUtc,
    Guid ConcurrencyStamp);

public sealed record SearchPatientsHttpRequest(
    string SearchTerm,
    int Page = 1,
    int PageSize = 20);

public sealed record PatientSearchItemHttpDto(
    Guid PatientId,
    Guid ClinicalRecordId,
    string PatientCode,
    string FullName,
    int BirthYear);

public sealed record SearchPatientsHttpResponse(
    IReadOnlyList<PatientSearchItemHttpDto> Items,
    int TotalCount,
    int Page,
    int PageSize);

public sealed record CheckDuplicatePatientsHttpRequest(
    string GivenNames,
    string? FirstSurname,
    string? SecondSurname,
    DateOnly BirthDate,
    int MaxCandidates = 50);

public sealed record DuplicateCandidateHttpDto(
    Guid PatientId,
    Guid ClinicalRecordId,
    string PatientCode,
    string FullName,
    DateOnly BirthDate);

public sealed record CheckDuplicatePatientsHttpResponse(
    IReadOnlyList<DuplicateCandidateHttpDto> Matches,
    bool HasPossibleDuplicates,
    bool IsInconclusive,
    string ScopeNote);

public sealed record PatientAdministrativeHttpResponse(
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
    PatientAddressHttpDto? Address,
    EmergencyContactHttpDto? EmergencyContact,
    DateTimeOffset CreatedAtUtc,
    Guid CreatedBy,
    DateTimeOffset? UpdatedAtUtc,
    Guid? UpdatedBy,
    Guid ConcurrencyStamp)
{
    internal static PatientAdministrativeHttpResponse FromView(PatientAdministrativeView v) =>
        new(
            v.PatientId,
            v.ClinicalRecordId,
            v.PatientCode,
            v.GivenNames,
            v.FirstSurname,
            v.SecondSurname,
            v.FullName,
            v.BirthDate,
            v.Curp,
            v.Sex,
            v.Gender,
            v.MaritalStatus,
            v.Occupation,
            v.Phone,
            v.Email,
            PatientAddressHttpDto.FromDomain(v.Address),
            EmergencyContactHttpDto.FromDomain(v.EmergencyContact),
            v.CreatedAtUtc,
            v.CreatedBy,
            v.UpdatedAtUtc,
            v.UpdatedBy,
            v.ConcurrencyStamp);
}

public sealed record UpdatePatientAdministrativeHttpRequest(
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
    PatientAddressHttpDto? Address = null,
    EmergencyContactHttpDto? EmergencyContact = null);

public sealed record AssignPrimarySpecialistHttpRequest(Guid SpecialistAccountId);

public sealed record ReassignPrimarySpecialistHttpRequest(
    Guid SpecialistAccountId,
    Guid ExpectedActiveAssignmentId);

public sealed record PrimarySpecialistAssignmentHttpResponse(
    Guid Id,
    Guid ClinicalRecordId,
    Guid SpecialistAccountId,
    DateTimeOffset AssignedAtUtc,
    Guid AssignedByAccountId,
    DateTimeOffset? EndedAtUtc,
    Guid? EndedByAccountId,
    bool IsActive)
{
    internal static PrimarySpecialistAssignmentHttpResponse FromView(PrimarySpecialistAssignmentView v) =>
        new(v.Id, v.ClinicalRecordId, v.SpecialistAccountId, v.AssignedAtUtc, v.AssignedByAccountId, v.EndedAtUtc, v.EndedByAccountId, v.IsActive);
}

public sealed record ClinicalRecordHeaderHttpResponse(
    Guid ClinicalRecordId,
    Guid PatientId,
    string PatientCode,
    string PatientFullName,
    DateTimeOffset CreatedAtUtc,
    Guid CreatedBy,
    PrimarySpecialistAssignmentHttpResponse? ActivePrimaryAssignment);

public sealed record AssignmentHistoryHttpResponse(
    Guid ClinicalRecordId,
    IReadOnlyList<PrimarySpecialistAssignmentHttpResponse> Assignments);
