namespace Clinical.Infrastructure.Persistence.Records;

internal sealed class ClinicalIndicationRow
{
    public Guid Id { get; set; }
    public Guid EncounterId { get; set; }
    public Guid AuthorAccountId { get; set; }
    public byte[] CategoryCipher { get; set; } = [];
    public byte[] DescriptionCipher { get; set; } = [];
    public DateTimeOffset CreatedAtUtc { get; set; }
}
