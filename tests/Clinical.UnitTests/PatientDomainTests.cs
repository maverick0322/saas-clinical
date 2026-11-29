using Clinical.Domain.Common;
using Clinical.Domain.Patients;
using Xunit;

namespace Clinical.UnitTests;

public sealed class PatientDomainTests
{
    private static readonly DateTimeOffset FixedUtcNow = new(2026, 11, 28, 18, 0, 0, TimeSpan.Zero);
    private static readonly Guid ActorId = Guid.Parse("11111111-1111-7111-8111-111111111111");

    [Fact]
    public void Create_MinimalValidPatient_WithCompoundNameAndZeroOrOneSurname_DerivesNamesAndCollapsesOptionalWhitespace()
    {
        var id = Guid.Parse("01936000-0000-7000-8000-000000000001");
        var stamp = Guid.Parse("01936000-0000-7000-8000-000000000002");

        var noSurnames = Patient.Create(
            id,
            PatientCode.Format(1),
            "  María   José ",
            "   ",
            null,
            new DateOnly(1995, 5, 14),
            " ",
            null,
            "   ",
            null,
            null,
            " ",
            null,
            PatientAddress.Create(" ", null, null, null, null, null, null, null),
            EmergencyContact.Create(" ", " ", null),
            FixedUtcNow,
            ActorId,
            stamp);

        Assert.Equal("PAC-000001", noSurnames.PatientCode);
        Assert.Equal("María   José", noSurnames.GivenNames);
        Assert.Null(noSurnames.FirstSurname);
        Assert.Null(noSurnames.SecondSurname);
        Assert.Equal("María   José", noSurnames.FullName);
        Assert.Equal("maria jose", noSurnames.SearchName);
        Assert.Null(noSurnames.Curp);
        Assert.Null(noSurnames.Address);
        Assert.Null(noSurnames.EmergencyContact);

        var oneSurname = Patient.Create(
            id,
            PatientCode.Format(42),
            "José Ángel",
            "Peña",
            null,
            new DateOnly(1990, 1, 1),
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            FixedUtcNow,
            ActorId,
            stamp);

        Assert.Equal("PAC-000042", oneSurname.PatientCode);
        Assert.Equal("José Ángel Peña", oneSurname.FullName);
        Assert.Equal("jose angel pena", oneSurname.SearchName);
    }

    [Fact]
    public void Create_ExtendedAdministrativeData_ValidatesAndPreservesLeadingZeroPostalCode()
    {
        var address = PatientAddress.Create(
            "Av. Reforma",
            "120",
            "B-4",
            "Centro",
            "Cuauhtémoc",
            "CDMX",
            "06000",
            "México");
        var contact = EmergencyContact.Create("Ana López", "Hermana", "+52 55 1234-5678");

        var patient = Patient.Create(
            Guid.Parse("01936000-0000-7000-8000-000000000010"),
            PatientCode.Format(1_250_000),
            "Carlos",
            "Ramírez",
            "Núñez",
            new DateOnly(1988, 12, 3),
            "ramc881203hdfrmn09",
            Sex.Male,
            "Hombre",
            MaritalStatus.Married,
            "Ingeniero",
            "+1 (555) 234-5678",
            "carlos.ramirez@example.test",
            address,
            contact,
            FixedUtcNow,
            ActorId,
            Guid.Parse("01936000-0000-7000-8000-000000000011"));

        Assert.Equal("PAC-1250000", patient.PatientCode);
        Assert.Equal("RAMC881203HDFRMN09", patient.Curp);
        Assert.Equal("06000", patient.Address?.PostalCode);
        Assert.Equal("Ana López", patient.EmergencyContact?.Name);
        Assert.Equal("Carlos Ramírez Núñez", patient.FullName);
        Assert.Equal("carlos ramirez nunez", patient.SearchName);
    }

