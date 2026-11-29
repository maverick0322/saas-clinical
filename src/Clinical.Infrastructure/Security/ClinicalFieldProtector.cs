using System.Diagnostics.CodeAnalysis;
using Clinical.Infrastructure.Persistence;

namespace Clinical.Infrastructure.Security;

/// <summary>
/// Encrypts and decrypts individual patient and clinical history columns using AAD-bound AES-256-GCM.
/// </summary>
internal sealed class ClinicalFieldProtector(AesGcmFieldEncryptor encryptor)
{
    public byte[] EncryptRequired<T>(
        TenantKeyMaterial writeKey,
        Guid tenantId,
        string recordType,
        Guid rowId,
        string fieldName,
        T value,
        Func<T, byte[]> serializer)
    {
        var plaintext = serializer(value);
        try
        {
            return encryptor.Encrypt(writeKey, tenantId, recordType, rowId, fieldName, plaintext);
        }
        finally
        {
            Array.Clear(plaintext);
        }
    }

    [return: NotNullIfNotNull(nameof(value))]
    public byte[]? EncryptOptional<T>(
        TenantKeyMaterial writeKey,
        Guid tenantId,
        string recordType,
        Guid rowId,
        string fieldName,
        T? value,
        Func<T, byte[]> serializer) where T : class =>
        value is null ? null : EncryptRequired(writeKey, tenantId, recordType, rowId, fieldName, value, serializer);

    public byte[]? EncryptOptionalValue<T>(
        TenantKeyMaterial writeKey,
        Guid tenantId,
        string recordType,
        Guid rowId,
        string fieldName,
        T? value,
        Func<T, byte[]> serializer) where T : struct =>
        value.HasValue ? EncryptRequired(writeKey, tenantId, recordType, rowId, fieldName, value.Value, serializer) : null;

    public byte[] EncryptIfChanged<T>(
        TenantKeyMaterial writeKey,
        Guid tenantId,
        string recordType,
        Guid rowId,
        string fieldName,
        T previous,
        T current,
        byte[] existingCipher,
        Func<T, byte[]> serializer,
        IEqualityComparer<T>? comparer = null)
    {
        var eq = comparer ?? EqualityComparer<T>.Default;
        if (eq.Equals(previous, current))
        {
            return existingCipher;
        }

        return EncryptRequired(writeKey, tenantId, recordType, rowId, fieldName, current, serializer);
    }

    public byte[]? EncryptOptionalIfChanged<T>(
        TenantKeyMaterial writeKey,
        Guid tenantId,
        string recordType,
        Guid rowId,
        string fieldName,
        T? previous,
        T? current,
        byte[]? existingCipher,
        Func<T, byte[]> serializer,
        IEqualityComparer<T>? comparer = null) where T : class
    {
        var eq = comparer ?? EqualityComparer<T>.Default;
        if (eq.Equals(previous, current))
        {
            return existingCipher;
        }

        return EncryptOptional(writeKey, tenantId, recordType, rowId, fieldName, current, serializer);
    }

    public byte[]? EncryptOptionalValueIfChanged<T>(
        TenantKeyMaterial writeKey,
        Guid tenantId,
        string recordType,
        Guid rowId,
        string fieldName,
        T? previous,
        T? current,
        byte[]? existingCipher,
        Func<T, byte[]> serializer) where T : struct
    {
        if (Nullable.Equals(previous, current))
        {
            return existingCipher;
        }

        return EncryptOptionalValue(writeKey, tenantId, recordType, rowId, fieldName, current, serializer);
    }

    public T DecryptRequired<T>(
        Guid tenantId,
        TenantKeyScope keyScope,
        string recordType,
        Guid rowId,
        string fieldName,
        byte[] cipher,
        Func<byte[], T> deserializer)
    {
        var (_, keyVersion) = encryptor.ReadHeader(cipher);
        var key = keyScope.GetKey(keyVersion);
        var plaintext = encryptor.Decrypt(key, tenantId, recordType, rowId, fieldName, cipher);
        try
        {
            return deserializer(plaintext);
        }
        finally
        {
            Array.Clear(plaintext);
        }
    }

    public T? DecryptOptional<T>(
        Guid tenantId,
        TenantKeyScope keyScope,
        string recordType,
        Guid rowId,
        string fieldName,
        byte[]? cipher,
        Func<byte[], T> deserializer) where T : class =>
        cipher is null ? null : DecryptRequired(tenantId, keyScope, recordType, rowId, fieldName, cipher, deserializer);

    public T? DecryptOptionalValue<T>(
        Guid tenantId,
        TenantKeyScope keyScope,
        string recordType,
        Guid rowId,
        string fieldName,
        byte[]? cipher,
        Func<byte[], T> deserializer) where T : struct =>
        cipher is null ? null : DecryptRequired(tenantId, keyScope, recordType, rowId, fieldName, cipher, deserializer);
}
