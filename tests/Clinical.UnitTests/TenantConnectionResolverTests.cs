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
    public void ResolveConnectionString_ValidStrictDsn_ReturnsSanitizedConnectionString()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"clinical-conn-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var rawDsn = "Host=pg-tenant.saas-tenant-databases.svc;Port=5432;Database=clinical;Username=clinical_owner;Password=SynthSecretValue_01;SslMode=Require";
            File.WriteAllText(Path.Combine(tempDir, $"{TenantA:D}.connection"), rawDsn);

            var resolver = new FileSystemTenantConnectionResolver(
                Options.Create(new TenantDatabasesOptions { SecretsDirectory = tempDir }));

            var resolved = resolver.ResolveConnectionString(TenantA);
            Assert.Contains("Database=clinical", resolved, StringComparison.Ordinal);
            Assert.Contains("Username=clinical_owner", resolved, StringComparison.Ordinal);
            Assert.Contains("SSL Mode=Require", resolved, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Theory]
    [InlineData("Host=localhost;Database=identity;Username=clinical_owner;Password=secret;SslMode=Require")]
    [InlineData("Host=localhost;Database=clinical;Username=identity_owner;Password=secret;SslMode=Require")]
    [InlineData("Host=localhost;Database=clinical;Username=clinical_owner;Password=secret;SslMode=Disable")]
    [InlineData("Host=localhost;Database=clinical;Username=clinical_owner;Password=secret;SslMode=Prefer")]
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
        var tempDir = Path.Combine(Path.GetTempPath(), $"clinical-conn-missing-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(
                Path.Combine(tempDir, $"{TenantA:D}.connection"),
                "Host=localhost;Database=clinical;Username=clinical_owner;Password=SynthSecret;SslMode=Require");

            var resolver = new FileSystemTenantConnectionResolver(
                Options.Create(new TenantDatabasesOptions { SecretsDirectory = tempDir }));

            Assert.Throws<ClinicalApplicationException>(() => resolver.ResolveConnectionString(Guid.Empty));
            Assert.Throws<ClinicalApplicationException>(() => resolver.ResolveConnectionString(TenantB));

            var missingDirResolver = new FileSystemTenantConnectionResolver(
                Options.Create(new TenantDatabasesOptions { SecretsDirectory = Path.Combine(tempDir, "nonexistent") }));
            Assert.Throws<ClinicalApplicationException>(() => missingDirResolver.ResolveConnectionString(TenantA));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
