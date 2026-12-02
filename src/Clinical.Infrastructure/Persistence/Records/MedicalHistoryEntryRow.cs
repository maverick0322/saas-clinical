namespace Clinical.Infrastructure.Persistence.Records;

internal sealed class MedicalHistoryEntryRow
{
    public Guid Id { get; set; }
    public Guid ClinicalRecordId { get; set; }
    public byte[] CategoryCipher { get; set; } = [];
    public byte[] DescriptionCipher { get; set; } = [];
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
