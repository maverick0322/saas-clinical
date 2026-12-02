namespace Clinical.Infrastructure.Persistence.Records;

internal sealed class AllergyRow
{
    public Guid Id { get; set; }
    public Guid ClinicalRecordId { get; set; }
    public byte[] AllergenCipher { get; set; } = [];
    public byte[]? ReactionCipher { get; set; }
    public byte[]? SeverityCipher { get; set; }
    public byte[] SourceCipher { get; set; } = [];
    public bool IsProfessionalSource { get; set; }
    public DateTimeOffset RecordedAtUtc { get; set; }
    public Guid RecordedBy { get; set; }
    public Guid? SupersedesId { get; set; }
    public Guid? SupersededById { get; set; }
    public DateTimeOffset? SupersededAtUtc { get; set; }
    public Guid? SupersededBy { get; set; }
    public byte[]? CorrectionReasonCipher { get; set; }
}
