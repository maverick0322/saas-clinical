using Clinical.Application.Common;
using Clinical.Infrastructure.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Clinical.Infrastructure.Multitenancy;

internal interface ITenantConnectionResolver
{
    string ResolveConnectionString(Guid tenantId);
}

/// <summary>
/// Resolves per-tenant PostgreSQL connection strings from <c>{tenantId:D}.connection</c> files
/// using strict fail-closed validation and zero fallbacks.
/// </summary>
internal sealed class FileSystemTenantConnectionResolver(
    IOptions<TenantDatabasesOptions> options,
    ILogger<FileSystemTenantConnectionResolver>? logger = null) : ITenantConnectionResolver
{
    public const string RequiredDatabaseName = "clinical";
    public const string RequiredUsername = "clinical_owner";
    public const int MaxBoundedTimeoutSeconds = 30;

    public string ResolveConnectionString(Guid tenantId)
    {
        var rawConnectionString = TenantSecretFileReader.ReadRequiredSecret(
            tenantId,
            options.Value.SecretsDirectory,
            $"{tenantId:D}.connection",
            ClinicalErrorCode.TenantConnectionUnavailable,
            "Tenant database connection",
            logger);

        return ValidateAndNormalizeConnectionString(rawConnectionString);
    }

    internal static string ValidateAndNormalizeConnectionString(string rawConnectionString)
    {
        var builder = ParseConnectionString(rawConnectionString);
        ValidateSecurityRequirements(builder);
        ApplyBoundedTimeouts(builder);
        builder.PersistSecurityInfo = false;
        return builder.ConnectionString;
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
                "Tenant database connection string format is invalid.");
        }
    }

    private static void ValidateSecurityRequirements(NpgsqlConnectionStringBuilder builder)
    {
        if (string.IsNullOrWhiteSpace(builder.Host))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantConnectionUnavailable,
                "Tenant database connection string is missing host.");
        }

        if (!string.Equals(builder.Database, RequiredDatabaseName, StringComparison.Ordinal))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantConnectionUnavailable,
                "Tenant database connection string does not target the clinical database.");
        }

        if (!string.Equals(builder.Username, RequiredUsername, StringComparison.Ordinal))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantConnectionUnavailable,
                "Tenant database connection string does not use the clinical_owner role.");
        }

        if (string.IsNullOrEmpty(builder.Password))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantConnectionUnavailable,
                "Tenant database connection string is missing credentials.");
        }

        if (builder.SslMode < SslMode.Require)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantConnectionUnavailable,
                "Tenant database connection string must require TLS (SslMode=Require or stronger).");
        }
    }

    private static void ApplyBoundedTimeouts(NpgsqlConnectionStringBuilder builder)
    {
        if (builder.Timeout <= 0 || builder.Timeout > MaxBoundedTimeoutSeconds)
        {
            builder.Timeout = 5;
        }

        if (builder.CommandTimeout <= 0 || builder.CommandTimeout > MaxBoundedTimeoutSeconds)
        {
            builder.CommandTimeout = 15;
        }
    }
}
