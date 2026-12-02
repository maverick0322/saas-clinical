using System.Buffers.Text;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Grpc.Net.Client;
using Microsoft.Extensions.Logging;

namespace Clinical.Infrastructure.Integrations;

internal static class GrpcTlsClientChannelFactory
{
    private const string ServerAuthenticationOid = "1.3.6.1.5.5.7.3.1";
    private const int CanonicalPlatformKeyChars = 43;
    private const int CanonicalPlatformKeyBytes = 32;

    public static (GrpcChannel Channel, X509Certificate2Collection CustomRoots) CreateChannel(
        string grpcAddress,
        string serverCaCertificatePath,
        TimeProvider timeProvider,
        string serviceLabel,
        ILogger logger)
    {
        if (!Uri.TryCreate(grpcAddress, UriKind.Absolute, out var address) ||
            !string.Equals(address.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            logger.LogError("{ServiceLabel} gRPC address must be an absolute https:// URI.", serviceLabel);
            throw new InvalidOperationException($"{serviceLabel}:GrpcAddress must be an absolute https:// URI (h2c is prohibited).");
        }

        var fullCaPath = ValidateRequiredFilePath(serverCaCertificatePath, $"{serviceLabel}:ServerCaCertificatePath", logger);
        var customRoots = LoadCaCertificates(fullCaPath, serviceLabel, logger);
        var expectedHost = address.IdnHost;

        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            EnableMultipleHttp2Connections = false,
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, certificate, chain, errors) =>
                    ValidateServerCertificate(certificate, chain, errors, customRoots, expectedHost, timeProvider.GetUtcNow())
            }
        };

        var channel = GrpcChannel.ForAddress(address, new GrpcChannelOptions
        {
            HttpHandler = handler,
            DisposeHttpClient = true
        });
        return (channel, customRoots);
    }

    public static string LoadPlatformCanonicalServiceKey(string filePath, ILogger logger)
    {
        var fullPath = ValidateRequiredFilePath(filePath, "Platform:InternalServiceKeyFilePath", logger);
        var key = ReadTrimmedSecretFile(fullPath, "Platform:InternalServiceKeyFilePath", logger);

        if (key.Length != CanonicalPlatformKeyChars || !Base64Url.IsValid(key))
        {
            logger.LogError("Platform internal service key file does not match canonical 43-character Base64URL format.");
            throw new InvalidOperationException("Platform:InternalServiceKeyFilePath must contain a canonical 43-character Base64URL secret (32 random bytes, no padding).");
        }

        Span<byte> decoded = stackalloc byte[CanonicalPlatformKeyBytes];
        if (!Base64Url.TryDecodeFromChars(key, decoded, out var bytesWritten) || bytesWritten != CanonicalPlatformKeyBytes)
        {
            logger.LogError("Platform internal service key file failed 32-byte Base64URL decode validation.");
            throw new InvalidOperationException("Platform:InternalServiceKeyFilePath must decode to exactly 32 bytes.");
        }

        CryptographicOperations.ZeroMemory(decoded);
        return key;
    }

    public static string LoadUtf8ServiceKey(string filePath, int minBytes, string settingName, ILogger logger)
    {
        var fullPath = ValidateRequiredFilePath(filePath, settingName, logger);
        var key = ReadTrimmedSecretFile(fullPath, settingName, logger);
        var byteCount = Encoding.UTF8.GetByteCount(key);
        if (byteCount < minBytes)
        {
            logger.LogError("{SettingName} has insufficient length ({ByteCount} bytes).", settingName, byteCount);
            throw new InvalidOperationException($"{settingName} must be at least {minBytes} UTF-8 bytes.");
        }

        return key;
    }

    internal static bool ValidateServerCertificate(
        X509Certificate? certificate,
        X509Chain? chain,
        SslPolicyErrors policyErrors,
        X509Certificate2Collection customRoots,
        string expectedHost,
        DateTimeOffset utcNow)
    {
        if (certificate is null || string.IsNullOrWhiteSpace(expectedHost))
        {
            return false;
        }

        if ((policyErrors & SslPolicyErrors.RemoteCertificateNotAvailable) != 0)
        {
            return false;
        }

        X509Certificate2? ownedCert = null;
        try
        {
            var cert2 = certificate as X509Certificate2;
            if (cert2 is null)
            {
                ownedCert = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
                cert2 = ownedCert;
            }

            if (utcNow < cert2.NotBefore.ToUniversalTime() || utcNow > cert2.NotAfter.ToUniversalTime())
            {
                return false;
            }

            if (!cert2.MatchesHostname(expectedHost, allowWildcards: true, allowCommonName: false))
            {
                return false;
            }

            using var customChain = new X509Chain();
            customChain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            customChain.ChainPolicy.CustomTrustStore.AddRange(customRoots);
            customChain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            customChain.ChainPolicy.VerificationFlags = X509VerificationFlags.NoFlag;
            customChain.ChainPolicy.VerificationTime = utcNow.UtcDateTime;
            customChain.ChainPolicy.ApplicationPolicy.Add(new Oid(ServerAuthenticationOid));

            if (chain is not null)
            {
                foreach (var element in chain.ChainElements)
                {
                    customChain.ChainPolicy.ExtraStore.Add(element.Certificate);
                }
            }

            return customChain.Build(cert2);
        }
        finally
        {
            ownedCert?.Dispose();
        }
    }

    private static string ValidateRequiredFilePath(string? rawPath, string settingName, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(rawPath) || rawPath.Contains("..", StringComparison.Ordinal))
        {
            logger.LogError("{SettingName} is missing or contains invalid traversal segments.", settingName);
            throw new InvalidOperationException($"{settingName} must be a valid file path without '..'.");
        }

        var fullPath = Path.GetFullPath(rawPath.Trim());
        if (!File.Exists(fullPath))
        {
            logger.LogError("{SettingName} file does not exist.", settingName);
            throw new InvalidOperationException($"{settingName} file does not exist.");
        }

        return fullPath;
    }

    private static string ReadTrimmedSecretFile(string fullPath, string settingName, ILogger logger)
    {
        try
        {
            var content = File.ReadAllText(fullPath).Trim();
            if (string.IsNullOrWhiteSpace(content))
            {
                logger.LogError("{SettingName} file is empty.", settingName);
                throw new InvalidOperationException($"{settingName} file cannot be empty.");
            }

            return content;
        }
        catch (IOException ex)
        {
            logger.LogError("I/O error reading {SettingName} ({ExceptionType}).", settingName, ex.GetType().Name);
            throw new InvalidOperationException($"I/O error reading {settingName}.", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            logger.LogError("Access denied reading {SettingName} ({ExceptionType}).", settingName, ex.GetType().Name);
            throw new InvalidOperationException($"Access denied reading {settingName}.", ex);
        }
    }

    private static X509Certificate2Collection LoadCaCertificates(string fullPath, string serviceLabel, ILogger logger)
    {
        var certificates = new X509Certificate2Collection();
        try
        {
            certificates.ImportFromPemFile(fullPath);
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
        {
            logger.LogError("Failed to load {ServiceLabel} CA certificate ({ExceptionType}).", serviceLabel, ex.GetType().Name);
            throw new InvalidOperationException($"Failed to load {serviceLabel}:ServerCaCertificatePath.", ex);
        }

        if (certificates.Count == 0)
        {
            logger.LogError("{ServiceLabel} CA certificate file contains no certificates.", serviceLabel);
            throw new InvalidOperationException($"{serviceLabel}:ServerCaCertificatePath contains no valid certificates.");
        }

        return certificates;
    }

    public static void DisposeCertificateCollection(X509Certificate2Collection? collection)
    {
        if (collection is null)
        {
            return;
        }

        foreach (var cert in collection)
        {
            cert.Dispose();
        }

        collection.Clear();
    }
}
