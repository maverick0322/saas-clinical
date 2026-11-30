using Clinical.Application.Common;
using Clinical.Application.Features.Tenants.EnsureClinicalTenantReady;
using Clinical.Infrastructure.Multitenancy;
using Clinical.Infrastructure.Security;
using Microsoft.Extensions.Options;
using Xunit;

namespace Clinical.UnitTests;

public sealed class ClinicalPreparationUnitTests
{
    private static readonly byte[] SharedVectorAesKey = Convert.FromHexString(
        "000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f");

    [Theory]
    [InlineData("10000000-0000-7000-8000-000000000001", 1u, "ae5c31a063aeeea57c537cced8ff3479387b4ec4b3d5817de98eb824302801ca")]
    [InlineData("20000000-0000-7000-8000-000000000002", 1u, "6130745332d72ddec5298c8e52226061296418c5f2bdc5d49fa7367f6bbf4aaa")]
    [InlineData("10000000-0000-7000-8000-000000000001", 2u, "5da82a091326621ec743a4d86340abe32cf430b0045b999cf292c841f3855293")]
    public void KeyFingerprint_MatchesAllSharedVectorsAndFixedTimeComparison(
        string tenantGuid,
        uint keyVersion,
        string expectedHex)
    {
        var tenantId = Guid.Parse(tenantGuid);
        var computed = ClinicalEncryptionKeyFingerprint.Compute(tenantId, keyVersion, SharedVectorAesKey);

        Assert.Equal(32, computed.Length);
        Assert.Equal(expectedHex, ClinicalEncryptionKeyFingerprint.ToLowerHex(computed));
        Assert.True(ClinicalEncryptionKeyFingerprint.AreEqual(computed, Convert.FromHexString(expectedHex)));

        var altered = (byte[])computed.Clone();
        altered[0] ^= 0x01;
        Assert.False(ClinicalEncryptionKeyFingerprint.AreEqual(computed, altered));
    }

    [Fact]
    public async Task EnsureClinicalTenantReadyHandler_ValidatesContractStrictly()
    {
        var tenantId = Guid.Parse("10000000-0000-7000-8000-000000000001");
        var otherTenantId = Guid.Parse("20000000-0000-7000-8000-000000000002");
        var opId = Guid.CreateVersion7();
        var fp = ClinicalEncryptionKeyFingerprint.Compute(tenantId, 1, SharedVectorAesKey);

        var stubPreparer = new StubTenantPreparer();
        var handler = new EnsureClinicalTenantReadyHandler(stubPreparer);

        // Version 2 unsupported (PreconditionFailed)
        var ver2Ex = await Assert.ThrowsAsync<ClinicalApplicationException>(() =>
            handler.HandleAsync(
                new EnsureClinicalTenantReadyCommand(
                    tenantId,
                    opId,
                    opId.ToString("D"),
                    $"saas-tenant-databases/pg-{tenantId:N}@uid-1",
                    2u,
                    fp),
                TestContext.Current.CancellationToken));
        Assert.Equal(ClinicalErrorCode.PreconditionFailed, ver2Ex.ErrorCode);

        // Infrastructure reference belonging to another tenant rejected
        var mismatchedClusterEx = await Assert.ThrowsAsync<ClinicalApplicationException>(() =>
            handler.HandleAsync(
                new EnsureClinicalTenantReadyCommand(
                    tenantId,
                    opId,
                    opId.ToString("D"),
                    $"saas-tenant-databases/pg-{otherTenantId:N}@uid-1",
                    1u,
                    fp),
                TestContext.Current.CancellationToken));
        Assert.Equal(ClinicalErrorCode.PreconditionFailed, mismatchedClusterEx.ErrorCode);

        // RequestId > 64 chars rejected
        var longReqEx = await Assert.ThrowsAsync<ClinicalApplicationException>(() =>
            handler.HandleAsync(
                new EnsureClinicalTenantReadyCommand(
                    tenantId,
                    opId,
                    new string('a', 65),
                    $"saas-tenant-databases/pg-{tenantId:N}@uid-1",
                    1u,
                    fp),
                TestContext.Current.CancellationToken));
        Assert.Equal(ClinicalErrorCode.ValidationFailed, longReqEx.ErrorCode);
    }

