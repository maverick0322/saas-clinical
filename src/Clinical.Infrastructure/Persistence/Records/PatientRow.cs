namespace Clinical.Infrastructure.Persistence.Records;

internal sealed class PatientRow
{
    public Guid Id { get; set; }
    public string PatientCode { get; set; } = string.Empty;
    public string GivenNames { get; set; } = string.Empty;
    public string? FirstSurname { get; set; }
    public string? SecondSurname { get; set; }
    public string SearchName { get; set; } = string.Empty;
    public byte[] BirthDateCipher { get; set; } = [];
    public byte[]? CurpCipher { get; set; }
    public byte[]? SexCipher { get; set; }
    public byte[]? GenderCipher { get; set; }
    public byte[]? MaritalStatusCipher { get; set; }
    public byte[]? OccupationCipher { get; set; }
    public byte[]? PhoneCipher { get; set; }
    public byte[]? EmailCipher { get; set; }
    public byte[]? AddressCipher { get; set; }
    public byte[]? EmergencyContactCipher { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset? UpdatedAtUtc { get; set; }
    public Guid? UpdatedBy { get; set; }
    public Guid ConcurrencyStamp { get; set; }
}
