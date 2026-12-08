using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Clinical.Application.Authorization;
using Clinical.Application.Common;
using Clinical.Infrastructure.Integrations;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Clinical.UnitTests;

public sealed class ClinicalAuthorizationUnitTests
{
    [Fact]
    public void Policy_RegisterPatient_EnforcesMatrixAcrossRoles()
    {
        var admin = CreateContext(ClinicalOrgRole.AdminClinica, canRegisterPatients: false);
        var specialistAllowed = CreateContext(ClinicalOrgRole.Especialista, canRegisterPatients: true);
        var specialistDenied = CreateContext(ClinicalOrgRole.Especialista, canRegisterPatients: false);
        var auxAllowed = CreateContext(ClinicalOrgRole.Auxiliar, canRegisterPatients: true);
        var auxDenied = CreateContext(ClinicalOrgRole.Auxiliar, canRegisterPatients: false);

        ClinicalAuthorizationPolicy.EnsureCanRegisterPatient(admin);
        ClinicalAuthorizationPolicy.EnsureCanRegisterPatient(specialistAllowed);
        ClinicalAuthorizationPolicy.EnsureCanRegisterPatient(auxAllowed);

        Assert.Throws<ClinicalApplicationException>(() =>
            ClinicalAuthorizationPolicy.EnsureCanRegisterPatient(specialistDenied));
        Assert.Throws<ClinicalApplicationException>(() =>
            ClinicalAuthorizationPolicy.EnsureCanRegisterPatient(auxDenied));
    }

    [Fact]
    public void Policy_VisibleScopeAndResourceAccess_EnforcesRoleBoundaries()
    {
        var specialistId = Guid.NewGuid();
        var otherSpecialistId = Guid.NewGuid();

        var admin = CreateContext(ClinicalOrgRole.AdminClinica);
        var specialist = CreateContext(ClinicalOrgRole.Especialista, accountId: specialistId);
        var aux = CreateContext(
            ClinicalOrgRole.Auxiliar,
            linkedSpecialists: new HashSet<Guid> { specialistId });

        Assert.True(ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(admin).AllowAllTenantPatients);
        Assert.Equal([specialistId], ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(specialist).AllowedSpecialistIds.ToArray());
        Assert.Equal([specialistId], ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(aux).AllowedSpecialistIds.ToArray());

        Assert.True(ClinicalAuthorizationPolicy.HasResourceAccess(admin, (Guid?)null));
        Assert.True(ClinicalAuthorizationPolicy.HasResourceAccess(specialist, specialistId));
        Assert.False(ClinicalAuthorizationPolicy.HasResourceAccess(specialist, (Guid?)null));
        Assert.False(ClinicalAuthorizationPolicy.HasResourceAccess(specialist, otherSpecialistId));

        Assert.True(ClinicalAuthorizationPolicy.HasResourceAccess(aux, specialistId));
        Assert.False(ClinicalAuthorizationPolicy.HasResourceAccess(aux, (Guid?)null));
        Assert.False(ClinicalAuthorizationPolicy.HasResourceAccess(aux, otherSpecialistId));
    }

    [Fact]
    public void Policy_AuxiliarInitialAssignmentException_AllowsOnlyExactMatchAndRejectsViolations()
    {
        var auxId = Guid.NewGuid();
        var linkedSpecialist = Guid.NewGuid();
        var unlinkedSpecialist = Guid.NewGuid();

        var auxAuthorized = CreateContext(
            ClinicalOrgRole.Auxiliar,
            accountId: auxId,
            canAssignInitialPrimary: true,
            linkedSpecialists: new HashSet<Guid> { linkedSpecialist });

        ClinicalAuthorizationPolicy.EnsureCanAssignInitialPrimary(
            auxAuthorized,
            recordCreatedBy: auxId,
            hasActivePrimary: false,
            targetSpecialistId: linkedSpecialist);

        // Missing permission
        Assert.Throws<ClinicalApplicationException>(() =>
            ClinicalAuthorizationPolicy.EnsureCanAssignInitialPrimary(
                auxAuthorized with { CanAssignInitialPrimary = false },
                auxId,
                false,
                linkedSpecialist));

        // Record created by someone else
        Assert.Throws<ClinicalApplicationException>(() =>
            ClinicalAuthorizationPolicy.EnsureCanAssignInitialPrimary(
                auxAuthorized,
                Guid.NewGuid(),
                false,
                linkedSpecialist));

        // Already has active primary
        Assert.Throws<ClinicalApplicationException>(() =>
            ClinicalAuthorizationPolicy.EnsureCanAssignInitialPrimary(
                auxAuthorized,
                auxId,
                true,
                linkedSpecialist));

        // Specialist not linked to auxiliar
        Assert.Throws<ClinicalApplicationException>(() =>
            ClinicalAuthorizationPolicy.EnsureCanAssignInitialPrimary(
                auxAuthorized,
                auxId,
                false,
                unlinkedSpecialist));

        // Auxiliar cannot reassign
        Assert.Throws<ClinicalApplicationException>(() =>
            ClinicalAuthorizationPolicy.EnsureCanReassignPrimary(auxAuthorized));
    }

