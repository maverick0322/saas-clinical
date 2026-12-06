using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Grpc.Core;

namespace Clinical.Api.Grpc;

public static class InternalGrpcConsumerNames
{
    public const string Platform = "Platform";
    public const string Agenda = "Agenda";
    public const string Billing = "Billing";
    public const string Documents = "Documents";
    public const string Prescription = "Prescription";

    public static readonly IReadOnlyList<string> All = [Platform, Agenda, Billing, Documents, Prescription];
}

public sealed class InternalGrpcConsumerOptions
{
    public string ServiceKeyFilePath { get; set; } = string.Empty;
}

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

    public Dictionary<string, InternalGrpcConsumerOptions> Consumers { get; set; } = new(StringComparer.OrdinalIgnoreCase);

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

        var consumerHashes = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        byte[]? platformKeyBytes = null;

        try
        {
            platformKeyBytes = LoadPlatformKeyBytes();
            if (platformKeyBytes is not null)
            {
                consumerHashes[InternalGrpcConsumerNames.Platform] = SHA256.HashData(platformKeyBytes);
            }

            foreach (var (rawName, consumerOpts) in Consumers)
            {
                var canonicalName = InternalGrpcConsumerNames.All
                    .FirstOrDefault(x => string.Equals(x, rawName, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException($"Unsupported InternalGrpc consumer '{rawName}'.");

                if (string.IsNullOrWhiteSpace(consumerOpts?.ServiceKeyFilePath))
                {
                    continue;
                }

                if (string.Equals(canonicalName, InternalGrpcConsumerNames.Platform, StringComparison.Ordinal) &&
                    platformKeyBytes is not null)
                {
                    continue;
                }

                var keyBytes = LoadAndValidateKeyFromFile(
                    consumerOpts.ServiceKeyFilePath,
                    $"InternalGrpc:Consumers:{canonicalName}:ServiceKeyFilePath");
                try
                {
                    var hash = SHA256.HashData(keyBytes);
                    EnsureNoDuplicateDigest(canonicalName, hash, consumerHashes);
                    consumerHashes[canonicalName] = hash;
                    if (string.Equals(canonicalName, InternalGrpcConsumerNames.Platform, StringComparison.Ordinal))
                    {
                        platformKeyBytes = keyBytes;
                        keyBytes = [];
                    }
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(keyBytes);
                }
            }

            if (consumerHashes.Count == 0)
            {
                throw new InvalidOperationException(
                    $"InternalGrpc internal service key must be at least {MinimumInternalKeyBytes} bytes (256 bits) when enabled.");
            }

            return new LoadedInternalGrpcMaterial(bindIp, Port, certificate, platformKeyBytes ?? [], consumerHashes);
        }
        catch
        {
            certificate.Dispose();
            if (platformKeyBytes is not null)
            {
                CryptographicOperations.ZeroMemory(platformKeyBytes);
            }
            foreach (var h in consumerHashes.Values)
            {
                CryptographicOperations.ZeroMemory(h);
            }
            throw;
        }
    }

    private byte[]? LoadPlatformKeyBytes()
    {
        if (Consumers.TryGetValue(InternalGrpcConsumerNames.Platform, out var platformConsumer) &&
            !string.IsNullOrWhiteSpace(platformConsumer?.ServiceKeyFilePath))
        {
            return LoadAndValidateKeyFromFile(
                platformConsumer.ServiceKeyFilePath,
                "InternalGrpc:Consumers:Platform:ServiceKeyFilePath");
        }

        if (!string.IsNullOrWhiteSpace(InternalServiceKeyFilePath))
        {
            return LoadAndValidateKeyFromFile(InternalServiceKeyFilePath, "InternalGrpc:InternalServiceKeyFilePath");
        }

        if (!string.IsNullOrWhiteSpace(InternalServiceKey))
        {
            var keyBytes = Encoding.UTF8.GetBytes(InternalServiceKey.Trim());
            if (keyBytes.Length < MinimumInternalKeyBytes)
            {
                CryptographicOperations.ZeroMemory(keyBytes);
                throw new InvalidOperationException(
                    $"InternalGrpc internal service key must be at least {MinimumInternalKeyBytes} bytes (256 bits) when enabled.");
            }

            return keyBytes;
        }

        return null;
    }

    private static byte[] LoadAndValidateKeyFromFile(string rawPath, string settingName)
    {
        var fullKeyPath = ValidateRequiredFilePath(rawPath, settingName);
        var rawKey = File.ReadAllText(fullKeyPath).Trim();
        var keyBytes = Encoding.UTF8.GetBytes(rawKey);
        if (keyBytes.Length < MinimumInternalKeyBytes)
        {
            CryptographicOperations.ZeroMemory(keyBytes);
            throw new InvalidOperationException(
                $"{settingName} must be at least {MinimumInternalKeyBytes} bytes (256 bits) when enabled.");
        }

        return keyBytes;
    }

    private static void EnsureNoDuplicateDigest(
        string consumerName,
        byte[] candidateHash,
        IReadOnlyDictionary<string, byte[]> existingHashes)
    {
        foreach (var (existingName, existingHash) in existingHashes)
        {
            if (CryptographicOperations.FixedTimeEquals(candidateHash, existingHash))
            {
                throw new InvalidOperationException(
                    $"InternalGrpc consumer '{consumerName}' cannot share the same service key as '{existingName}'.");
            }
        }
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
}

public sealed class LoadedInternalGrpcMaterial(
    IPAddress bindAddress,
    int port,
    X509Certificate2 serverCertificate,
    byte[] internalServiceKeyBytes,
    IReadOnlyDictionary<string, byte[]>? consumerKeyHashes = null) : IDisposable
{
    public IPAddress BindAddress { get; } = bindAddress;
    public int Port { get; } = port;
    public X509Certificate2 ServerCertificate { get; } = serverCertificate;
    public byte[] InternalServiceKeyBytes { get; } = internalServiceKeyBytes;
    public IReadOnlyDictionary<string, byte[]> ConsumerKeyHashes { get; } =
        consumerKeyHashes ?? (internalServiceKeyBytes.Length >= InternalGrpcOptions.MinimumInternalKeyBytes
            ? new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
            {
                [InternalGrpcConsumerNames.Platform] = SHA256.HashData(internalServiceKeyBytes)
            }
            : new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase));

    public void Dispose()
    {
        ServerCertificate.Dispose();
        CryptographicOperations.ZeroMemory(InternalServiceKeyBytes);
        foreach (var hash in ConsumerKeyHashes.Values)
        {
            CryptographicOperations.ZeroMemory(hash);
        }
    }
}

