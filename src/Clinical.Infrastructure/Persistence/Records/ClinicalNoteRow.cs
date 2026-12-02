namespace Clinical.Infrastructure.Persistence.Records;

internal sealed class ClinicalNoteRow
{
    public Guid Id { get; set; }
    public Guid EncounterId { get; set; }
    public Guid AuthorAccountId { get; set; }
    public byte[]? SubjectiveCipher { get; set; }
    public byte[]? ObjectiveCipher { get; set; }
    public byte[]? AssessmentCipher { get; set; }
    public byte[]? PlanCipher { get; set; }
    public string Status { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset? UpdatedAtUtc { get; set; }
    public DateTimeOffset? ClosedAtUtc { get; set; }
    public Guid ConcurrencyStamp { get; set; }
}

internal sealed class ClinicalNoteAddendumRow
{
    public Guid Id { get; set; }
    public Guid ClinicalNoteId { get; set; }
    public Guid AuthorAccountId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public byte[] ReasonCipher { get; set; } = [];
    public byte[] ContentCipher { get; set; } = [];
}
