namespace Clinical.Infrastructure.Security;

/// <summary>
/// Options pointing to the read-only directory containing per-tenant <c>{tenantId:D}.v{version}.key</c> files.
/// </summary>
public sealed class TenantEncryptionOptions
{
    public const string SectionName = "TenantEncryption";

    public string KeysDirectory { get; set; } = string.Empty;
}
