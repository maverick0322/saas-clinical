namespace Clinical.Infrastructure.Persistence.Records;

internal sealed class TenantMetadataRow
{
    public short SingletonId { get; set; }
    public Guid TenantId { get; set; }
    public DateTimeOffset InitializedAtUtc { get; set; }
    public string? InfrastructureResourceRef { get; set; }
    public Guid? InitialProvisioningOperationId { get; set; }
    public string? InitialProvisioningRequestId { get; set; }
    public uint? EncryptionKeyVersion { get; set; }
    public byte[]? EncryptionKeyFingerprint { get; set; }
}