    [Fact]
    public void Policy_AssignmentHistoryAndUpdateAdministrative_EnforcesRoleRules()
    {
        var specialistId = Guid.NewGuid();
        var admin = CreateContext(ClinicalOrgRole.AdminClinica);
        var specialist = CreateContext(ClinicalOrgRole.Especialista, accountId: specialistId);
        var aux = CreateContext(
            ClinicalOrgRole.Auxiliar,
            linkedSpecialists: new HashSet<Guid> { specialistId });

        Assert.True(ClinicalAuthorizationPolicy.CanReadAssignmentHistory(admin, (Guid?)null));
        Assert.True(ClinicalAuthorizationPolicy.CanReadAssignmentHistory(specialist, specialistId));
        Assert.False(ClinicalAuthorizationPolicy.CanReadAssignmentHistory(specialist, Guid.NewGuid()));
        Assert.False(ClinicalAuthorizationPolicy.CanReadAssignmentHistory(aux, specialistId));

        ClinicalAuthorizationPolicy.EnsureCanUpdatePatientAdministrative(admin, new HashSet<Guid>());
        ClinicalAuthorizationPolicy.EnsureCanUpdatePatientAdministrative(aux, new HashSet<Guid> { specialistId });
        ClinicalAuthorizationPolicy.EnsureCanUpdatePatientAdministrative(specialist, new HashSet<Guid> { specialistId });

        Assert.Throws<ClinicalApplicationException>(() =>
            ClinicalAuthorizationPolicy.EnsureCanUpdatePatientAdministrative(specialist, new HashSet<Guid> { Guid.NewGuid() }));
        Assert.Throws<ClinicalApplicationException>(() =>
            ClinicalAuthorizationPolicy.EnsureCanUpdatePatientAdministrative(aux, new HashSet<Guid> { Guid.NewGuid() }));
    }

