using Clinical.Application.Common;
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
    IOptions<TenantDatabasesOptions> options) : ITenantConnectionResolver
{
    public const string RequiredDatabaseName = "clinical";
    public const string RequiredUsername = "clinical_owner";
    public const int MaxBoundedTimeoutSeconds = 30;

    public string ResolveConnectionString(Guid tenantId)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantConnectionUnavailable,
                "Tenant identifier cannot be empty when resolving database connection.");
        }

        var configuredDir = options.Value.SecretsDirectory;
        if (string.IsNullOrWhiteSpace(configuredDir))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantConnectionUnavailable,
                "Tenant connection directory is not configured.");
        }

        string baseDirectory;
        try
        {
            baseDirectory = Path.GetFullPath(configuredDir.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantConnectionUnavailable,
                "Tenant connection directory configuration is invalid.");
        }

        if (!Directory.Exists(baseDirectory))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantConnectionUnavailable,
                "Tenant connection directory does not exist.");
        }

        var expectedFileName = $"{tenantId:D}.connection";
        var fullFilePath = Path.GetFullPath(Path.Combine(baseDirectory, expectedFileName));
        var normalizedBasePrefix = baseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;

        if (!fullFilePath.StartsWith(normalizedBasePrefix, StringComparison.Ordinal))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantConnectionUnavailable,
                "Resolved connection path escaped configured directory.");
        }

        if (!File.Exists(fullFilePath))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantConnectionUnavailable,
                "Connection file for the requested tenant was not found.");
        }

        string rawConnectionString;
        try
        {
            rawConnectionString = File.ReadAllText(fullFilePath).Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantConnectionUnavailable,
                "Connection file for the requested tenant could not be read.",
                ex);
        }

        if (string.IsNullOrWhiteSpace(rawConnectionString))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantConnectionUnavailable,
                "Connection file for the requested tenant is empty.");
        }

        return ValidateAndNormalizeConnectionString(rawConnectionString);
    }

    internal static string ValidateAndNormalizeConnectionString(string rawConnectionString)
    {
        NpgsqlConnectionStringBuilder builder;
        try
        {
            builder = new NpgsqlConnectionStringBuilder(rawConnectionString);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or KeyNotFoundException)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantConnectionUnavailable,
                "Tenant database connection string format is invalid.");
        }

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

        if (builder.Timeout <= 0 || builder.Timeout > MaxBoundedTimeoutSeconds)
        {
            builder.Timeout = 5;
        }

        if (builder.CommandTimeout <= 0 || builder.CommandTimeout > MaxBoundedTimeoutSeconds)
        {
            builder.CommandTimeout = 15;
        }

        builder.PersistSecurityInfo = false;
        return builder.ConnectionString;
    }
}
