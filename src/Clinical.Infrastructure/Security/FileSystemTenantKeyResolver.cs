using Clinical.Application.Common;
using Microsoft.Extensions.Logging;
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
    IOptions<TenantEncryptionOptions> options,
    ILogger<FileSystemTenantKeyResolver>? logger = null) : ITenantKeyResolver
{
    public const uint CurrentWriteKeyVersion = 1;
    public const int RequiredKeyBytes = 32;

    public TenantKeyMaterial ResolveKey(Guid tenantId, uint keyVersion)
    {
        if (keyVersion < 1)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.EncryptionKeyUnavailable,
                "Encryption key version is invalid.",
                "CLINICAL_KEY_INVALID");
        }

        var rawBase64 = TenantSecretFileReader.ReadRequiredSecret(
            tenantId,
            options.Value.KeysDirectory,
            $"{tenantId:D}.v{keyVersion}.key",
            ClinicalErrorCode.EncryptionKeyUnavailable,
            "Tenant encryption key",
            logger,
            notFoundStableCode: "CLINICAL_KEY_FILE_NOT_PROJECTED",
            invalidStableCode: "CLINICAL_KEY_INVALID");

        return DecodeAndValidateKey(rawBase64, tenantId, keyVersion);
    }

    private TenantKeyMaterial DecodeAndValidateKey(string rawBase64, Guid tenantId, uint keyVersion)
    {
        byte[] decoded;
        try
        {
            decoded = Convert.FromBase64String(rawBase64);
        }
        catch (FormatException)
        {
            logger?.LogError(
                "Tenant encryption key is not valid Base64 for TenantId={TenantId} (KeyVersion={KeyVersion}, ErrorCode={ErrorCode}).",
                tenantId,
                keyVersion,
                ClinicalErrorCode.EncryptionKeyUnavailable);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.EncryptionKeyUnavailable,
                "Encryption key file does not contain valid Base64.",
                "CLINICAL_KEY_INVALID");
        }

        if (decoded.Length != RequiredKeyBytes)
        {
            Array.Clear(decoded);
            logger?.LogError(
                "Tenant encryption key has invalid byte length for TenantId={TenantId} (KeyVersion={KeyVersion}, ErrorCode={ErrorCode}).",
                tenantId,
                keyVersion,
                ClinicalErrorCode.EncryptionKeyUnavailable);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.EncryptionKeyUnavailable,
                "Encryption key must decode to exactly 32 bytes (256 bits).",
                "CLINICAL_KEY_INVALID");
        }

        if (!string.Equals(Convert.ToBase64String(decoded), rawBase64, StringComparison.Ordinal))
        {
            Array.Clear(decoded);
            logger?.LogError(
                "Tenant encryption key is not canonical Base64 for TenantId={TenantId} (KeyVersion={KeyVersion}, ErrorCode={ErrorCode}).",
                tenantId,
                keyVersion,
                ClinicalErrorCode.EncryptionKeyUnavailable);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.EncryptionKeyUnavailable,
                "Encryption key must be stored in canonical Base64 format.",
                "CLINICAL_KEY_INVALID");
        }

        return new TenantKeyMaterial(keyVersion, decoded);
    }
}
