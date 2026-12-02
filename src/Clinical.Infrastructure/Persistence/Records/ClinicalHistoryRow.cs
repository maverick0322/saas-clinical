namespace Clinical.Infrastructure.Persistence.Records;

internal sealed class ClinicalHistoryRow
{
    public Guid ClinicalRecordId { get; set; }
    public byte[]? BloodTypeCipher { get; set; }
    public byte[]? BloodTypeSourceCipher { get; set; }
    public DateTimeOffset? BloodTypeRecordedAtUtc { get; set; }
    public Guid? BloodTypeRecordedBy { get; set; }
    public byte[]? NoKnownAllergiesCipher { get; set; }
    public DateTimeOffset? NoKnownAllergiesRecordedAtUtc { get; set; }
    public Guid? NoKnownAllergiesRecordedBy { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset? UpdatedAtUtc { get; set; }
    public Guid? UpdatedBy { get; set; }
    public Guid ConcurrencyStamp { get; set; }
}
