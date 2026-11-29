namespace Clinical.Infrastructure.Persistence.Records;

internal sealed class AllergyRow
{
    public Guid Id { get; set; }
    public Guid ClinicalRecordId { get; set; }
    public byte[] AllergenCipher { get; set; } = [];
    public byte[]? ReactionCipher { get; set; }
    public byte[]? SeverityCipher { get; set; }
    public byte[] SourceCipher { get; set; } = [];
    public DateTimeOffset RecordedAtUtc { get; set; }
    public Guid RecordedBy { get; set; }
}
