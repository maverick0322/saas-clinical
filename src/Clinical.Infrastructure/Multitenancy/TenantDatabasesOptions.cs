namespace Clinical.Infrastructure.Multitenancy;

/// <summary>
/// Options for per-tenant PostgreSQL connection secrets, TLS CA trust verification, and deterministic CNPG hosts.
/// </summary>
public sealed class TenantDatabasesOptions
{
    public const string SectionName = "TenantDatabases";
    public const string DefaultTrustDirectory = "/etc/saas/pki/postgresql";
    public const string DefaultCommonCaFileName = "ca.crt";
    public const string DefaultServiceDnsSuffix = "svc";
    public const int DefaultAllowedPort = 5432;
    public const int DefaultPreparationLockTimeoutSeconds = 10;

    public string SecretsDirectory { get; set; } = string.Empty;

    public string TrustDirectory { get; set; } = DefaultTrustDirectory;

    public string CommonCaFileName { get; set; } = DefaultCommonCaFileName;

    public string ServiceDnsSuffix { get; set; } = DefaultServiceDnsSuffix;

    public int AllowedPort { get; set; } = DefaultAllowedPort;

    public int PreparationLockTimeoutSeconds { get; set; } = DefaultPreparationLockTimeoutSeconds;

    public TenantLegacyTlsExceptionOptions LegacyLabException { get; set; } = new();
}

/// <summary>
/// Explicit exception binding for a preserved cluster using an alternate PostgreSQL CA file.
/// Disabled by default and strictly scoped by tenant, hostname, and infrastructure reference.
/// </summary>
public sealed class TenantLegacyTlsExceptionOptions
{
    public const string DefaultLegacyCaFileName = "legacy-lab-ca.crt";

    public bool Enabled { get; set; }

    public Guid? TenantId { get; set; }

    public string ExpectedHost { get; set; } = string.Empty;

    public string ExpectedInfrastructureResourceRef { get; set; } = string.Empty;

    public string CaFileName { get; set; } = DefaultLegacyCaFileName;

    public bool MatchesConnection(Guid tenantId, string host) =>
        Enabled
        && TenantId.HasValue
        && TenantId.Value != Guid.Empty
        && TenantId.Value == tenantId
        && !string.IsNullOrWhiteSpace(ExpectedHost)
        && !string.IsNullOrWhiteSpace(host)
        && string.Equals(ExpectedHost.Trim(), host.Trim(), StringComparison.OrdinalIgnoreCase);

    public bool MatchesInfrastructureReference(string? infrastructureResourceRef) =>
        !string.IsNullOrWhiteSpace(ExpectedInfrastructureResourceRef)
        && !string.IsNullOrWhiteSpace(infrastructureResourceRef)
        && string.Equals(
            ExpectedInfrastructureResourceRef.Trim(),
            infrastructureResourceRef.Trim(),
            StringComparison.Ordinal);
}
