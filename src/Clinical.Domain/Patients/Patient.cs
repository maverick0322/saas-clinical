using Clinical.Domain.Common;

namespace Clinical.Domain.Patients;

/// <summary>
/// Administrative patient entity scoped to a single clinic tenant database.
/// </summary>
public sealed class Patient
{
    public const int GivenNamesMaxLength = 120;
    public const int SurnameMaxLength = 100;
    public const int GenderMaxLength = 80;
    public const int OccupationMaxLength = 150;

    private Patient(
        Guid id,
        string patientCode,
        string givenNames,
        string? firstSurname,
        string? secondSurname,
        DateOnly birthDate,
        string? curp,
        Sex? sex,
        string? gender,
        MaritalStatus? maritalStatus,
        string? occupation,
        string? phone,
        string? email,
        PatientAddress? address,
        EmergencyContact? emergencyContact,
        DateTimeOffset createdAt,
        Guid createdBy,
        DateTimeOffset? updatedAt,
        Guid? updatedBy,
        Guid concurrencyStamp)
    {
        Id = id;
        PatientCode = patientCode;
        GivenNames = givenNames;
        FirstSurname = firstSurname;
        SecondSurname = secondSurname;
        SearchName = NameNormalizer.BuildSearchName(givenNames, firstSurname, secondSurname);
        BirthDate = birthDate;
        Curp = curp;
        Sex = sex;
        Gender = gender;
        MaritalStatus = maritalStatus;
        Occupation = occupation;
        Phone = phone;
        Email = email;
        Address = address;
        EmergencyContact = emergencyContact;
        CreatedAt = createdAt;
        CreatedBy = createdBy;
        UpdatedAt = updatedAt;
        UpdatedBy = updatedBy;
        ConcurrencyStamp = concurrencyStamp;
    }

    public Guid Id { get; }
    public string PatientCode { get; }
    public string GivenNames { get; private set; }
    public string? FirstSurname { get; private set; }
    public string? SecondSurname { get; private set; }
    public string FullName => NameNormalizer.BuildFullName(GivenNames, FirstSurname, SecondSurname);
    public string SearchName { get; private set; }
    public DateOnly BirthDate { get; private set; }
    public string? Curp { get; private set; }
    public Sex? Sex { get; private set; }
    public string? Gender { get; private set; }
    public MaritalStatus? MaritalStatus { get; private set; }
    public string? Occupation { get; private set; }
    public string? Phone { get; private set; }
    public string? Email { get; private set; }
    public PatientAddress? Address { get; private set; }
    public EmergencyContact? EmergencyContact { get; private set; }
    public DateTimeOffset CreatedAt { get; }
    public Guid CreatedBy { get; }
    public DateTimeOffset? UpdatedAt { get; private set; }
    public Guid? UpdatedBy { get; private set; }
    public Guid ConcurrencyStamp { get; private set; }

    public static Patient Create(
        Guid id,
        string patientCode,
        string givenNames,
        string? firstSurname,
        string? secondSurname,
        DateOnly birthDate,
        string? curp,
        Sex? sex,
        string? gender,
        MaritalStatus? maritalStatus,
        string? occupation,
        string? phone,
        string? email,
        PatientAddress? address,
        EmergencyContact? emergencyContact,
        DateTimeOffset utcNow,
        Guid createdBy,
        Guid concurrencyStamp)
    {
        var normalizedUtcNow = ClinicalClock.NormalizeUtc(utcNow);
        DomainTextValidation.RequireNonEmptyGuid(id, "INVALID_PATIENT_ID", "Patient Id");
        var validatedCode = Patients.PatientCode.Validate(patientCode);
        DomainTextValidation.RequireNonEmptyGuid(createdBy, "INVALID_ACTOR_ID", "CreatedBy");
        DomainTextValidation.RequireNonEmptyGuid(concurrencyStamp, "INVALID_CONCURRENCY_STAMP", "ConcurrencyStamp");

        var validated = ValidateAdministrativeFields(
            givenNames,
            firstSurname,
            secondSurname,
            birthDate,
            curp,
            sex,
            gender,
            maritalStatus,
            occupation,
            phone,
            email,
            normalizedUtcNow);

        return new Patient(
            id,
            validatedCode,
            validated.GivenNames,
            validated.FirstSurname,
            validated.SecondSurname,
            birthDate,
            validated.Curp,
            sex,
            validated.Gender,
            maritalStatus,
            validated.Occupation,
            validated.Phone,
            validated.Email,
            address,
            emergencyContact,
            normalizedUtcNow,
            createdBy,
            updatedAt: null,
            updatedBy: null,
            concurrencyStamp);
    }