    [Fact]
    public void Create_FutureBirthDateRelativeToGmt6_IsRejected()
    {
        // 2026-11-29T03:00:00Z corresponds to 2026-11-28 21:00 in GMT-6.
        var utcTime = new DateTimeOffset(2026, 11, 29, 3, 0, 0, TimeSpan.Zero);

        var sameClinicDay = Patient.Create(
            Guid.CreateVersion7(),
            PatientCode.Format(1),
            "Lucía",
            "Méndez",
            null,
            new DateOnly(2026, 11, 28),
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            utcTime,
            ActorId,
            Guid.CreateVersion7());
        Assert.Equal(new DateOnly(2026, 11, 28), sameClinicDay.BirthDate);

        var ex = Assert.Throws<ClinicalDomainException>(() =>
            Patient.Create(
                Guid.CreateVersion7(),
                PatientCode.Format(2),
                "Lucía",
                "Méndez",
                null,
                new DateOnly(2026, 11, 29),
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                utcTime,
                ActorId,
                Guid.CreateVersion7()));

        Assert.Equal("BIRTH_DATE_IN_FUTURE", ex.Code);
    }

    [Theory]
    [InlineData("", "INVALID_GIVEN_NAMES")]
    [InlineData("Nombre\u0007Control", "INVALID_GIVEN_NAMES")]
    public void Create_InvalidGivenNames_Throws(string givenNames, string expectedCode)
    {
        var ex = Assert.Throws<ClinicalDomainException>(() =>
            Patient.Create(
                Guid.CreateVersion7(),
                PatientCode.Format(1),
                givenNames,
                null,
                null,
                new DateOnly(2000, 1, 1),
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                FixedUtcNow,
                ActorId,
                Guid.CreateVersion7()));

        Assert.Equal(expectedCode, ex.Code);
    }

    [Fact]
    public void Create_InvalidCurpPhoneEmailAndEmergencyContact_Throws()
    {
        Assert.Throws<ClinicalDomainException>(() => CreateWith(curp: "SHORTCURP"));
        Assert.Throws<ClinicalDomainException>(() => CreateWith(phone: "123"));
        Assert.Throws<ClinicalDomainException>(() => CreateWith(phone: "55+1234567"));
        Assert.Throws<ClinicalDomainException>(() => CreateWith(email: "Juan <juan@example.test>"));
        Assert.Throws<ClinicalDomainException>(() => CreateWith(email: "not-an-email"));
        Assert.Throws<ClinicalDomainException>(() => EmergencyContact.Create(null, "Madre", "5512345678"));
        Assert.Throws<ClinicalDomainException>(() => PatientCode.Format(0));
        Assert.Throws<ClinicalDomainException>(() => PatientCode.Validate("PAC-12345"));
    }

    [Fact]
    public void UpdateAdministrativeData_PreservesIdentityCodeAndCreationAudit_AndRotatesSearchNameAndStamp()
    {
        var id = Guid.Parse("01936000-0000-7000-8000-000000000020");
        var initialStamp = Guid.Parse("01936000-0000-7000-8000-000000000021");
        var newStamp = Guid.Parse("01936000-0000-7000-8000-000000000022");
        var updaterId = Guid.Parse("22222222-2222-7222-8222-222222222222");

        var patient = Patient.Create(
            id,
            "PAC-000009",
            "Sofía",
            "Gómez",
            null,
            new DateOnly(1992, 4, 10),
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            FixedUtcNow,
            ActorId,
            initialStamp);

        var updatedAt = FixedUtcNow.AddHours(2);
        patient.UpdateAdministrativeData(
            "Sofía Elena",
            "Gómez",
            "Pérez",
            new DateOnly(1992, 4, 10),
            null,
            Sex.Female,
            "Mujer",
            MaritalStatus.Single,
            "Docente",
            "5512345678",
            "sofia@example.test",
            null,
            null,
            updatedAt,
            updaterId,
            newStamp);

        Assert.Equal(id, patient.Id);
        Assert.Equal("PAC-000009", patient.PatientCode);
        Assert.Equal(FixedUtcNow, patient.CreatedAt);
        Assert.Equal(ActorId, patient.CreatedBy);
        Assert.Equal(updatedAt, patient.UpdatedAt);
        Assert.Equal(updaterId, patient.UpdatedBy);
        Assert.Equal(newStamp, patient.ConcurrencyStamp);
        Assert.Equal("sofia elena gomez perez", patient.SearchName);
    }

    private static Patient CreateWith(string? curp = null, string? phone = null, string? email = null) =>
        Patient.Create(
            Guid.CreateVersion7(),
            PatientCode.Format(1),
            "Laura",
            "Díaz",
            null,
            new DateOnly(1995, 2, 20),
            curp,
            null,
            null,
            null,
            null,
            phone,
            email,
            null,
            null,
            FixedUtcNow,
            ActorId,
            Guid.CreateVersion7());
}
