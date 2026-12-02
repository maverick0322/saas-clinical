using System.Security.Cryptography;

namespace Clinical.Infrastructure.Security;

/// <summary>
/// Holds a single 256-bit tenant encryption key in memory for the scope of an operation and zeroes it on disposal.
/// </summary>
internal sealed class TenantKeyMaterial : IDisposable
{
    private readonly byte[] _keyBytes;
    private bool _disposed;

    public TenantKeyMaterial(uint keyVersion, byte[] keyBytes)
    {
        if (keyVersion < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(keyVersion), "Key version must be positive.");
        }

        ArgumentNullException.ThrowIfNull(keyBytes);
        if (keyBytes.Length != 32)
        {
            throw new ArgumentException("AES-256 key material must be exactly 32 bytes.", nameof(keyBytes));
        }

        KeyVersion = keyVersion;
        _keyBytes = keyBytes;
    }

    public uint KeyVersion { get; }

    public ReadOnlySpan<byte> KeyBytes
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _keyBytes;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        CryptographicOperations.ZeroMemory(_keyBytes);
        _disposed = true;
    }
}
