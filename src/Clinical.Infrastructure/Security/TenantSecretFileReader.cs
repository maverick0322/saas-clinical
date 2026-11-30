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
        ILogger? logger,
        string? notFoundStableCode = null,
        string? invalidStableCode = null)
    {
        var effectiveLogger = logger ?? NullLogger.Instance;
        var baseDirectory = ResolveValidatedBaseDirectory(
            tenantId,
            configuredDirectory,
            errorCode,
            resourceLabel,
            effectiveLogger,
            invalidStableCode);

        var fullFilePath = ResolveSafeFilePath(
            tenantId,
            baseDirectory,
            expectedFileName,
            errorCode,
            resourceLabel,
            effectiveLogger,
            invalidStableCode);

        if (!File.Exists(fullFilePath))
        {
            effectiveLogger.LogWarning(
                "{ResourceLabel} file not found for TenantId={TenantId} (ErrorCode={ErrorCode}, StableErrorCode={StableErrorCode}).",
                resourceLabel,
                tenantId,
                errorCode,
                notFoundStableCode ?? errorCode.ToString());
            throw new ClinicalApplicationException(
                errorCode,
                $"{resourceLabel} file for the requested tenant was not found.",
                notFoundStableCode);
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
                $"{resourceLabel} file for the requested tenant could not be read.",
                invalidStableCode);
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
                $"{resourceLabel} file for the requested tenant is empty.",
                invalidStableCode);
        }

        return rawContent;
    }

    private static string ResolveValidatedBaseDirectory(
        Guid tenantId,
        string? configuredDirectory,
        ClinicalErrorCode errorCode,
        string resourceLabel,
        ILogger logger,
        string? invalidStableCode)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ClinicalApplicationException(
                errorCode,
                $"Tenant identifier cannot be empty when resolving {resourceLabel}.",
                invalidStableCode);
        }

        if (string.IsNullOrWhiteSpace(configuredDirectory))
        {
            logger.LogWarning(
                "{ResourceLabel} directory is not configured (ErrorCode={ErrorCode}).",
                resourceLabel,
                errorCode);
            throw new ClinicalApplicationException(
                errorCode,
                $"{resourceLabel} directory is not configured.",
                invalidStableCode);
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
                $"{resourceLabel} directory configuration is invalid.",
                invalidStableCode);
        }

        if (!Directory.Exists(baseDirectory))
        {
            logger.LogWarning(
                "{ResourceLabel} directory does not exist (ErrorCode={ErrorCode}).",
                resourceLabel,
                errorCode);
            throw new ClinicalApplicationException(
                errorCode,
                $"{resourceLabel} directory does not exist.",
                invalidStableCode);
        }

        return baseDirectory;
    }

    private static string ResolveSafeFilePath(
        Guid tenantId,
        string baseDirectory,
        string expectedFileName,
        ClinicalErrorCode errorCode,
        string resourceLabel,
        ILogger logger,
        string? invalidStableCode)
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
                $"Resolved {resourceLabel} path escaped configured directory.",
                invalidStableCode);
        }

        return fullFilePath;
    }
}
