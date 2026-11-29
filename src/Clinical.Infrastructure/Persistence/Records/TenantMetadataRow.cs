namespace Clinical.Infrastructure.Persistence.Records;

internal sealed class TenantMetadataRow
{
    public short SingletonId { get; set; }
    public Guid TenantId { get; set; }
    public DateTimeOffset InitializedAtUtc { get; set; }
}