internal sealed class InternalServiceKeyAuthenticator : IDisposable
{
    private readonly Dictionary<string, byte[]> _consumerKeyDigests;

    public InternalServiceKeyAuthenticator(byte[] expectedKeyBytes)
    {
        ArgumentNullException.ThrowIfNull(expectedKeyBytes);
        if (expectedKeyBytes.Length < InternalGrpcOptions.MinimumInternalKeyBytes)
        {
            throw new ArgumentException("Internal service key must be at least 32 bytes.", nameof(expectedKeyBytes));
        }

        _consumerKeyDigests = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
        {
            [InternalGrpcConsumerNames.Platform] = SHA256.HashData(expectedKeyBytes)
        };
    }

    public InternalServiceKeyAuthenticator(LoadedInternalGrpcMaterial material)
    {
        ArgumentNullException.ThrowIfNull(material);
        _consumerKeyDigests = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, digest) in material.ConsumerKeyHashes)
        {
            _consumerKeyDigests[name] = digest.ToArray();
        }
    }

    public void EnsureAuthenticated(Metadata? headers) =>
        EnsureAuthenticatedConsumer(headers, InternalGrpcConsumerNames.Platform);

    public string EnsureAuthenticatedConsumer(Metadata? headers, params string[] allowedConsumers)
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

        string? matchedConsumer = null;
        foreach (var (consumerName, expectedDigest) in _consumerKeyDigests)
        {
            if (CryptographicOperations.FixedTimeEquals(presentedDigest, expectedDigest))
            {
                matchedConsumer = consumerName;
            }
        }

        CryptographicOperations.ZeroMemory(presentedDigest);

        if (matchedConsumer is null)
        {
            throw new RpcException(new Status(
                StatusCode.Unauthenticated,
                "[CLINICAL_UNAUTHENTICATED] Invalid internal service authentication credentials."));
        }

        if (!allowedConsumers.Contains(matchedConsumer, StringComparer.OrdinalIgnoreCase))
        {
            throw new RpcException(new Status(
                StatusCode.PermissionDenied,
                $"[CLINICAL_CONSUMER_FORBIDDEN] Consumer '{matchedConsumer}' is not authorized for this RPC."));
        }

        return matchedConsumer;
    }

    public void Dispose()
    {
        foreach (var digest in _consumerKeyDigests.Values)
        {
            CryptographicOperations.ZeroMemory(digest);
        }
    }
}