    public static Patient Rehydrate(
        Guid id,
        string patientCode,
        string givenNames,
        string? firstSurname,
        string? secondSurname,
        DateOnly birthDate,
        string? curp,
        Sex? sex,
        string? gender,
        MaritalStatus? maritalStatus,
        string? occupation,
        string? phone,
        string? email,
        PatientAddress? address,
        EmergencyContact? emergencyContact,
        DateTimeOffset createdAt,
        Guid createdBy,
        DateTimeOffset? updatedAt,
        Guid? updatedBy,
        Guid concurrencyStamp)
    {
        DomainTextValidation.RequireNonEmptyGuid(id, "INVALID_PATIENT_ID", "Patient Id");
        var validatedCode = Patients.PatientCode.Validate(patientCode);
        DomainTextValidation.RequireNonEmptyGuid(createdBy, "INVALID_ACTOR_ID", "CreatedBy");
        DomainTextValidation.RequireNonEmptyGuid(concurrencyStamp, "INVALID_CONCURRENCY_STAMP", "ConcurrencyStamp");

        var normalizedCreatedAt = ClinicalClock.NormalizeUtc(createdAt);
        DateTimeOffset? normalizedUpdatedAt = updatedAt.HasValue ? ClinicalClock.NormalizeUtc(updatedAt.Value) : null;
        ValidateAuditPair(normalizedCreatedAt, normalizedUpdatedAt, updatedBy);

        var nGiven = DomainTextValidation.RequireSingleLine(givenNames, GivenNamesMaxLength, "INVALID_GIVEN_NAMES", "Given names");
        var nFirst = DomainTextValidation.OptionalSingleLine(firstSurname, SurnameMaxLength, "INVALID_FIRST_SURNAME", "First surname");
        var nSecond = DomainTextValidation.OptionalSingleLine(secondSurname, SurnameMaxLength, "INVALID_SECOND_SURNAME", "Second surname");
        ValidateBirthDateStructure(birthDate);

        if (sex.HasValue && !Enum.IsDefined(sex.Value))
        {
            throw new ClinicalDomainException("INVALID_SEX", "Sex value is not supported.");
        }

        if (maritalStatus.HasValue && !Enum.IsDefined(maritalStatus.Value))
        {
            throw new ClinicalDomainException("INVALID_MARITAL_STATUS", "Marital status value is not supported.");
        }

        return new Patient(
            id,
            validatedCode,
            nGiven,
            nFirst,
            nSecond,
            birthDate,
            PatientAdministrativeValidation.NormalizeOptionalCurp(curp),
            sex,
            DomainTextValidation.OptionalSingleLine(gender, GenderMaxLength, "INVALID_GENDER", "Gender"),
            maritalStatus,
            DomainTextValidation.OptionalSingleLine(occupation, OccupationMaxLength, "INVALID_OCCUPATION", "Occupation"),
            PatientAdministrativeValidation.NormalizeOptionalPhone(phone),
            PatientAdministrativeValidation.NormalizeOptionalEmail(email),
            address,
            emergencyContact,
            normalizedCreatedAt,
            createdBy,
            normalizedUpdatedAt,
            updatedBy,
            concurrencyStamp);
    }

