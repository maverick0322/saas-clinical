namespace Clinical.Infrastructure.Multitenancy;

/// <summary>
/// Options pointing to the read-only directory containing per-tenant <c>{tenantId:D}.connection</c> files.
/// </summary>
public sealed class TenantDatabasesOptions
{
    public const string SectionName = "TenantDatabases";

    public string SecretsDirectory { get; set; } = string.Empty;
}
