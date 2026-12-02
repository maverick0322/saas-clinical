using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Clinical.Application.Common;
using Clinical.Infrastructure.Multitenancy;
using Microsoft.Extensions.Options;
using Xunit;

namespace Clinical.UnitTests;

public sealed class TenantConnectionResolverTests
{
    private static readonly Guid TenantA = Guid.Parse("10000000-0000-7000-8000-000000000001");
    private static readonly Guid TenantB = Guid.Parse("20000000-0000-7000-8000-000000000002");

    [Fact]
    public void ResolveConnectionString_ValidStrictDsn_UpgradesToVerifyFullAndReturnsSanitizedConnectionString()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"clinical-conn-tests-{Guid.NewGuid():N}");
        var secretsDir = Path.Combine(tempRoot, "connections");
        var trustDir = Path.Combine(tempRoot, "trust");
        Directory.CreateDirectory(secretsDir);
        Directory.CreateDirectory(trustDir);

        try
        {
            WriteSyntheticCaPem(Path.Combine(trustDir, "ca.crt"), "CN=clinical-unit-test-ca");
            var deterministicHost = $"pg-{TenantA:N}-rw.saas-tenant-databases.svc";
            var rawDsn = $"Host={deterministicHost};Port=5432;Database=clinical;Username=clinical_owner;Password=SynthSecretValue_01;SslMode=Require";
            File.WriteAllText(Path.Combine(secretsDir, $"{TenantA:D}.connection"), rawDsn);

            var resolver = new FileSystemTenantConnectionResolver(
                Options.Create(new TenantDatabasesOptions
                {
                    SecretsDirectory = secretsDir,
                    TrustDirectory = trustDir
                }));

            var resolved = resolver.ResolveConnectionString(TenantA);
            Assert.Contains("Database=clinical", resolved, StringComparison.Ordinal);
            Assert.Contains("Username=clinical_owner", resolved, StringComparison.Ordinal);
            Assert.Contains("SSL Mode=VerifyFull", resolved, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Root Certificate=", resolved, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Theory]
    [InlineData("Host=localhost;Database=identity;Username=clinical_owner;Password=secret;SslMode=Require")]
    [InlineData("Host=localhost;Database=clinical;Username=identity_owner;Password=secret;SslMode=Require")]
    [InlineData("Host=localhost;Database=clinical;Username=clinical_owner;Password=secret;SslMode=Disable")]
    [InlineData("Host=localhost;Database=clinical;Username=clinical_owner;Password=secret;SslMode=Prefer")]
    [InlineData("Host=localhost;Database=clinical;Username=clinical_owner;Password=secret;SslMode=Allow")]
    [InlineData("Host=localhost;Database=clinical;Username=clinical_owner;Password=secret;SslMode=VerifyFull;TrustServerCertificate=true")]
    [InlineData("Host=localhost;Database=clinical;Username=clinical_owner;SslMode=Require")]
    [InlineData("Database=clinical;Username=clinical_owner;Password=secret;SslMode=Require")]
    [InlineData("not a valid connection string")]
    public void ValidateAndNormalizeConnectionString_InvalidOrInsecureDsn_FailsClosedWithoutLeakingSecret(string dsn)
    {
        var ex = Assert.Throws<ClinicalApplicationException>(() =>
            FileSystemTenantConnectionResolver.ValidateAndNormalizeConnectionString(dsn));

        Assert.Equal(ClinicalErrorCode.TenantConnectionUnavailable, ex.ErrorCode);
        Assert.DoesNotContain("secret", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Password=", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ResolveConnectionString_EmptyGuidMissingFileOrMissingDir_FailsClosedWithoutFallback()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"clinical-conn-missing-{Guid.NewGuid():N}");
        var secretsDir = Path.Combine(tempRoot, "connections");
        var trustDir = Path.Combine(tempRoot, "trust");
        Directory.CreateDirectory(secretsDir);
        Directory.CreateDirectory(trustDir);

        try
        {
            WriteSyntheticCaPem(Path.Combine(trustDir, "ca.crt"), "CN=clinical-unit-missing-ca");
            File.WriteAllText(
                Path.Combine(secretsDir, $"{TenantA:D}.connection"),
                $"Host=pg-{TenantA:N}-rw.saas-tenant-databases.svc;Port=5432;Database=clinical;Username=clinical_owner;Password=SynthSecret;SslMode=Require");

            var resolver = new FileSystemTenantConnectionResolver(
                Options.Create(new TenantDatabasesOptions
                {
                    SecretsDirectory = secretsDir,
                    TrustDirectory = trustDir
                }));

            Assert.Throws<ClinicalApplicationException>(() => resolver.ResolveConnectionString(Guid.Empty));
            Assert.Throws<ClinicalApplicationException>(() => resolver.ResolveConnectionString(TenantB));

            var missingDirResolver = new FileSystemTenantConnectionResolver(
                Options.Create(new TenantDatabasesOptions
                {
                    SecretsDirectory = Path.Combine(tempRoot, "nonexistent"),
                    TrustDirectory = trustDir
                }));
            Assert.Throws<ClinicalApplicationException>(() => missingDirResolver.ResolveConnectionString(TenantA));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    internal static void WriteSyntheticCaPem(string path, string subject)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        var now = DateTimeOffset.UtcNow;
        using var cert = req.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(5));
        File.WriteAllText(path, cert.ExportCertificatePem());
    }
}