    public void UpdateAdministrativeData(
        string givenNames,
        string? firstSurname,
        string? secondSurname,
        DateOnly birthDate,
        string? curp,
        Sex? sex,
        string? gender,
        MaritalStatus? maritalStatus,
        string? occupation,
        string? phone,
        string? email,
        PatientAddress? address,
        EmergencyContact? emergencyContact,
        DateTimeOffset utcNow,
        Guid updatedBy,
        Guid newConcurrencyStamp)
    {
        var normalizedUtcNow = ClinicalClock.NormalizeUtc(utcNow);
        DomainTextValidation.RequireNonEmptyGuid(updatedBy, "INVALID_ACTOR_ID", "UpdatedBy");
        DomainTextValidation.RequireNonEmptyGuid(newConcurrencyStamp, "INVALID_CONCURRENCY_STAMP", "ConcurrencyStamp");

        if (normalizedUtcNow < CreatedAt)
        {
            throw new ClinicalDomainException("INVALID_UPDATE_TIMESTAMP", "Updated timestamp cannot precede creation timestamp.");
        }

        var validated = ValidateAdministrativeFields(
            givenNames,
            firstSurname,
            secondSurname,
            birthDate,
            curp,
            sex,
            gender,
            maritalStatus,
            occupation,
            phone,
            email,
            normalizedUtcNow);

        GivenNames = validated.GivenNames;
        FirstSurname = validated.FirstSurname;
        SecondSurname = validated.SecondSurname;
        SearchName = NameNormalizer.BuildSearchName(validated.GivenNames, validated.FirstSurname, validated.SecondSurname);
        BirthDate = birthDate;
        Curp = validated.Curp;
        Sex = sex;
        Gender = validated.Gender;
        MaritalStatus = maritalStatus;
        Occupation = validated.Occupation;
        Phone = validated.Phone;
        Email = validated.Email;
        Address = address;
        EmergencyContact = emergencyContact;
        UpdatedAt = normalizedUtcNow;
        UpdatedBy = updatedBy;
        ConcurrencyStamp = newConcurrencyStamp;
    }

    private static void ValidateBirthDateStructure(DateOnly birthDate)
    {
        if (birthDate == default)
        {
            throw new ClinicalDomainException("INVALID_BIRTH_DATE", "Birth date is required.");
        }
    }

    private static void ValidateAuditPair(DateTimeOffset createdAt, DateTimeOffset? updatedAt, Guid? updatedBy)
    {
        if (updatedAt.HasValue != updatedBy.HasValue)
        {
            throw new ClinicalDomainException("INVALID_AUDIT_METADATA", "UpdatedAt and UpdatedBy must be provided together.");
        }

        if (updatedAt.HasValue)
        {
            if (updatedAt.Value < createdAt)
            {
                throw new ClinicalDomainException("INVALID_UPDATE_TIMESTAMP", "Updated timestamp cannot precede creation timestamp.");
            }

            if (updatedBy!.Value == Guid.Empty)
            {
                throw new ClinicalDomainException("INVALID_ACTOR_ID", "UpdatedBy cannot be empty.");
            }
        }
    }

    private static (
        string GivenNames,
        string? FirstSurname,
        string? SecondSurname,
        string? Curp,
        string? Gender,
        string? Occupation,
        string? Phone,
        string? Email) ValidateAdministrativeFields(
        string givenNames,
        string? firstSurname,
        string? secondSurname,
        DateOnly birthDate,
        string? curp,
        Sex? sex,
        string? gender,
        MaritalStatus? maritalStatus,
        string? occupation,
        string? phone,
        string? email,
        DateTimeOffset utcNow)
    {
        var nGiven = DomainTextValidation.RequireSingleLine(givenNames, GivenNamesMaxLength, "INVALID_GIVEN_NAMES", "Given names");
        var nFirst = DomainTextValidation.OptionalSingleLine(firstSurname, SurnameMaxLength, "INVALID_FIRST_SURNAME", "First surname");
        var nSecond = DomainTextValidation.OptionalSingleLine(secondSurname, SurnameMaxLength, "INVALID_SECOND_SURNAME", "Second surname");

        ValidateBirthDateStructure(birthDate);
        var clinicToday = ClinicalClock.TodayInClinicTime(utcNow);
        if (birthDate > clinicToday)
        {
            throw new ClinicalDomainException("BIRTH_DATE_IN_FUTURE", "Birth date cannot be in the future relative to clinic time (GMT-6).");
        }

        if (sex.HasValue && !Enum.IsDefined(sex.Value))
        {
            throw new ClinicalDomainException("INVALID_SEX", "Sex value is not supported.");
        }

        if (maritalStatus.HasValue && !Enum.IsDefined(maritalStatus.Value))
        {
            throw new ClinicalDomainException("INVALID_MARITAL_STATUS", "Marital status value is not supported.");
        }

        return (
            nGiven,
            nFirst,
            nSecond,
            PatientAdministrativeValidation.NormalizeOptionalCurp(curp),
            DomainTextValidation.OptionalSingleLine(gender, GenderMaxLength, "INVALID_GENDER", "Gender"),
            DomainTextValidation.OptionalSingleLine(occupation, OccupationMaxLength, "INVALID_OCCUPATION", "Occupation"),
            PatientAdministrativeValidation.NormalizeOptionalPhone(phone),
            PatientAdministrativeValidation.NormalizeOptionalEmail(email));
    }
}
