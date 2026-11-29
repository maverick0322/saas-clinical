using Clinical.Application.Common;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Clinical.Infrastructure.Security;

/// <summary>
/// Shared fail-closed reader for per-tenant filesystem secret files without path or secret leakage.
/// </summary>
internal static class TenantSecretFileReader
{
    public static string ReadRequiredSecret(
        Guid tenantId,
        string? configuredDirectory,
        string expectedFileName,
        ClinicalErrorCode errorCode,
        string resourceLabel,
        ILogger? logger)
    {
        var effectiveLogger = logger ?? NullLogger.Instance;
        var baseDirectory = ResolveValidatedBaseDirectory(
            tenantId,
            configuredDirectory,
            errorCode,
            resourceLabel,
            effectiveLogger);

        var fullFilePath = ResolveSafeFilePath(
            tenantId,
            baseDirectory,
            expectedFileName,
            errorCode,
            resourceLabel,
            effectiveLogger);

        if (!File.Exists(fullFilePath))
        {
            effectiveLogger.LogWarning(
                "{ResourceLabel} file not found for TenantId={TenantId} (ErrorCode={ErrorCode}).",
                resourceLabel,
                tenantId,
                errorCode);
            throw new ClinicalApplicationException(
                errorCode,
                $"{resourceLabel} file for the requested tenant was not found.");
        }

        string rawContent;
        try
        {
            rawContent = File.ReadAllText(fullFilePath).Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            effectiveLogger.LogError(
                "Failed to read {ResourceLabel} file for TenantId={TenantId} (ErrorCode={ErrorCode}, ExceptionType={ExceptionType}).",
                resourceLabel,
                tenantId,
                errorCode,
                ex.GetType().Name);
            throw new ClinicalApplicationException(
                errorCode,
                $"{resourceLabel} file for the requested tenant could not be read.");
        }

        if (string.IsNullOrWhiteSpace(rawContent))
        {
            effectiveLogger.LogWarning(
                "{ResourceLabel} file is empty for TenantId={TenantId} (ErrorCode={ErrorCode}).",
                resourceLabel,
                tenantId,
                errorCode);
            throw new ClinicalApplicationException(
                errorCode,
                $"{resourceLabel} file for the requested tenant is empty.");
        }

        return rawContent;
    }

    private static string ResolveValidatedBaseDirectory(
        Guid tenantId,
        string? configuredDirectory,
        ClinicalErrorCode errorCode,
        string resourceLabel,
        ILogger logger)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ClinicalApplicationException(
                errorCode,
                $"Tenant identifier cannot be empty when resolving {resourceLabel}.");
        }

        if (string.IsNullOrWhiteSpace(configuredDirectory))
        {
            logger.LogWarning(
                "{ResourceLabel} directory is not configured (ErrorCode={ErrorCode}).",
                resourceLabel,
                errorCode);
            throw new ClinicalApplicationException(
                errorCode,
                $"{resourceLabel} directory is not configured.");
        }

        string baseDirectory;
        try
        {
            baseDirectory = Path.GetFullPath(configuredDirectory.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            logger.LogWarning(
                "{ResourceLabel} directory configuration is invalid (ErrorCode={ErrorCode}, ExceptionType={ExceptionType}).",
                resourceLabel,
                errorCode,
                ex.GetType().Name);
            throw new ClinicalApplicationException(
                errorCode,
                $"{resourceLabel} directory configuration is invalid.");
        }

        if (!Directory.Exists(baseDirectory))
        {
            logger.LogWarning(
                "{ResourceLabel} directory does not exist (ErrorCode={ErrorCode}).",
                resourceLabel,
                errorCode);
            throw new ClinicalApplicationException(
                errorCode,
                $"{resourceLabel} directory does not exist.");
        }

        return baseDirectory;
    }

    private static string ResolveSafeFilePath(
        Guid tenantId,
        string baseDirectory,
        string expectedFileName,
        ClinicalErrorCode errorCode,
        string resourceLabel,
        ILogger logger)
    {
        var fullFilePath = Path.GetFullPath(Path.Combine(baseDirectory, expectedFileName));
        var normalizedBasePrefix = baseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;

        if (!fullFilePath.StartsWith(normalizedBasePrefix, StringComparison.Ordinal))
        {
            logger.LogError(
                "Resolved {ResourceLabel} file path escaped configured directory for TenantId={TenantId} (ErrorCode={ErrorCode}).",
                resourceLabel,
                tenantId,
                errorCode);
            throw new ClinicalApplicationException(
                errorCode,
                $"Resolved {resourceLabel} path escaped configured directory.");
        }

        return fullFilePath;
    }
}
