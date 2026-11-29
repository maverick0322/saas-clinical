using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Clinical.Infrastructure.Security;

/// <summary>
/// Computes and compares canonical SHA-256 fingerprints over raw 32-byte tenant AES keys.
/// </summary>
internal static class ClinicalEncryptionKeyFingerprint
{
    public const int FingerprintByteLength = 32;
    private static readonly byte[] DomainSeparator =
        Encoding.UTF8.GetBytes("saas-vital/clinical/key-fingerprint/v1");

    public static byte[] Compute(Guid tenantId, uint keyVersion, ReadOnlySpan<byte> rawAesKey)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("TenantId cannot be empty.", nameof(tenantId));
        }

        if (keyVersion < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(keyVersion), "Key version must be at least 1.");
        }

        if (rawAesKey.Length != FileSystemTenantKeyResolver.RequiredKeyBytes)
        {
            throw new ArgumentException(
                $"AES key must be exactly {FileSystemTenantKeyResolver.RequiredKeyBytes} bytes.",
                nameof(rawAesKey));
        }

        const int uuidByteLength = 16;
        var inputLength = DomainSeparator.Length + 1 + uuidByteLength + sizeof(uint) + rawAesKey.Length;
        var buffer = new byte[inputLength];

        try
        {
            var offset = 0;
            DomainSeparator.CopyTo(buffer.AsSpan(offset));
            offset += DomainSeparator.Length;

            buffer[offset++] = 0x00;

            if (!tenantId.TryWriteBytes(buffer.AsSpan(offset, uuidByteLength), bigEndian: true, out _))
            {
                throw new InvalidOperationException("Failed to serialize TenantId in network byte order.");
            }

            offset += uuidByteLength;

            BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(offset, sizeof(uint)), keyVersion);
            offset += sizeof(uint);

            rawAesKey.CopyTo(buffer.AsSpan(offset));

            return SHA256.HashData(buffer);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buffer);
        }
    }

    public static bool AreEqual(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right) =>
        left.Length == FingerprintByteLength
        && right.Length == FingerprintByteLength
        && CryptographicOperations.FixedTimeEquals(left, right);

    public static string ToLowerHex(ReadOnlySpan<byte> fingerprint) =>
        Convert.ToHexStringLower(fingerprint);
}
