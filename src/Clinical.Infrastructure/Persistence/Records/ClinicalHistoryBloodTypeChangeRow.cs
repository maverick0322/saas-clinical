namespace Clinical.Infrastructure.Persistence.Records;

internal sealed class ClinicalHistoryBloodTypeChangeRow
{
    public Guid Id { get; set; }
    public Guid ClinicalRecordId { get; set; }
    public byte[]? PreviousBloodTypeCipher { get; set; }
    public byte[]? NewBloodTypeCipher { get; set; }
    public byte[]? PreviousSourceCipher { get; set; }
    public byte[] SourceCipher { get; set; } = [];
    public byte[]? ReasonCipher { get; set; }
    public DateTimeOffset ChangedAtUtc { get; set; }
    public Guid ChangedByAccountId { get; set; }
}
