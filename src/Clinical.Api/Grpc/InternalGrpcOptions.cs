using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Grpc.Core;

namespace Clinical.Api.Grpc;

public sealed class InternalGrpcOptions
{
    public const string SectionName = "InternalGrpc";
    public const int DefaultPort = 8093;
    public const int DefaultHttpPort = 8080;
    public const int MinimumInternalKeyBytes = 32;
    public const string ServiceKeyHeaderName = "x-internal-service-key";

    public bool Enabled { get; set; }

    public int Port { get; set; } = DefaultPort;

    public string BindAddress { get; set; } = IPAddress.Any.ToString();

    public string ServerCertificatePath { get; set; } = string.Empty;

    public string ServerPrivateKeyPath { get; set; } = string.Empty;

    public string InternalServiceKey { get; set; } = string.Empty;

    public string InternalServiceKeyFilePath { get; set; } = string.Empty;

    public LoadedInternalGrpcMaterial ValidateAndLoadMaterial()
    {
        if (Port is < 1 or > 65535 || Port == DefaultHttpPort)
        {
            throw new InvalidOperationException(
                $"InternalGrpc:Port must be a valid port distinct from HTTP port {DefaultHttpPort}.");
        }

        if (!IPAddress.TryParse(BindAddress, out var bindIp))
        {
            throw new InvalidOperationException("InternalGrpc:BindAddress must be a valid IP address.");
        }

        var certPath = ValidateRequiredFilePath(ServerCertificatePath, "InternalGrpc:ServerCertificatePath");
        var keyPath = ValidateRequiredFilePath(ServerPrivateKeyPath, "InternalGrpc:ServerPrivateKeyPath");
        var certificate = LoadTlsCertificate(certPath, keyPath);

        var keyBytes = LoadAndValidateInternalServiceKey();
        return new LoadedInternalGrpcMaterial(bindIp, Port, certificate, keyBytes);
    }

    private static string ValidateRequiredFilePath(string? rawPath, string settingName)
    {
        if (string.IsNullOrWhiteSpace(rawPath) || rawPath.Contains("..", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"{settingName} must be a valid file path without parent directory traversal.");
        }

        var fullPath = Path.GetFullPath(rawPath.Trim());
        if (!File.Exists(fullPath))
        {
            throw new InvalidOperationException($"{settingName} file does not exist.");
        }

        return fullPath;
    }

    private static X509Certificate2 LoadTlsCertificate(string certPath, string keyPath)
    {
        using var pemCert = X509Certificate2.CreateFromPemFile(certPath, keyPath);
        if (!pemCert.HasPrivateKey)
        {
            throw new InvalidOperationException("InternalGrpc TLS certificate must include a private key.");
        }

        // Export/reload via PKCS#12 so Kestrel HTTP/2 TLS works consistently across Windows and Linux.
        var pkcs12Bytes = pemCert.Export(X509ContentType.Pkcs12);
        try
        {
            return X509CertificateLoader.LoadPkcs12(pkcs12Bytes, ReadOnlySpan<char>.Empty);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pkcs12Bytes);
        }
    }

    private byte[] LoadAndValidateInternalServiceKey()
    {
        string rawKey;
        if (!string.IsNullOrWhiteSpace(InternalServiceKeyFilePath))
        {
            var fullKeyPath = ValidateRequiredFilePath(InternalServiceKeyFilePath, "InternalGrpc:InternalServiceKeyFilePath");
            rawKey = File.ReadAllText(fullKeyPath).Trim();
        }
        else
        {
            rawKey = InternalServiceKey?.Trim() ?? string.Empty;
        }

        var keyBytes = Encoding.UTF8.GetBytes(rawKey);
        if (keyBytes.Length < MinimumInternalKeyBytes)
        {
            CryptographicOperations.ZeroMemory(keyBytes);
            throw new InvalidOperationException(
                $"InternalGrpc internal service key must be at least {MinimumInternalKeyBytes} bytes (256 bits) when enabled.");
        }

        return keyBytes;
    }
}

public sealed class LoadedInternalGrpcMaterial(
    IPAddress bindAddress,
    int port,
    X509Certificate2 serverCertificate,
    byte[] internalServiceKeyBytes) : IDisposable
{
    public IPAddress BindAddress { get; } = bindAddress;
    public int Port { get; } = port;
    public X509Certificate2 ServerCertificate { get; } = serverCertificate;
    public byte[] InternalServiceKeyBytes { get; } = internalServiceKeyBytes;

    public void Dispose()
    {
        ServerCertificate.Dispose();
        CryptographicOperations.ZeroMemory(InternalServiceKeyBytes);
    }
}

internal sealed class InternalServiceKeyAuthenticator : IDisposable
{
    private readonly byte[] _expectedKeyDigest;

    public InternalServiceKeyAuthenticator(byte[] expectedKeyBytes)
    {
        ArgumentNullException.ThrowIfNull(expectedKeyBytes);
        if (expectedKeyBytes.Length < InternalGrpcOptions.MinimumInternalKeyBytes)
        {
            throw new ArgumentException("Internal service key must be at least 32 bytes.", nameof(expectedKeyBytes));
        }

        _expectedKeyDigest = SHA256.HashData(expectedKeyBytes);
    }

    public void EnsureAuthenticated(Metadata? headers)
    {
        if (headers is null)
        {
            throw new RpcException(new Status(
                StatusCode.Unauthenticated,
                "[CLINICAL_UNAUTHENTICATED] Internal service authentication header is required."));
        }

        Metadata.Entry? matched = null;
        foreach (var entry in headers)
        {
            if (!string.Equals(entry.Key, InternalGrpcOptions.ServiceKeyHeaderName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (matched is not null)
            {
                throw new RpcException(new Status(
                    StatusCode.Unauthenticated,
                    "[CLINICAL_UNAUTHENTICATED] Duplicate internal service authentication headers are rejected."));
            }

            matched = entry;
        }

        if (matched is null || matched.IsBinary || string.IsNullOrWhiteSpace(matched.Value))
        {
            throw new RpcException(new Status(
                StatusCode.Unauthenticated,
                "[CLINICAL_UNAUTHENTICATED] Internal service authentication header is missing or empty."));
        }

        var presentedBytes = Encoding.UTF8.GetBytes(matched.Value);
        var presentedDigest = SHA256.HashData(presentedBytes);
        CryptographicOperations.ZeroMemory(presentedBytes);

        var equal = CryptographicOperations.FixedTimeEquals(presentedDigest, _expectedKeyDigest);
        CryptographicOperations.ZeroMemory(presentedDigest);

        if (!equal)
        {
            throw new RpcException(new Status(
                StatusCode.Unauthenticated,
                "[CLINICAL_UNAUTHENTICATED] Invalid internal service authentication credentials."));
        }
    }

    public void Dispose() => CryptographicOperations.ZeroMemory(_expectedKeyDigest);
}
