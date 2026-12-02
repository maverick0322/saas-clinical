using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Clinical.Application.Common;
using Clinical.Application.Features.Tenants.EnsureClinicalTenantReady;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Clinical.Infrastructure.Multitenancy;

internal sealed record ResolvedPostgreSqlTrust(
    string CaCertificatePath,
    bool UsedLegacyCa,
    string? ExpectedLegacyInfrastructureRef);

/// <summary>
/// Resolves trusted PostgreSQL root CA certificates (<c>SslMode=VerifyFull</c>) from a read-only trust directory.
/// Never falls back from common CA to legacy CA automatically.
/// </summary>
internal sealed class PostgreSqlTlsTrustResolver(
    IOptions<TenantDatabasesOptions> options,
    ILogger<PostgreSqlTlsTrustResolver>? logger = null)
{
    public ResolvedPostgreSqlTrust ResolveTrust(
        Guid tenantId,
        string host,
        InfrastructureResourceReference? expectedInfrastructureRef)
    {
        var effectiveLogger = logger ?? (ILogger)NullLogger.Instance;
        var cfg = options.Value;

        var trustDir = ResolveSafeTrustDirectory(cfg.TrustDirectory, effectiveLogger);
        var commonFileName = ValidateSafeCaFileName(cfg.CommonCaFileName, "CommonCaFileName", effectiveLogger);

        var legacy = cfg.LegacyLabException ?? new TenantLegacyTlsExceptionOptions();
        var useLegacy = legacy.Enabled
            && legacy.MatchesConnection(tenantId, host);

        string selectedFileName;
        string? expectedLegacyInfraRef = null;

        if (useLegacy)
        {
            selectedFileName = ValidateLegacyException(legacy, commonFileName, expectedInfrastructureRef, tenantId, effectiveLogger);
            expectedLegacyInfraRef = legacy.ExpectedInfrastructureResourceRef.Trim();
        }
        else
        {
            selectedFileName = commonFileName;
        }

        var fullCaPath = CombineAndVerifyInsideDirectory(trustDir, selectedFileName, effectiveLogger);
        VerifyReadableX509Pem(fullCaPath, tenantId, useLegacy, effectiveLogger);

        return new ResolvedPostgreSqlTrust(fullCaPath, useLegacy, expectedLegacyInfraRef);
    }

    private static string ValidateLegacyException(
        TenantLegacyTlsExceptionOptions legacy,
        string commonFileName,
        InfrastructureResourceReference? expectedInfrastructureRef,
        Guid tenantId,
        ILogger logger)
    {
        if (!InfrastructureResourceReference.TryParse(legacy.ExpectedInfrastructureResourceRef, out _))
        {
            logger.LogError(
                "Legacy PostgreSQL TLS exception configuration has invalid ExpectedInfrastructureResourceRef for TenantId={TenantId}.",
                tenantId);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantConnectionUnavailable,
                "Legacy PostgreSQL TLS exception configuration is invalid.",
                "CLINICAL_POSTGRES_CA_INVALID");
        }

        if (expectedInfrastructureRef is not null
            && !legacy.MatchesInfrastructureReference(expectedInfrastructureRef.RawValue))
        {
            logger.LogError(
                "Legacy PostgreSQL TLS exception rejected due to incompatible infrastructure reference for TenantId={TenantId}.",
                tenantId);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantIdentityMismatch,
                "Legacy PostgreSQL TLS exception does not match the requested infrastructure reference.",
                "CLINICAL_LEGACY_TLS_INFRA_MISMATCH");
        }

        var legacyFileName = ValidateSafeCaFileName(legacy.CaFileName, "LegacyLabException:CaFileName", logger);
        if (string.Equals(legacyFileName, commonFileName, StringComparison.Ordinal))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantConnectionUnavailable,
                "Legacy PostgreSQL CA filename must differ from common CA filename.",
                "CLINICAL_POSTGRES_CA_INVALID");
        }

        return legacyFileName;
    }

    private static string ResolveSafeTrustDirectory(string? rawTrustDirectory, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(rawTrustDirectory)
            || rawTrustDirectory.Contains("..", StringComparison.Ordinal))
        {
            logger.LogError("PostgreSQL TLS trust directory is missing or contains invalid traversal segments.");
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantConnectionUnavailable,
                "PostgreSQL TLS trust directory configuration is invalid.",
                "CLINICAL_POSTGRES_CA_INVALID");
        }

        string fullDir;
        try
        {
            fullDir = Path.GetFullPath(rawTrustDirectory.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            logger.LogError(
                "PostgreSQL TLS trust directory path could not be resolved (ExceptionType={ExceptionType}).",
                ex.GetType().Name);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantConnectionUnavailable,
                "PostgreSQL TLS trust directory path is invalid.",
                "CLINICAL_POSTGRES_CA_INVALID");
        }

        if (!Directory.Exists(fullDir))
        {
            logger.LogError("Configured PostgreSQL TLS trust directory does not exist.");
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantConnectionUnavailable,
                "PostgreSQL TLS trust directory does not exist.",
                "CLINICAL_POSTGRES_CA_UNAVAILABLE");
        }

        return fullDir;
    }

    private static string ValidateSafeCaFileName(string? fileName, string settingName, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(fileName)
            || !string.Equals(fileName, fileName.Trim(), StringComparison.Ordinal)
            || fileName.Contains("..", StringComparison.Ordinal)
            || fileName.Contains('/', StringComparison.Ordinal)
            || fileName.Contains('\\', StringComparison.Ordinal))
        {
            logger.LogError("PostgreSQL TLS CA file setting {SettingName} is invalid.", settingName);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantConnectionUnavailable,
                "PostgreSQL CA filename configuration is invalid.",
                "CLINICAL_POSTGRES_CA_INVALID");
        }

        return fileName;
    }

    private static string CombineAndVerifyInsideDirectory(string baseDir, string fileName, ILogger logger)
    {
        var fullPath = Path.GetFullPath(Path.Combine(baseDir, fileName));
        var prefix = baseDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(prefix, StringComparison.Ordinal))
        {
            logger.LogError("Resolved PostgreSQL CA certificate path escaped configured trust directory.");
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantConnectionUnavailable,
                "Resolved PostgreSQL CA certificate path escaped trust directory.",
                "CLINICAL_POSTGRES_CA_INVALID");
        }

        if (!File.Exists(fullPath))
        {
            logger.LogError("Configured PostgreSQL CA certificate file was not found.");
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantConnectionUnavailable,
                "Configured PostgreSQL CA certificate file was not found.",
                "CLINICAL_POSTGRES_CA_UNAVAILABLE");
        }

        return fullPath;
    }

    private static void VerifyReadableX509Pem(string fullPath, Guid tenantId, bool isLegacy, ILogger logger)
    {
        try
        {
            using var cert = X509CertificateLoader.LoadCertificateFromFile(fullPath);
            if (cert.RawData.Length == 0)
            {
                throw new CryptographicException("Empty X.509 certificate payload.");
            }
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
        {
            logger.LogError(
                "Configured PostgreSQL CA certificate is invalid or unreadable for TenantId={TenantId} (IsLegacyCa={IsLegacyCa}, ExceptionType={ExceptionType}).",
                tenantId,
                isLegacy,
                ex.GetType().Name);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantConnectionUnavailable,
                "Configured PostgreSQL CA certificate could not be loaded.",
                "CLINICAL_POSTGRES_CA_INVALID");
        }
    }
}