    [Fact]
    public async Task Resolver_ValidatesPlatformAndIdentityStatesStrictly()
    {
        var tenantId = Guid.NewGuid();
        var accountId = Guid.NewGuid();
        var identity = new AuthenticatedClinicalIdentity(tenantId, accountId, ClinicalOrgRole.AdminClinica, "corr-1");

        // Happy path
        var resolver = new EffectiveAuthorizationResolver(
            new StubPlatformClient(new PlatformTenantAccessDecision(tenantId, "ACTIVA", true)),
            new StubIdentityClient(new IdentityAccountContext(
                tenantId, accountId, ClinicalOrgRole.AdminClinica, true, false, true, true, true, true, new HashSet<Guid>())));

        var ctx = await resolver.ResolveAsync(identity, CancellationToken.None);
        Assert.Equal(tenantId, ctx.TenantId);
        Assert.Equal(ClinicalOrgRole.AdminClinica, ctx.Role);

        // ACTIVA with may_authenticate = false -> PermissionDenied
        var deniedPlatform = new EffectiveAuthorizationResolver(
            new StubPlatformClient(new PlatformTenantAccessDecision(tenantId, "ACTIVA", false)),
            new StubIdentityClient(new IdentityAccountContext(
                tenantId, accountId, ClinicalOrgRole.AdminClinica, true, false, true, true, true, true, new HashSet<Guid>())));
        var deniedEx = await Assert.ThrowsAsync<ClinicalApplicationException>(() =>
            deniedPlatform.ResolveAsync(identity, CancellationToken.None));
        Assert.Equal(ClinicalErrorCode.PermissionDenied, deniedEx.ErrorCode);

        // SUSPENDIDA -> PermissionDenied
        var suspended = new EffectiveAuthorizationResolver(
            new StubPlatformClient(new PlatformTenantAccessDecision(tenantId, "SUSPENDIDA", false)),
            new StubIdentityClient(new IdentityAccountContext(
                tenantId, accountId, ClinicalOrgRole.AdminClinica, true, false, true, true, true, true, new HashSet<Guid>())));
        Assert.Equal(
            ClinicalErrorCode.PermissionDenied,
            (await Assert.ThrowsAsync<ClinicalApplicationException>(() => suspended.ResolveAsync(identity, CancellationToken.None))).ErrorCode);

        // must_change_password = true -> PermissionDenied
        var pwdReset = new EffectiveAuthorizationResolver(
            new StubPlatformClient(new PlatformTenantAccessDecision(tenantId, "ACTIVA", true)),
            new StubIdentityClient(new IdentityAccountContext(
                tenantId, accountId, ClinicalOrgRole.AdminClinica, true, true, true, true, true, true, new HashSet<Guid>())));
        Assert.Equal(
            ClinicalErrorCode.PermissionDenied,
            (await Assert.ThrowsAsync<ClinicalApplicationException>(() => pwdReset.ResolveAsync(identity, CancellationToken.None))).ErrorCode);

        // Role mismatch between JWT and Identity -> PermissionDenied
        var roleMismatch = new EffectiveAuthorizationResolver(
            new StubPlatformClient(new PlatformTenantAccessDecision(tenantId, "ACTIVA", true)),
            new StubIdentityClient(new IdentityAccountContext(
                tenantId, accountId, ClinicalOrgRole.Auxiliar, true, false, false, true, true, false, new HashSet<Guid>())));
        Assert.Equal(
            ClinicalErrorCode.PermissionDenied,
            (await Assert.ThrowsAsync<ClinicalApplicationException>(() => roleMismatch.ResolveAsync(identity, CancellationToken.None))).ErrorCode);

        // Incoherent tenant ID from Platform -> TransientUnavailable (503)
        var incoherent = new EffectiveAuthorizationResolver(
            new StubPlatformClient(new PlatformTenantAccessDecision(Guid.NewGuid(), "ACTIVA", true)),
            new StubIdentityClient(new IdentityAccountContext(
                tenantId, accountId, ClinicalOrgRole.AdminClinica, true, false, true, true, true, true, new HashSet<Guid>())));
        Assert.Equal(
            ClinicalErrorCode.TransientUnavailable,
            (await Assert.ThrowsAsync<ClinicalApplicationException>(() => incoherent.ResolveAsync(identity, CancellationToken.None))).ErrorCode);
    }

