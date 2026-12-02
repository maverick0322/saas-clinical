using Clinical.Application.Common;
using Clinical.Application.Features.Tenants.EnsureClinicalTenantReady;
using Clinical.Infrastructure.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Clinical.Infrastructure.Multitenancy;

internal sealed record ResolvedTenantConnection(
    string ConnectionString,
    string Host,
    int Port,
    bool UsedLegacyCa,
    string? ExpectedLegacyInfrastructureRef);

internal interface ITenantConnectionResolver
{
    string ResolveConnectionString(Guid tenantId);

    ResolvedTenantConnection ResolveConnection(
        Guid tenantId,
        InfrastructureResourceReference? expectedInfrastructureRef = null);
}

/// <summary>
/// Resolves per-tenant PostgreSQL connection strings from <c>{tenantId:D}.connection</c> files,
/// enforcing deterministic destinations, trusted CA verification, and <c>SslMode=VerifyFull</c>.
/// </summary>
internal sealed class FileSystemTenantConnectionResolver(
    IOptions<TenantDatabasesOptions> options,
    ILogger<FileSystemTenantConnectionResolver>? logger = null,
    ITenantDestinationPolicy? destinationPolicy = null,
    PostgreSqlTlsTrustResolver? tlsTrustResolver = null) : ITenantConnectionResolver
{
    public const string RequiredDatabaseName = "clinical";
    public const string RequiredUsername = "clinical_owner";
    public const int MaxBoundedTimeoutSeconds = 30;

    private readonly ITenantDestinationPolicy _destinationPolicy =
        destinationPolicy ?? new StandardCnpgDestinationPolicy(options);

    private readonly PostgreSqlTlsTrustResolver _tlsTrustResolver =
        tlsTrustResolver ?? new PostgreSqlTlsTrustResolver(options);

    public string ResolveConnectionString(Guid tenantId) =>
        ResolveConnection(tenantId, expectedInfrastructureRef: null).ConnectionString;

    public ResolvedTenantConnection ResolveConnection(
        Guid tenantId,
        InfrastructureResourceReference? expectedInfrastructureRef = null)
    {
        var rawConnectionString = TenantSecretFileReader.ReadRequiredSecret(
            tenantId,
            options.Value.SecretsDirectory,
            $"{tenantId:D}.connection",
            ClinicalErrorCode.TenantConnectionUnavailable,
            "Tenant database connection",
            logger,
            notFoundStableCode: "CLINICAL_CONNECTION_FILE_NOT_PROJECTED",
            invalidStableCode: "CLINICAL_CONNECTION_INVALID");

        var builder = ParseAndValidateSecurityRequirements(rawConnectionString);
        var host = builder.Host!.Trim();

        _destinationPolicy.ValidateDestination(tenantId, host, builder.Port, expectedInfrastructureRef);

        var trust = _tlsTrustResolver.ResolveTrust(tenantId, host, expectedInfrastructureRef);
        ValidateOptionalDsnRootCertificate(builder.RootCertificate, trust.CaCertificatePath);

        ApplyEffectiveVerifyFullSettings(builder, trust.CaCertificatePath);

        return new ResolvedTenantConnection(
            builder.ConnectionString,
            host,
            builder.Port,
            trust.UsedLegacyCa,
            trust.ExpectedLegacyInfrastructureRef);
    }

    internal static string ValidateAndNormalizeConnectionString(
        string rawConnectionString,
        string? trustedCaCertificatePath = null)
    {
        var builder = ParseAndValidateSecurityRequirements(rawConnectionString);
        if (!string.IsNullOrWhiteSpace(trustedCaCertificatePath))
        {
            ValidateOptionalDsnRootCertificate(builder.RootCertificate, trustedCaCertificatePath);
            ApplyEffectiveVerifyFullSettings(builder, trustedCaCertificatePath);
        }
        else
        {
            ApplyBoundedTimeoutsAndDisableSecurityInfo(builder);
            builder.SslMode = SslMode.VerifyFull;
            builder.Remove("Trust Server Certificate");
        }

        return builder.ConnectionString;
    }

    private static NpgsqlConnectionStringBuilder ParseAndValidateSecurityRequirements(string rawConnectionString)
    {
        var builder = ParseConnectionString(rawConnectionString);
        ValidateSecurityRequirements(builder);
        return builder;
    }

    private static NpgsqlConnectionStringBuilder ParseConnectionString(string rawConnectionString)
    {
        try
        {
            return new NpgsqlConnectionStringBuilder(rawConnectionString);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or KeyNotFoundException)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantConnectionUnavailable,
                "Tenant database connection string format is invalid.",
                "CLINICAL_CONNECTION_INVALID");
        }
    }

    private static void ValidateSecurityRequirements(NpgsqlConnectionStringBuilder builder)
    {
        if (string.IsNullOrWhiteSpace(builder.Host))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantConnectionUnavailable,
                "Tenant database connection string is missing host.",
                "CLINICAL_CONNECTION_INVALID");
        }

        if (!string.Equals(builder.Database, RequiredDatabaseName, StringComparison.Ordinal))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantConnectionUnavailable,
                "Tenant database connection string does not target the clinical database.",
                "CLINICAL_CONNECTION_INVALID");
        }

        if (!string.Equals(builder.Username, RequiredUsername, StringComparison.Ordinal))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantConnectionUnavailable,
                "Tenant database connection string does not use the clinical_owner role.",
                "CLINICAL_CONNECTION_INVALID");
        }

        if (string.IsNullOrEmpty(builder.Password))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantConnectionUnavailable,
                "Tenant database connection string is missing credentials.",
                "CLINICAL_CONNECTION_INVALID");
        }

        if (builder.SslMode < SslMode.Require || HasExplicitTrustServerCertificateEnabled(builder))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantConnectionUnavailable,
                "Tenant database connection string must require TLS server verification without insecure fallbacks.",
                "CLINICAL_TLS_DOWNGRADE_REJECTED");
        }
    }

    private static bool HasExplicitTrustServerCertificateEnabled(NpgsqlConnectionStringBuilder builder) =>
        builder.TryGetValue("Trust Server Certificate", out var value)
        && bool.TryParse(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture), out var enabled)
        && enabled;

    private static void ValidateOptionalDsnRootCertificate(string? dsnRootCert, string trustedCaPath)
    {
        if (string.IsNullOrWhiteSpace(dsnRootCert))
        {
            return;
        }

        if (dsnRootCert.Contains("..", StringComparison.Ordinal))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantConnectionUnavailable,
                "Tenant database connection string specifies an invalid certificate path.",
                "CLINICAL_UNTRUSTED_DSN_CA_PATH");
        }

        string resolvedDsnCa;
        try
        {
            resolvedDsnCa = Path.GetFullPath(dsnRootCert.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantConnectionUnavailable,
                "Tenant database connection string specifies an invalid certificate path.",
                "CLINICAL_UNTRUSTED_DSN_CA_PATH");
        }

        if (!string.Equals(resolvedDsnCa, Path.GetFullPath(trustedCaPath), StringComparison.Ordinal))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantConnectionUnavailable,
                "Tenant database connection string specifies an untrusted CA certificate path.",
                "CLINICAL_UNTRUSTED_DSN_CA_PATH");
        }
    }

    private static void ApplyEffectiveVerifyFullSettings(
        NpgsqlConnectionStringBuilder builder,
        string resolvedCaPath)
    {
        builder.SslMode = SslMode.VerifyFull;
        builder.Remove("Trust Server Certificate");
        builder.RootCertificate = resolvedCaPath;
        ApplyBoundedTimeoutsAndDisableSecurityInfo(builder);
    }

    private static void ApplyBoundedTimeoutsAndDisableSecurityInfo(NpgsqlConnectionStringBuilder builder)
    {
        if (builder.Timeout <= 0 || builder.Timeout > MaxBoundedTimeoutSeconds)
        {
            builder.Timeout = 5;
        }

        if (builder.CommandTimeout <= 0 || builder.CommandTimeout > MaxBoundedTimeoutSeconds)
        {
            builder.CommandTimeout = 15;
        }

        builder.PersistSecurityInfo = false;
    }
}