    [Fact]
    public async Task EnsureClinicalTenantReadyHandler_RejectsMismatchedResultFingerprintInConstantTime()
    {
        var tenantId = Guid.Parse("10000000-0000-7000-8000-000000000001");
        var opId = Guid.CreateVersion7();
        var infraRef = $"saas-tenant-databases/pg-{tenantId:N}@uid-1";
        var expectedFp = ClinicalEncryptionKeyFingerprint.Compute(tenantId, 1, SharedVectorAesKey);

        var mismatchedFp = (byte[])expectedFp.Clone();
        mismatchedFp[0] ^= 0x01;

        var preparer = new FixedResultTenantPreparer(new EnsureClinicalTenantReadyResult(
            tenantId,
            opId,
            opId.ToString("D"),
            infraRef,
            "20261129072208_ExtendTenantMetadataForPreparation",
            1u,
            mismatchedFp));

        var handler = new EnsureClinicalTenantReadyHandler(preparer);
        var command = new EnsureClinicalTenantReadyCommand(
            tenantId,
            opId,
            opId.ToString("D"),
            infraRef,
            1u,
            expectedFp);

        var ex = await Assert.ThrowsAsync<ClinicalApplicationException>(() =>
            handler.HandleAsync(command, TestContext.Current.CancellationToken));

        Assert.Equal(ClinicalErrorCode.PersistenceFailure, ex.ErrorCode);
        Assert.Equal("CLINICAL_PREPARATION_VERIFICATION_FAILED", ex.StableErrorCode);

        var matchingPreparer = new FixedResultTenantPreparer(new EnsureClinicalTenantReadyResult(
            tenantId,
            opId,
            opId.ToString("D"),
            infraRef,
            "20261129072208_ExtendTenantMetadataForPreparation",
            1u,
            (byte[])expectedFp.Clone()));

        var validHandler = new EnsureClinicalTenantReadyHandler(matchingPreparer);
        var okResult = await validHandler.HandleAsync(command, TestContext.Current.CancellationToken);
        Assert.True(ClinicalEncryptionKeyFingerprint.AreEqual(expectedFp, okResult.EncryptionKeyFingerprint));
    }

