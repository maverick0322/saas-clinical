namespace Clinical.Infrastructure.Persistence.Records;

internal sealed class PatientPreparationRow
{
    public Guid Id { get; set; }
    public Guid ClinicalRecordId { get; set; }
    public Guid? EncounterId { get; set; }
    public string Status { get; set; } = string.Empty;
    public byte[]? PreliminaryNotesCipher { get; set; }
    public byte[] MeasurementsCipher { get; set; } = [];
    public DateTimeOffset CreatedAtUtc { get; set; }
    public Guid CreatedByAccountId { get; set; }
    public DateTimeOffset? UpdatedAtUtc { get; set; }
    public Guid? UpdatedByAccountId { get; set; }
    public DateTimeOffset? ReviewedAtUtc { get; set; }
    public Guid? ReviewedByAccountId { get; set; }
    public Guid ConcurrencyStamp { get; set; }
}

internal sealed class PatientPreparationAddendumRow
{
    public Guid Id { get; set; }
    public Guid PatientPreparationId { get; set; }
    public Guid AuthorAccountId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public byte[] ReasonCipher { get; set; } = [];
    public byte[] ContentCipher { get; set; } = [];
}
