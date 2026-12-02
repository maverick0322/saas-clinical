using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Clinical.Application.Common;

namespace Clinical.Infrastructure.Security;

/// <summary>
/// AES-256-GCM authenticated field encryptor using a versioned binary envelope and canonical AAD binding
/// tenant, record type, row identifier, and stable field identifier.
/// </summary>
internal sealed class AesGcmFieldEncryptor
{
    public const byte CurrentFormatVersion = 0x01;
    public const int KeyVersionSize = 4;
    public const int NonceSize = 12;
    public const int TagSize = 16;
    public const int HeaderSize = 1 + KeyVersionSize + NonceSize + TagSize;
    public const int MaxEnvelopeBytes = 65_536;

    public byte[] Encrypt(
        TenantKeyMaterial key,
        Guid tenantId,
        string recordType,
        Guid rowId,
        string fieldName,
        ReadOnlySpan<byte> plaintext)
    {
        ArgumentNullException.ThrowIfNull(key);
        ValidateAadInputs(tenantId, recordType, rowId, fieldName);

        if (plaintext.Length > MaxEnvelopeBytes - HeaderSize)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.ValidationFailed,
                "Plaintext exceeds maximum supported encrypted field size.");
        }

        var envelope = new byte[HeaderSize + plaintext.Length];
        envelope[0] = CurrentFormatVersion;
        BinaryPrimitives.WriteUInt32BigEndian(envelope.AsSpan(1, KeyVersionSize), key.KeyVersion);

        var nonceSpan = envelope.AsSpan(1 + KeyVersionSize, NonceSize);
        RandomNumberGenerator.Fill(nonceSpan);

        var tagSpan = envelope.AsSpan(1 + KeyVersionSize + NonceSize, TagSize);
        var ciphertextSpan = envelope.AsSpan(HeaderSize);
        var aad = BuildAad(CurrentFormatVersion, key.KeyVersion, tenantId, recordType, rowId, fieldName);

        using var aes = new AesGcm(key.KeyBytes, TagSize);
        aes.Encrypt(nonceSpan, plaintext, ciphertextSpan, tagSpan, aad);

        return envelope;
    }

    public (byte FormatVersion, uint KeyVersion) ReadHeader(ReadOnlySpan<byte> envelope)
    {
        if (envelope.Length < HeaderSize || envelope.Length > MaxEnvelopeBytes)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.CryptographicIntegrityFailure,
                "Encrypted field envelope size is invalid.");
        }

        var formatVersion = envelope[0];
        if (formatVersion != CurrentFormatVersion)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.CryptographicIntegrityFailure,
                $"Encrypted field format version '{formatVersion}' is not supported.");
        }

        var keyVersion = BinaryPrimitives.ReadUInt32BigEndian(envelope.Slice(1, KeyVersionSize));
        if (keyVersion < 1)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.CryptographicIntegrityFailure,
                "Encrypted field key version is invalid.");
        }

        return (formatVersion, keyVersion);
    }

    public byte[] Decrypt(
        TenantKeyMaterial key,
        Guid tenantId,
        string recordType,
        Guid rowId,
        string fieldName,
        ReadOnlySpan<byte> envelope)
    {
        ArgumentNullException.ThrowIfNull(key);
        ValidateAadInputs(tenantId, recordType, rowId, fieldName);

        var (formatVersion, keyVersion) = ReadHeader(envelope);
        if (keyVersion != key.KeyVersion)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.CryptographicIntegrityFailure,
                "Key version mismatch when decrypting clinical field.");
        }

        var nonceSpan = envelope.Slice(1 + KeyVersionSize, NonceSize);
        var tagSpan = envelope.Slice(1 + KeyVersionSize + NonceSize, TagSize);
        var ciphertextSpan = envelope.Slice(HeaderSize);
        var plaintext = new byte[ciphertextSpan.Length];
        var aad = BuildAad(formatVersion, keyVersion, tenantId, recordType, rowId, fieldName);

        try
        {
            using var aes = new AesGcm(key.KeyBytes, TagSize);
            aes.Decrypt(nonceSpan, ciphertextSpan, tagSpan, plaintext, aad);
            return plaintext;
        }
        catch (CryptographicException)
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.CryptographicIntegrityFailure,
                "Encrypted clinical field failed authentication tag verification.");
        }
    }

    public static byte[] BuildAad(
        byte formatVersion,
        uint keyVersion,
        Guid tenantId,
        string recordType,
        Guid rowId,
        string fieldName)
    {
        var aadText = string.Create(
            CultureInfo.InvariantCulture,
            $"saas-vital/clinical|v{formatVersion}|k{keyVersion}|{tenantId:D}|{recordType}|{rowId:D}|{fieldName}");

        return Encoding.UTF8.GetBytes(aadText);
    }

    private static void ValidateAadInputs(Guid tenantId, string recordType, Guid rowId, string fieldName)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ClinicalApplicationException(ClinicalErrorCode.ValidationFailed, "TenantId cannot be empty for encryption AAD.");
        }

        if (rowId == Guid.Empty)
        {
            throw new ClinicalApplicationException(ClinicalErrorCode.ValidationFailed, "RowId cannot be empty for encryption AAD.");
        }

        if (string.IsNullOrWhiteSpace(recordType) || string.IsNullOrWhiteSpace(fieldName))
        {
            throw new ClinicalApplicationException(ClinicalErrorCode.ValidationFailed, "RecordType and FieldName are required for encryption AAD.");
        }
    }
}