    [Fact]
    public void StandardDestinationPolicyAndTlsTrustResolver_EnforceDeterministicHostLegacyScopingAndSafeCaPaths()
    {
        var tenant1 = Guid.Parse("10000000-0000-7000-8000-000000000001");
        var tenant2 = Guid.Parse("20000000-0000-7000-8000-000000000002");
        Assert.True(InfrastructureResourceReference.TryParse($"saas-tenant-databases/pg-{tenant1:N}@uid-1", out var infraRef1));
        Assert.True(InfrastructureResourceReference.TryParse($"saas-tenant-databases/pg-{tenant2:N}@uid-2", out var infraRef2));

        var host1 = $"pg-{tenant1:N}-rw.saas-tenant-databases.svc";
        var host2 = $"pg-{tenant2:N}-rw.saas-tenant-databases.svc";

        var tempRoot = Path.Combine(Path.GetTempPath(), $"clinical-trust-unit-{Guid.NewGuid():N}");
        var secretsDir = Path.Combine(tempRoot, "secrets");
        var trustDir = Path.Combine(tempRoot, "trust");
        Directory.CreateDirectory(secretsDir);
        Directory.CreateDirectory(trustDir);

        try
        {
            var commonCaPath = Path.Combine(trustDir, "ca.crt");
            var legacyCaPath = Path.Combine(trustDir, "legacy-lab-ca.crt");
            var evilCaPath = Path.Combine(tempRoot, "attacker-ca.crt");

            TenantConnectionResolverTests.WriteSyntheticCaPem(commonCaPath, "CN=common-ca");
            TenantConnectionResolverTests.WriteSyntheticCaPem(legacyCaPath, "CN=legacy-ca");
            TenantConnectionResolverTests.WriteSyntheticCaPem(evilCaPath, "CN=evil-ca");

            var dbOptions = Options.Create(new TenantDatabasesOptions
            {
                SecretsDirectory = secretsDir,
                TrustDirectory = trustDir,
                LegacyLabException = new TenantLegacyTlsExceptionOptions
                {
                    Enabled = true,
                    TenantId = tenant1,
                    ExpectedHost = host1,
                    ExpectedInfrastructureResourceRef = infraRef1.RawValue,
                    CaFileName = "legacy-lab-ca.crt"
                }
            });

            var policy = new StandardCnpgDestinationPolicy(dbOptions);
            policy.ValidateDestination(tenant1, host1, 5432, infraRef1);
            Assert.Throws<ClinicalApplicationException>(() => policy.ValidateDestination(tenant1, host2, 5432, infraRef1));
            Assert.Throws<ClinicalApplicationException>(() => policy.ValidateDestination(tenant1, host1, 5433, infraRef1));

            var trustResolver = new PostgreSqlTlsTrustResolver(dbOptions);
            var resolvedLegacy = trustResolver.ResolveTrust(tenant1, host1, infraRef1);
            Assert.True(resolvedLegacy.UsedLegacyCa);
            Assert.Equal(Path.GetFullPath(legacyCaPath), Path.GetFullPath(resolvedLegacy.CaCertificatePath));

            // Tenant2 must never receive Legacy CA even when legacy exception is enabled for Tenant1
            var resolvedCommon = trustResolver.ResolveTrust(tenant2, host2, infraRef2);
            Assert.False(resolvedCommon.UsedLegacyCa);
            Assert.Equal(Path.GetFullPath(commonCaPath), Path.GetFullPath(resolvedCommon.CaCertificatePath));

            // Arbitrary RootCertificate in DSN is rejected even if file exists on disk
            File.WriteAllText(
                Path.Combine(secretsDir, $"{tenant2:D}.connection"),
                $"Host={host2};Port=5432;Database=clinical;Username=clinical_owner;Password=SynthPass1;SslMode=VerifyFull;RootCertificate={evilCaPath}");

            var connResolver = new FileSystemTenantConnectionResolver(dbOptions, destinationPolicy: policy, tlsTrustResolver: trustResolver);
            var arbitraryCaEx = Assert.Throws<ClinicalApplicationException>(() => connResolver.ResolveConnection(tenant2, infraRef2));
            Assert.Equal("CLINICAL_UNTRUSTED_DSN_CA_PATH", arbitraryCaEx.StableErrorCode);

            // Missing common CA fails closed without ever falling back to legacy CA
            File.Delete(commonCaPath);
            var missingCommonEx = Assert.Throws<ClinicalApplicationException>(() => trustResolver.ResolveTrust(tenant2, host2, infraRef2));
            Assert.Equal(ClinicalErrorCode.TenantConnectionUnavailable, missingCommonEx.ErrorCode);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    private sealed class StubTenantPreparer : IClinicalTenantPreparer
    {
        public Task<EnsureClinicalTenantReadyResult> EnsureReadyAsync(
            ValidatedTenantPreparationRequest request,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FixedResultTenantPreparer(EnsureClinicalTenantReadyResult result) : IClinicalTenantPreparer
    {
        public Task<EnsureClinicalTenantReadyResult> EnsureReadyAsync(
            ValidatedTenantPreparationRequest request,
            CancellationToken cancellationToken) =>
            Task.FromResult(result);
    }
}
