using Clinical.Application.Common;
using Microsoft.Extensions.Options;

namespace Clinical.Infrastructure.Security;

internal interface ITenantKeyResolver
{
    TenantKeyMaterial ResolveKey(Guid tenantId, uint keyVersion);
}

/// <summary>
/// Resolves per-tenant 256-bit AES keys from <c>{tenantId:D}.v{keyVersion}.key</c> Base64 files.
/// Never falls back across versions or tenants and never generates substitute keys.
/// </summary>
internal sealed class FileSystemTenantKeyResolver(
    IOptions<TenantEncryptionOptions> options) : ITenantKeyResolver
{
    public const uint CurrentWriteKeyVersion = 1;
    public const int RequiredKeyBytes = 32;

    public TenantKeyMaterial ResolveKey(Guid tenantId, uint keyVersion)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.EncryptionKeyUnavailable,
                "Tenant identifier cannot be empty when resolving encryption key.");
        }

        if (keyVersion < 1)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.EncryptionKeyUnavailable,
                "Encryption key version is invalid.");
        }

        var configuredDir = options.Value.KeysDirectory;
        if (string.IsNullOrWhiteSpace(configuredDir))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.EncryptionKeyUnavailable,
                "Tenant encryption keys directory is not configured.");
        }

        string baseDirectory;
        try
        {
            baseDirectory = Path.GetFullPath(configuredDir.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.EncryptionKeyUnavailable,
                "Tenant encryption keys directory configuration is invalid.");
        }

        if (!Directory.Exists(baseDirectory))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.EncryptionKeyUnavailable,
                "Tenant encryption keys directory does not exist.");
        }

        var expectedFileName = $"{tenantId:D}.v{keyVersion}.key";
        var fullFilePath = Path.GetFullPath(Path.Combine(baseDirectory, expectedFileName));
        var normalizedBasePrefix = baseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;

        if (!fullFilePath.StartsWith(normalizedBasePrefix, StringComparison.Ordinal))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.EncryptionKeyUnavailable,
                "Resolved key path escaped configured directory.");
        }

        if (!File.Exists(fullFilePath))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.EncryptionKeyUnavailable,
                $"Encryption key version v{keyVersion} for the requested tenant was not found.");
        }

        string rawBase64;
        try
        {
            rawBase64 = File.ReadAllText(fullFilePath).Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.EncryptionKeyUnavailable,
                "Encryption key file for the requested tenant could not be read.",
                ex);
        }

        if (string.IsNullOrWhiteSpace(rawBase64))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.EncryptionKeyUnavailable,
                "Encryption key file for the requested tenant is empty.");
        }

        byte[] decoded;
        try
        {
            decoded = Convert.FromBase64String(rawBase64);
        }
        catch (FormatException)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.EncryptionKeyUnavailable,
                "Encryption key file does not contain valid Base64.");
        }

        if (decoded.Length != RequiredKeyBytes)
        {
            Array.Clear(decoded);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.EncryptionKeyUnavailable,
                "Encryption key must decode to exactly 32 bytes (256 bits).");
        }

        if (!string.Equals(Convert.ToBase64String(decoded), rawBase64, StringComparison.Ordinal))
        {
            Array.Clear(decoded);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.EncryptionKeyUnavailable,
                "Encryption key must be stored in canonical Base64 format.");
        }

        return new TenantKeyMaterial(keyVersion, decoded);
    }
}