    [Fact]
    public void GrpcTlsFactory_RejectsHttpH2cAndInvalidKeysAndCerts()
    {
        var tempDir = Directory.CreateTempSubdirectory("clinical-unit-tls-");
        try
        {
            var caPath = Path.Combine(tempDir.FullName, "ca.crt");
            using var caKey = RSA.Create(2048);
            var caReq = new CertificateRequest("CN=Test-CA", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            caReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            using var caCert = caReq.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
            File.WriteAllText(caPath, caCert.ExportCertificatePem());

            // Reject h2c http://
            Assert.Throws<InvalidOperationException>(() =>
                GrpcTlsClientChannelFactory.CreateChannel(
                    "http://platform.internal:8092",
                    caPath,
                    TimeProvider.System,
                    "Platform",
                    NullLogger.Instance));

            // Canonical 43-char Base64URL key validation
            var goodKeyFile = Path.Combine(tempDir.FullName, "platform.key");
            var canonicalKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
                .Replace('+', '-')
                .Replace('/', '_')
                .TrimEnd('=');
            File.WriteAllText(goodKeyFile, canonicalKey);
            Assert.Equal(
                canonicalKey,
                GrpcTlsClientChannelFactory.LoadPlatformCanonicalServiceKey(goodKeyFile, NullLogger.Instance));

            var badKeyFile = Path.Combine(tempDir.FullName, "bad-platform.key");
            File.WriteAllText(badKeyFile, "short-or-padded-key==");
            Assert.Throws<InvalidOperationException>(() =>
                GrpcTlsClientChannelFactory.LoadPlatformCanonicalServiceKey(badKeyFile, NullLogger.Instance));

            // Certificate validation: matching CA + SAN + ServerAuth EKU succeeds; wrong host fails
            using var leafKey = RSA.Create(2048);
            var leafReq = new CertificateRequest("CN=platform.internal", leafKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            leafReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
            leafReq.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
                [new Oid("1.3.6.1.5.5.7.3.1")],
                true));
            var san = new SubjectAlternativeNameBuilder();
            san.AddDnsName("platform.internal");
            leafReq.CertificateExtensions.Add(san.Build());
            using var leafCert = leafReq.Create(
                caCert,
                DateTimeOffset.UtcNow.AddMinutes(-5),
                DateTimeOffset.UtcNow.AddDays(5),
                RandomNumberGenerator.GetBytes(16));

            var roots = new X509Certificate2Collection(caCert);
            Assert.True(GrpcTlsClientChannelFactory.ValidateServerCertificate(
                leafCert,
                null,
                SslPolicyErrors.None,
                roots,
                "platform.internal",
                DateTimeOffset.UtcNow));

            Assert.False(GrpcTlsClientChannelFactory.ValidateServerCertificate(
                leafCert,
                null,
                SslPolicyErrors.None,
                roots,
                "wrong.internal",
                DateTimeOffset.UtcNow));

            // H-07: Certificate with CN=platform.internal but WITHOUT SAN must be rejected
            var cnOnlyReq = new CertificateRequest("CN=platform.internal", leafKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            cnOnlyReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
            cnOnlyReq.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
                [new Oid("1.3.6.1.5.5.7.3.1")],
                true));
            using var cnOnlyCert = cnOnlyReq.Create(
                caCert,
                DateTimeOffset.UtcNow.AddMinutes(-5),
                DateTimeOffset.UtcNow.AddDays(5),
                RandomNumberGenerator.GetBytes(16));

            Assert.False(GrpcTlsClientChannelFactory.ValidateServerCertificate(
                cnOnlyCert,
                null,
                SslPolicyErrors.None,
                roots,
                "platform.internal",
                DateTimeOffset.UtcNow));
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    private static ClinicalAuthorizationContext CreateContext(
        ClinicalOrgRole role,
        Guid? accountId = null,
        bool canRegisterPatients = false,
        bool canAssignInitialPrimary = false,
        IReadOnlySet<Guid>? linkedSpecialists = null) =>
        new(
            Guid.NewGuid(),
            accountId ?? Guid.NewGuid(),
            role,
            CanPrescribe: false,
            CanRegisterPatients: canRegisterPatients,
            CanAssignInitialPrimary: canAssignInitialPrimary,
            CanUploadStudies: false,
            LinkedSpecialistIds: linkedSpecialists ?? new HashSet<Guid>(),
            CorrelationId: "test-corr");

    private sealed class StubPlatformClient(PlatformTenantAccessDecision decision) : IPlatformTenantAccessClient
    {
        public Task<PlatformTenantAccessDecision> GetTenantAccessStateAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult(decision);
    }

    private sealed class StubIdentityClient(IdentityAccountContext account) : IIdentityDirectoryClient
    {
        public Task<IdentityAccountContext> GetAccountAuthorizationContextAsync(
            Guid tenantId,
            Guid accountId,
            CancellationToken cancellationToken) =>
            Task.FromResult(account);

        public Task<IdentitySpecialistSummary?> GetSpecialistAsync(
            Guid tenantId,
            Guid specialistId,
            CancellationToken cancellationToken) =>
            Task.FromResult<IdentitySpecialistSummary?>(null);
    }
}
