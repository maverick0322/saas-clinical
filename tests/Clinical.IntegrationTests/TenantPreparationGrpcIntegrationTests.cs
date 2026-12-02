using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Clinical.Api.Grpc;
using Clinical.Application.Common;
using Clinical.Application.Features.Patients.RegisterPatient;
using Clinical.Application.Features.Tenants.EnsureClinicalTenantReady;
using Clinical.Infrastructure.DependencyInjection;
using Clinical.Infrastructure.Multitenancy;
using Clinical.Infrastructure.Persistence;
using Clinical.Infrastructure.Security;
using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Saas.Contracts.PlatformClinical.V1;
using Xunit;

namespace Clinical.IntegrationTests;

[Collection(MultiTenantPostgreSqlCollection.CollectionName)]
public sealed class TenantPreparationGrpcIntegrationTests(MultiTenantPostgreSqlFixture fixture)
{
    private const string ExpectedProtoSha256 = "a0943a7eb44ed53358261c0a4a99331d52838da510f57deaa7d76d400308b17a";
    private static readonly Guid ActorId = Guid.Parse("77777777-7777-7777-8777-777777777777");

    [Fact]
    public void CanonicalProtoContract_MatchesAgreedSha256Hash()
    {
        var repoRoot = FindRepositoryRoot();
        var protoPath = Path.Combine(repoRoot, "docs", "contracts", "proto", "platform_clinical", "v1", "platform_clinical.proto");
        Assert.True(File.Exists(protoPath), $"Expected proto file at '{protoPath}'.");

        var bytes = File.ReadAllBytes(protoPath);
        var actualHex = Convert.ToHexStringLower(SHA256.HashData(bytes));
        Assert.Equal(ExpectedProtoSha256, actualHex);
    }

    [Fact]
    public void InternalGrpcOptionsAndAuthenticator_FailClosedOnInvalidConfigOrHeaders_AndStatusMapperSanitizes()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"clinical-grpc-unit-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var certPath = Path.Combine(tempDir, "tls.crt");
            var keyPath = Path.Combine(tempDir, "tls.key");
            using (var rsa = RSA.Create(2048))
            {
                var req = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                var san = new SubjectAlternativeNameBuilder();
                san.AddDnsName("localhost");
                san.AddIpAddress(IPAddress.Loopback);
                req.CertificateExtensions.Add(san.Build());
                var now = DateTimeOffset.UtcNow;
                using var cert = req.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(2));
                File.WriteAllText(certPath, cert.ExportCertificatePem());
                File.WriteAllText(keyPath, rsa.ExportPkcs8PrivateKeyPem());
            }

            Assert.Throws<InvalidOperationException>(() => new InternalGrpcOptions
            {
                Enabled = true,
                Port = 8080,
                ServerCertificatePath = certPath,
                ServerPrivateKeyPath = keyPath,
                InternalServiceKey = new string('k', 32)
            }.ValidateAndLoadMaterial());

            Assert.Throws<InvalidOperationException>(() => new InternalGrpcOptions
            {
                Enabled = true,
                Port = 8093,
                ServerCertificatePath = certPath,
                ServerPrivateKeyPath = keyPath,
                InternalServiceKey = "too-short-secret"
            }.ValidateAndLoadMaterial());

            using var loaded = new InternalGrpcOptions
            {
                Enabled = true,
                Port = 8093,
                ServerCertificatePath = certPath,
                ServerPrivateKeyPath = keyPath,
                InternalServiceKey = "0123456789abcdef0123456789abcdef"
            }.ValidateAndLoadMaterial();

            using var auth = new InternalServiceKeyAuthenticator(loaded.InternalServiceKeyBytes);

            Assert.Equal(StatusCode.Unauthenticated, Assert.Throws<RpcException>(() => auth.EnsureAuthenticated([])).StatusCode);
            Assert.Equal(StatusCode.Unauthenticated, Assert.Throws<RpcException>(() => auth.EnsureAuthenticated(
                new Metadata { { "x-internal-service-key", "wrong-secret" } })).StatusCode);
            Assert.Equal(StatusCode.Unauthenticated, Assert.Throws<RpcException>(() => auth.EnsureAuthenticated(
                new Metadata
                {
                    { "x-internal-service-key", "0123456789abcdef0123456789abcdef" },
                    { "x-internal-service-key", "0123456789abcdef0123456789abcdef" }
                })).StatusCode);

            auth.EnsureAuthenticated(new Metadata { { "x-internal-service-key", "0123456789abcdef0123456789abcdef" } });

            const string sensitiveSecret = "Password=SuperSecretSynth;AesKey=BBBBBBBB";
            var internalRpc = ClinicalGrpcStatusMapper.ToRpcException(
                new InvalidOperationException(sensitiveSecret),
                NullLogger.Instance,
                CancellationToken.None);
            Assert.Equal(StatusCode.Internal, internalRpc.StatusCode);
            Assert.DoesNotContain(sensitiveSecret, internalRpc.Status.Detail, StringComparison.Ordinal);

            Assert.Equal(StatusCode.Unavailable, ClinicalGrpcStatusMapper.ToRpcException(
                new ClinicalApplicationException(ClinicalErrorCode.TenantConnectionUnavailable, "Missing", "CLINICAL_CONNECTION_FILE_NOT_PROJECTED"),
                NullLogger.Instance,
                CancellationToken.None).StatusCode);
            Assert.Equal(StatusCode.Aborted, ClinicalGrpcStatusMapper.ToRpcException(
                new ClinicalApplicationException(ClinicalErrorCode.PreparationContention, "Busy", "CLINICAL_PREPARATION_BUSY"),
                NullLogger.Instance,
                CancellationToken.None).StatusCode);
            Assert.Equal(StatusCode.FailedPrecondition, ClinicalGrpcStatusMapper.ToRpcException(
                new ClinicalApplicationException(ClinicalErrorCode.PreconditionFailed, "Mismatch", "CLINICAL_TENANT_METADATA_CONFLICT"),
                NullLogger.Instance,
                CancellationToken.None).StatusCode);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task GrpcTlsServer_PreparesTwoIndependentPostgres17Instances_AuthenticatesEnforcesIdempotencyAndConcurrency()
    {
        var ct = TestContext.Current.CancellationToken;
        var tenantA = Guid.CreateVersion7();
        var tenantB = Guid.CreateVersion7();

        await using var pgA = await fixture.StartEmptyTlsPostgresContainerAsync(tenantA, cancellationToken: ct);
        await using var pgB = await fixture.StartEmptyTlsPostgresContainerAsync(tenantB, cancellationToken: ct);

        var tempDir = Path.Combine(Path.GetTempPath(), $"clinical-grpc-it-{Guid.NewGuid():N}");
        var connectionsDir = Path.Combine(tempDir, "connections");
        var keysDir = Path.Combine(tempDir, "keys");
        Directory.CreateDirectory(connectionsDir);
        Directory.CreateDirectory(keysDir);

        try
        {
            var keyABytes = RandomNumberGenerator.GetBytes(32);
            var keyBBytes = RandomNumberGenerator.GetBytes(32);
            var fpA = ClinicalEncryptionKeyFingerprint.Compute(tenantA, 1, keyABytes);
            var fpB = ClinicalEncryptionKeyFingerprint.Compute(tenantB, 1, keyBBytes);

            File.WriteAllText(Path.Combine(connectionsDir, $"{tenantA:D}.connection"), pgA.RequireConnectionString);
            File.WriteAllText(Path.Combine(connectionsDir, $"{tenantB:D}.connection"), pgB.RequireConnectionString);
            File.WriteAllText(Path.Combine(keysDir, $"{tenantA:D}.v1.key"), Convert.ToBase64String(keyABytes));
            File.WriteAllText(Path.Combine(keysDir, $"{tenantB:D}.v1.key"), Convert.ToBase64String(keyBBytes));

            var destinations = new ConcurrentDictionary<Guid, (string Host, int Port)>
            {
                [tenantA] = (pgA.Host, pgA.Port),
                [tenantB] = (pgB.Host, pgB.Port)
            };

            var loggerProvider = new CapturingLoggerProvider();
            await using var host = await StartGrpcTestServerAsync(
                tempDir,
                connectionsDir,
                keysDir,
                fixture.TrustDirectory,
                destinations,
                loggerProvider,
                ct);

            using var channel = CreateTrustedGrpcChannel(host.Address, host.CaCertificate);
            var client = new ClinicalProvisioningService.ClinicalProvisioningServiceClient(channel);

            var opA = Guid.CreateVersion7();
            var infraRefA = $"saas-tenant-databases/pg-{tenantA:N}@uid-a-001";
            var reqA = new EnsureClinicalTenantReadyRequest
            {
                TenantId = tenantA.ToString("D"),
                OperationId = opA.ToString("D"),
                ProvisioningRequestId = opA.ToString("D"),
                InfrastructureResourceRef = infraRefA,
                EncryptionKeyVersion = 1,
                EncryptionKeyFingerprint = ByteString.CopyFrom(fpA)
            };

            // C03-AC02: missing, incorrect, and duplicate headers rejected with Unauthenticated
            var missingAuthEx = await Assert.ThrowsAsync<RpcException>(async () =>
                await client.EnsureClinicalTenantReadyAsync(reqA, cancellationToken: ct));
            Assert.Equal(StatusCode.Unauthenticated, missingAuthEx.StatusCode);

            var wrongAuthEx = await Assert.ThrowsAsync<RpcException>(async () =>
                await client.EnsureClinicalTenantReadyAsync(
                    reqA,
                    new Metadata { { "x-internal-service-key", "wrong-service-key-value-00000000000" } },
                    cancellationToken: ct));
            Assert.Equal(StatusCode.Unauthenticated, wrongAuthEx.StatusCode);

            var dupAuthEx = await Assert.ThrowsAsync<RpcException>(async () =>
                await client.EnsureClinicalTenantReadyAsync(
                    reqA,
                    new Metadata
                    {
                        { "x-internal-service-key", host.ServiceKey },
                        { "x-internal-service-key", host.ServiceKey }
                    },
                    cancellationToken: ct));
            Assert.Equal(StatusCode.Unauthenticated, dupAuthEx.StatusCode);

            // C03-AC03 / C03-AC04 / C03-AC13: Prepare Tenant A and Tenant B concurrently (no active tenant required)
            var opB = Guid.CreateVersion7();
            var infraRefB = $"saas-tenant-databases/pg-{tenantB:N}@uid-b-002";
            var reqB = new EnsureClinicalTenantReadyRequest
            {
                TenantId = tenantB.ToString("D"),
                OperationId = opB.ToString("D"),
                ProvisioningRequestId = opB.ToString("D"),
                InfrastructureResourceRef = infraRefB,
                EncryptionKeyVersion = 1,
                EncryptionKeyFingerprint = ByteString.CopyFrom(fpB)
            };

            var respA = await client.EnsureClinicalTenantReadyAsync(reqA, host.ValidMetadata(), cancellationToken: ct);
            var respB = await client.EnsureClinicalTenantReadyAsync(reqB, host.ValidMetadata(), cancellationToken: ct);

            Assert.Equal(ClinicalProvisioningStatus.Ready, respA.Status);
            Assert.Equal(tenantA.ToString("D"), respA.TenantId);
            Assert.Equal(opA.ToString("D"), respA.OperationId);
            Assert.Equal(infraRefA, respA.InfrastructureResourceRef);
            Assert.Contains("AddEncounterAppointmentUniqueness", respA.MigrationVersion, StringComparison.Ordinal);
            Assert.Equal(1u, respA.EncryptionKeyVersion);
            Assert.Equal(fpA, respA.EncryptionKeyFingerprint.ToByteArray());

            Assert.Equal(ClinicalProvisioningStatus.Ready, respB.Status);
            Assert.Equal(respA.MigrationVersion, respB.MigrationVersion);
            Assert.Equal(fpB, respB.EncryptionKeyFingerprint.ToByteArray());

            // Verify zero seed clinical rows and exact TenantMetadata in DB A
            DateTimeOffset initialTimestamp;
            await using (var dbA = fixture.CreateDbContext(pgA.VerifyFullConnectionString))
            {
                Assert.False(dbA.Database.HasPendingModelChanges());
                var meta = await dbA.TenantMetadata.SingleAsync(ct);
                initialTimestamp = meta.InitializedAtUtc;
                Assert.Equal(tenantA, meta.TenantId);
                Assert.Equal(infraRefA, meta.InfrastructureResourceRef);
                Assert.Equal(opA, meta.InitialProvisioningOperationId);
                Assert.Equal(fpA, meta.EncryptionKeyFingerprint);
                Assert.Equal(0, await dbA.Patients.CountAsync(ct));
            }

            // C03-AC08: Idempotent retry (lost READY recovery) preserves InitializedAtUtc and metadata
            var retryResp = await client.EnsureClinicalTenantReadyAsync(reqA, host.ValidMetadata(), cancellationToken: ct);
            Assert.Equal(ClinicalProvisioningStatus.Ready, retryResp.Status);
            Assert.Equal(respA.MigrationVersion, retryResp.MigrationVersion);
            await using (var dbA = fixture.CreateDbContext(pgA.VerifyFullConnectionString))
            {
                var metaAfter = await dbA.TenantMetadata.SingleAsync(ct);
                Assert.Equal(initialTimestamp, metaAfter.InitializedAtUtc);
            }

            // C03-AC09: Concurrent preparation by two independent providers over a fresh empty DB
            var tenantC = Guid.CreateVersion7();
            await using var pgC = await fixture.StartEmptyTlsPostgresContainerAsync(tenantC, cancellationToken: ct);
            var keyC = RandomNumberGenerator.GetBytes(32);
            var fpC = ClinicalEncryptionKeyFingerprint.Compute(tenantC, 1, keyC);
            File.WriteAllText(Path.Combine(connectionsDir, $"{tenantC:D}.connection"), pgC.RequireConnectionString);
            File.WriteAllText(Path.Combine(keysDir, $"{tenantC:D}.v1.key"), Convert.ToBase64String(keyC));

            var mapC = new Dictionary<Guid, (string Host, int Port)> { [tenantC] = (pgC.Host, pgC.Port) };
            using var provider1 = fixture.BuildServiceProvider(connectionsDir, keysDir, destinationAllowList: mapC);
            using var provider2 = fixture.BuildServiceProvider(connectionsDir, keysDir, destinationAllowList: mapC);
            var opC = Guid.CreateVersion7();
            var cmdC = new EnsureClinicalTenantReadyCommand(
                tenantC,
                opC,
                opC.ToString("D"),
                $"saas-tenant-databases/pg-{tenantC:N}@uid-c-003",
                1,
                fpC);

            using var barrier = new CountdownEvent(2);
            var concurrentTasks = new[] { provider1, provider2 }.Select(p => Task.Run(async () =>
            {
                await using var scope = p.CreateAsyncScope();
                var h = scope.ServiceProvider.GetRequiredService<EnsureClinicalTenantReadyHandler>();
                barrier.Signal();
                barrier.Wait(ct);
                return await h.HandleAsync(cmdC, ct);
            }, ct)).ToArray();

            var concurrentResults = await Task.WhenAll(concurrentTasks);
            Assert.All(concurrentResults, r => Assert.Equal(respA.MigrationVersion, r.MigrationVersion));

            // Incompatible concurrent request with different OperationId on already-prepared DB fails cleanly
            await using (var incompatibleScope = provider1.CreateAsyncScope())
            {
                var h = incompatibleScope.ServiceProvider.GetRequiredService<EnsureClinicalTenantReadyHandler>();
                var wrongOpId = Guid.CreateVersion7();
                var conflictEx = await Assert.ThrowsAsync<ClinicalApplicationException>(() =>
                    h.HandleAsync(
                        new EnsureClinicalTenantReadyCommand(
                            tenantC,
                            wrongOpId,
                            wrongOpId.ToString("D"),
                            $"saas-tenant-databases/pg-{tenantC:N}@uid-c-003",
                            1,
                            fpC),
                        ct));
                Assert.Equal(ClinicalErrorCode.PreconditionFailed, conflictEx.ErrorCode);
            }

            // C03-AC11: Persist clinical data, replace AES key -> rejected on both preparation and ordinary writes; restoring recovers data
            Guid patientId;
            await using (var clinicalScope = provider1.CreateAsyncScope())
            {
                var reg = clinicalScope.ServiceProvider.GetRequiredService<RegisterPatientHandler>();
                var created = await reg.HandleAsync(
                    new TenantExecutionContext(tenantC, ActorId),
                    new RegisterPatientCommand("Camila", "Herrera", null, new DateOnly(1993, 4, 21), Curp: "HECA930421MDFRRL09"),
                    ct);
                patientId = created.PatientId;
            }

            var substitutedKey = RandomNumberGenerator.GetBytes(32);
            File.WriteAllText(Path.Combine(keysDir, $"{tenantC:D}.v1.key"), Convert.ToBase64String(substitutedKey));

            // Replacing key causes ordinary write to reject before decrypting/writing
            await using (var rejectedScope = provider2.CreateAsyncScope())
            {
                var reg = rejectedScope.ServiceProvider.GetRequiredService<RegisterPatientHandler>();
                var keyMismatchEx = await Assert.ThrowsAsync<ClinicalApplicationException>(() =>
                    reg.HandleAsync(
                        new TenantExecutionContext(tenantC, ActorId),
                        new RegisterPatientCommand("Bloqueado", "Clave", null, new DateOnly(1990, 1, 1)),
                        ct));
                Assert.Equal(ClinicalErrorCode.CryptographicIntegrityFailure, keyMismatchEx.ErrorCode);
            }

            // Replacing key causes gRPC preparation to fail with FailedPrecondition even if matching request fingerprint is forged for substituted key
            var fpSub = ClinicalEncryptionKeyFingerprint.Compute(tenantC, 1, substitutedKey);
            var prepMismatchEx = await Assert.ThrowsAsync<RpcException>(async () =>
            {
                destinations[tenantC] = (pgC.Host, pgC.Port);
                await client.EnsureClinicalTenantReadyAsync(
                    new EnsureClinicalTenantReadyRequest
                    {
                        TenantId = tenantC.ToString("D"),
                        OperationId = opC.ToString("D"),
                        ProvisioningRequestId = opC.ToString("D"),
                        InfrastructureResourceRef = $"saas-tenant-databases/pg-{tenantC:N}@uid-c-003",
                        EncryptionKeyVersion = 1,
                        EncryptionKeyFingerprint = ByteString.CopyFrom(fpSub)
                    },
                    host.ValidMetadata(),
                    cancellationToken: ct);
            });
            Assert.Equal(StatusCode.FailedPrecondition, prepMismatchEx.StatusCode);

            // Restore original key -> patient data intact
            File.WriteAllText(Path.Combine(keysDir, $"{tenantC:D}.v1.key"), Convert.ToBase64String(keyC));
            await using (var restoredScope = provider2.CreateAsyncScope())
            {
                var getPatient = restoredScope.ServiceProvider.GetRequiredService<Application.Features.Patients.GetPatient.GetPatientHandler>();
                var loaded = await getPatient.GetByIdAsync(new TenantExecutionContext(tenantC, ActorId), patientId, ct);
                Assert.NotNull(loaded);
                Assert.Equal("HECA930421MDFRRL09", loaded.Curp);
            }

            // Verify no sensitive data or raw exceptions leaked into captured server logs
            var logText = loggerProvider.DumpMessages();
            Assert.All(loggerProvider.Entries, e => Assert.Null(e.Exception));
            Assert.DoesNotContain(host.ServiceKey, logText, StringComparison.Ordinal);
            Assert.DoesNotContain(pgA.Password, logText, StringComparison.Ordinal);
            Assert.DoesNotContain(Convert.ToBase64String(keyABytes), logText, StringComparison.Ordinal);
            Assert.DoesNotContain(ClinicalEncryptionKeyFingerprint.ToLowerHex(fpA), logText, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task NegativeScenarios_TlsTrustSwappedEmptyDbSchemaStatesPartialRecoveryAndCancellation_AllBehaveFailClosed()
    {
        var ct = TestContext.Current.CancellationToken;
        var tempDir = Path.Combine(Path.GetTempPath(), $"clinical-prep-neg-{Guid.NewGuid():N}");
        var connectionsDir = Path.Combine(tempDir, "connections");
        var keysDir = Path.Combine(tempDir, "keys");
        var trustDir = Path.Combine(tempDir, "trust");
        Directory.CreateDirectory(connectionsDir);
        Directory.CreateDirectory(keysDir);
        Directory.CreateDirectory(trustDir);

        File.Copy(fixture.CommonCaPath, Path.Combine(trustDir, "ca.crt"));
        File.Copy(fixture.LegacyCaPath, Path.Combine(trustDir, "legacy-lab-ca.crt"));

        try
        {
            // 1. Untrusted CA container
            var tUntrusted = Guid.CreateVersion7();
            await using var pgUntrusted = await fixture.StartEmptyTlsPostgresContainerAsync(
                tUntrusted,
                MultiTenantPostgreSqlFixture.CaAuthorityKind.Untrusted,
                cancellationToken: ct);
            var keyUntrusted = RandomNumberGenerator.GetBytes(32);
            var fpUntrusted = ClinicalEncryptionKeyFingerprint.Compute(tUntrusted, 1, keyUntrusted);
            File.WriteAllText(Path.Combine(connectionsDir, $"{tUntrusted:D}.connection"), pgUntrusted.RequireConnectionString);
            File.WriteAllText(Path.Combine(keysDir, $"{tUntrusted:D}.v1.key"), Convert.ToBase64String(keyUntrusted));

            // 2. Hostname / SAN mismatch container (signed by Common CA, but only for wrong.internal DNS and no loopback IP)
            var tBadSan = Guid.CreateVersion7();
            await using var pgBadSan = await fixture.StartEmptyTlsPostgresContainerAsync(
                tBadSan,
                MultiTenantPostgreSqlFixture.CaAuthorityKind.Common,
                customDnsSans: ["wrong-host.invalid"],
                includeLoopbackIpSan: false,
                cancellationToken: ct);
            var keyBadSan = RandomNumberGenerator.GetBytes(32);
            var fpBadSan = ClinicalEncryptionKeyFingerprint.Compute(tBadSan, 1, keyBadSan);
            File.WriteAllText(Path.Combine(connectionsDir, $"{tBadSan:D}.connection"), pgBadSan.RequireConnectionString);
            File.WriteAllText(Path.Combine(keysDir, $"{tBadSan:D}.v1.key"), Convert.ToBase64String(keyBadSan));

            // 3. Legacy CA container
            var tLegacy = Guid.CreateVersion7();
            await using var pgLegacy = await fixture.StartEmptyTlsPostgresContainerAsync(
                tLegacy,
                MultiTenantPostgreSqlFixture.CaAuthorityKind.Legacy,
                cancellationToken: ct);
            var keyLegacy = RandomNumberGenerator.GetBytes(32);
            var fpLegacy = ClinicalEncryptionKeyFingerprint.Compute(tLegacy, 1, keyLegacy);
            File.WriteAllText(Path.Combine(connectionsDir, $"{tLegacy:D}.connection"), pgLegacy.RequireConnectionString);
            File.WriteAllText(Path.Combine(keysDir, $"{tLegacy:D}.v1.key"), Convert.ToBase64String(keyLegacy));

            // 4. General empty DB for schema/partial/recovery/missing-file tests
            var tGeneral = Guid.CreateVersion7();
            await using var pgGeneral = await fixture.StartEmptyTlsPostgresContainerAsync(
                tGeneral,
                MultiTenantPostgreSqlFixture.CaAuthorityKind.Common,
                cancellationToken: ct);
            var keyGeneral = RandomNumberGenerator.GetBytes(32);
            var fpGeneral = ClinicalEncryptionKeyFingerprint.Compute(tGeneral, 1, keyGeneral);
            File.WriteAllText(Path.Combine(keysDir, $"{tGeneral:D}.v1.key"), Convert.ToBase64String(keyGeneral));

            // Unprojected connection file -> TransientUnavailable (CLINICAL_CONNECTION_FILE_NOT_PROJECTED)
            var allowMap = new Dictionary<Guid, (string Host, int Port)>
            {
                [tUntrusted] = (pgUntrusted.Host, pgUntrusted.Port),
                [tBadSan] = (pgBadSan.Host, pgBadSan.Port),
                [tLegacy] = (pgLegacy.Host, pgLegacy.Port),
                [tGeneral] = (pgGeneral.Host, pgGeneral.Port)
            };

            using var provider = fixture.BuildServiceProvider(connectionsDir, keysDir, trustDirectory: trustDir, destinationAllowList: allowMap);
            await using var scope = provider.CreateAsyncScope();
            var handler = scope.ServiceProvider.GetRequiredService<EnsureClinicalTenantReadyHandler>();

            var opGeneral = Guid.CreateVersion7();
            var infraGeneral = $"saas-tenant-databases/pg-{tGeneral:N}@uid-gen";
            var cmdGeneral = new EnsureClinicalTenantReadyCommand(tGeneral, opGeneral, opGeneral.ToString("D"), infraGeneral, 1, fpGeneral);

            var unprojectedEx = await Assert.ThrowsAsync<ClinicalApplicationException>(() => handler.HandleAsync(cmdGeneral, ct));
            Assert.Equal("CLINICAL_CONNECTION_FILE_NOT_PROJECTED", unprojectedEx.StableErrorCode);

            // Untrusted CA fails VerifyFull
            var opUntrusted = Guid.CreateVersion7();
            var untrustedEx = await Assert.ThrowsAsync<ClinicalApplicationException>(() =>
                handler.HandleAsync(
                    new EnsureClinicalTenantReadyCommand(
                        tUntrusted,
                        opUntrusted,
                        opUntrusted.ToString("D"),
                        $"saas-tenant-databases/pg-{tUntrusted:N}@uid-untrusted",
                        1,
                        fpUntrusted),
                    ct));
            Assert.Equal("CLINICAL_POSTGRES_TLS_FAILED", untrustedEx.StableErrorCode);

            // Bad SAN/hostname fails VerifyFull
            var opBadSan = Guid.CreateVersion7();
            var badSanEx = await Assert.ThrowsAsync<ClinicalApplicationException>(() =>
                handler.HandleAsync(
                    new EnsureClinicalTenantReadyCommand(
                        tBadSan,
                        opBadSan,
                        opBadSan.ToString("D"),
                        $"saas-tenant-databases/pg-{tBadSan:N}@uid-badsan",
                        1,
                        fpBadSan),
                    ct));
            Assert.Equal("CLINICAL_POSTGRES_TLS_FAILED", badSanEx.StableErrorCode);

            // Legacy CA fails without explicit exception, succeeds when configured for exact tenant/host/infraRef
            var opLegacy = Guid.CreateVersion7();
            var infraLegacy = $"saas-tenant-databases/pg-{tLegacy:N}@uid-legacy";
            var legacyRejectedEx = await Assert.ThrowsAsync<ClinicalApplicationException>(() =>
                handler.HandleAsync(
                    new EnsureClinicalTenantReadyCommand(tLegacy, opLegacy, opLegacy.ToString("D"), infraLegacy, 1, fpLegacy),
                    ct));
            Assert.Equal("CLINICAL_POSTGRES_TLS_FAILED", legacyRejectedEx.StableErrorCode);

            // Configure LegacyLabException specifically for tLegacy + pgLegacy.Host + infraLegacy
            var legacyConfig = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    [$"{TenantDatabasesOptions.SectionName}:{nameof(TenantDatabasesOptions.SecretsDirectory)}"] = connectionsDir,
                    [$"{TenantDatabasesOptions.SectionName}:{nameof(TenantDatabasesOptions.TrustDirectory)}"] = trustDir,
                    [$"{TenantDatabasesOptions.SectionName}:{nameof(TenantDatabasesOptions.AllowedPort)}"] = "0",
                    [$"{TenantDatabasesOptions.SectionName}:LegacyLabException:Enabled"] = "true",
                    [$"{TenantDatabasesOptions.SectionName}:LegacyLabException:TenantId"] = tLegacy.ToString("D"),
                    [$"{TenantDatabasesOptions.SectionName}:LegacyLabException:ExpectedHost"] = pgLegacy.Host,
                    [$"{TenantDatabasesOptions.SectionName}:LegacyLabException:ExpectedInfrastructureResourceRef"] = infraLegacy,
                    [$"{TenantEncryptionOptions.SectionName}:{nameof(TenantEncryptionOptions.KeysDirectory)}"] = keysDir
                })
                .Build();
            var legacyServices = new ServiceCollection();
            legacyServices.AddLogging();
            legacyServices.AddClinicalCore(legacyConfig);
            legacyServices.AddSingleton<ITenantDestinationPolicy>(new FixedDestinationPolicy(tLegacy, pgLegacy.Host, pgLegacy.Port));
            await using (var legacyProvider = legacyServices.BuildServiceProvider())
            await using (var legacyScope = legacyProvider.CreateAsyncScope())
            {
                var legacyHandler = legacyScope.ServiceProvider.GetRequiredService<EnsureClinicalTenantReadyHandler>();
                var legacyOk = await legacyHandler.HandleAsync(
                    new EnsureClinicalTenantReadyCommand(tLegacy, opLegacy, opLegacy.ToString("D"), infraLegacy, 1, fpLegacy),
                    ct);
                Assert.Equal(infraLegacy, legacyOk.InfrastructureResourceRef);

                // Wrong infraRef against legacy exception is rejected
                var wrongInfraLegacy = $"saas-tenant-databases/pg-{tLegacy:N}@uid-other";
                var wrongInfraEx = await Assert.ThrowsAsync<ClinicalApplicationException>(() =>
                    legacyHandler.HandleAsync(
                        new EnsureClinicalTenantReadyCommand(tLegacy, opLegacy, opLegacy.ToString("D"), wrongInfraLegacy, 1, fpLegacy),
                        ct));
                Assert.Equal(ClinicalErrorCode.TenantIdentityMismatch, wrongInfraEx.ErrorCode);
            }

            // C03-AC06: Swapped empty database connection pointing tGeneral at pgUntrusted or wrong port fails BEFORE creating tables
            var swappedEmptyTarget = Guid.CreateVersion7();
            await using var pgSwappedEmpty = await fixture.StartEmptyTlsPostgresContainerAsync(
                swappedEmptyTarget,
                MultiTenantPostgreSqlFixture.CaAuthorityKind.Common,
                cancellationToken: ct);
            File.WriteAllText(Path.Combine(connectionsDir, $"{tGeneral:D}.connection"), pgSwappedEmpty.RequireConnectionString);

            var swappedEx = await Assert.ThrowsAsync<ClinicalApplicationException>(() => handler.HandleAsync(cmdGeneral, ct));
            Assert.Equal(ClinicalErrorCode.TenantIdentityMismatch, swappedEx.ErrorCode);
            Assert.Equal(0, await CountUserTablesAsync(pgSwappedEmpty.VerifyFullConnectionString, ct));

            // Write real connection for tGeneral and test pre-cancelled request
            File.WriteAllText(Path.Combine(connectionsDir, $"{tGeneral:D}.connection"), pgGeneral.RequireConnectionString);
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => handler.HandleAsync(cmdGeneral, cts.Token));
                Assert.Equal(0, await CountUserTablesAsync(pgGeneral.VerifyFullConnectionString, ct));
            }

            // Atomic partial failure during initial binding (trigger on clinical.tenant_metadata? No, table doesn't exist before migration; use event trigger or wrong key fingerprint first, AND simulate partial schema with unknown table!)
            // First: key fingerprint mismatch before touching DB leaves 0 tables
            var wrongFp = (byte[])fpGeneral.Clone();
            wrongFp[0] ^= 0xFF;
            var fpMismatchEx = await Assert.ThrowsAsync<ClinicalApplicationException>(() =>
                handler.HandleAsync(new EnsureClinicalTenantReadyCommand(tGeneral, opGeneral, opGeneral.ToString("D"), infraGeneral, 1, wrongFp), ct));
            Assert.Equal("CLINICAL_KEY_FINGERPRINT_MISMATCH", fpMismatchEx.StableErrorCode);
            Assert.Equal(0, await CountUserTablesAsync(pgGeneral.VerifyFullConnectionString, ct));

            // Second: deterministic partial failure mid-migration via PostgreSQL event trigger rolls back all DDL atomically, and retry succeeds
            await pgGeneral.Container.ExecAsync(
                [
                    "su", "-", "postgres", "-c",
                    "psql -v ON_ERROR_STOP=1 -d clinical -c \"CREATE OR REPLACE FUNCTION fail_on_clinical_ddl() RETURNS event_trigger AS \\$\\$ BEGIN RAISE EXCEPTION 'SYNTH_PARTIAL_MIGRATION_FAILURE' USING ERRCODE = 'P0001'; END; \\$\\$ LANGUAGE plpgsql; CREATE EVENT TRIGGER trg_fail_clinical_ddl ON ddl_command_end WHEN TAG IN ('CREATE TABLE') EXECUTE FUNCTION fail_on_clinical_ddl();\""
                ],
                ct);

            var atomicFailEx = await Assert.ThrowsAsync<ClinicalApplicationException>(() => handler.HandleAsync(cmdGeneral, ct));
            Assert.Equal(ClinicalErrorCode.PersistenceFailure, atomicFailEx.ErrorCode);
            Assert.Equal(0, await CountUserTablesAsync(pgGeneral.VerifyFullConnectionString, ct));

            await pgGeneral.Container.ExecAsync(
                [
                    "su", "-", "postgres", "-c",
                    "psql -v ON_ERROR_STOP=1 -d clinical -c \"DROP EVENT TRIGGER IF EXISTS trg_fail_clinical_ddl; DROP FUNCTION IF EXISTS fail_on_clinical_ddl();\""
                ],
                ct);

            // Third: partial unattributable schema (clinical schema with patients table and no tenant_metadata)
            await pgGeneral.Container.ExecAsync(
                [
                    "env", $"PGPASSWORD={pgGeneral.Password}",
                    "psql", "host=127.0.0.1 port=5432 dbname=clinical user=clinical_owner sslmode=require",
                    "-c", "CREATE SCHEMA clinical; CREATE TABLE clinical.patients (id uuid primary key);"
                ],
                ct);
            var partialEx = await Assert.ThrowsAsync<ClinicalApplicationException>(() => handler.HandleAsync(cmdGeneral, ct));
            Assert.Equal("CLINICAL_PARTIAL_PREPARATION_STATE", partialEx.StableErrorCode);
            // Table must NOT have been dropped automatically
            Assert.Equal(1, await CountUserTablesAsync(pgGeneral.VerifyFullConnectionString, ct));

            // Clean up partial test table and test unknown schema rejection
            await pgGeneral.Container.ExecAsync(
                [
                    "env", $"PGPASSWORD={pgGeneral.Password}",
                    "psql", "host=127.0.0.1 port=5432 dbname=clinical user=clinical_owner sslmode=require",
                    "-c", "DROP SCHEMA clinical CASCADE; CREATE TABLE public.unknown_stranger (id int);"
                ],
                ct);
            var unknownSchemaEx = await Assert.ThrowsAsync<ClinicalApplicationException>(() => handler.HandleAsync(cmdGeneral, ct));
            Assert.Equal("CLINICAL_UNKNOWN_DATABASE_SCHEMA", unknownSchemaEx.StableErrorCode);

            // Drop stranger table, prepare cleanly, then verify incomplete metadata rejection on Tenant1 DB with nulled columns
            await pgGeneral.Container.ExecAsync(
                [
                    "env", $"PGPASSWORD={pgGeneral.Password}",
                    "psql", "host=127.0.0.1 port=5432 dbname=clinical user=clinical_owner sslmode=require",
                    "-c", "DROP TABLE public.unknown_stranger;"
                ],
                ct);
            var ok = await handler.HandleAsync(cmdGeneral, ct);
            Assert.Equal(tGeneral, ok.TenantId);

            // Force incomplete metadata (all 5 new columns NULL per ck_tenant_metadata_evidence_coherence) and ensure preparer & ordinary session reject without adopting
            await using (var conn = new NpgsqlConnection(pgGeneral.VerifyFullConnectionString))
            {
                await conn.OpenAsync(ct);
                await using var cmd = new NpgsqlCommand(
                    """
                    UPDATE clinical.tenant_metadata
                    SET infrastructure_resource_ref = NULL,
                        initial_provisioning_operation_id = NULL,
                        initial_provisioning_request_id = NULL,
                        encryption_key_version = NULL,
                        encryption_key_fingerprint = NULL;
                    """,
                    conn);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            var incompleteEx = await Assert.ThrowsAsync<ClinicalApplicationException>(() => handler.HandleAsync(cmdGeneral, ct));
            Assert.Equal("CLINICAL_TENANT_METADATA_INCOMPLETE", incompleteEx.StableErrorCode);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task TenantPreparation_RejectsUnknownFutureAndOutOfOrderMigrationHistory_PreservingDataAndMetadata()
    {
        var ct = TestContext.Current.CancellationToken;
        var tenantId = Guid.CreateVersion7();
        await using var pg = await fixture.StartEmptyTlsPostgresContainerAsync(tenantId, cancellationToken: ct);

        var tempDir = Path.Combine(Path.GetTempPath(), $"clinical-mig-compat-{Guid.NewGuid():N}");
        var connectionsDir = Path.Combine(tempDir, "connections");
        var keysDir = Path.Combine(tempDir, "keys");
        Directory.CreateDirectory(connectionsDir);
        Directory.CreateDirectory(keysDir);

        try
        {
            var keyBytes = RandomNumberGenerator.GetBytes(32);
            var fp = ClinicalEncryptionKeyFingerprint.Compute(tenantId, 1, keyBytes);
            File.WriteAllText(Path.Combine(connectionsDir, $"{tenantId:D}.connection"), pg.RequireConnectionString);
            File.WriteAllText(Path.Combine(keysDir, $"{tenantId:D}.v1.key"), Convert.ToBase64String(keyBytes));

            var allowMap = new Dictionary<Guid, (string Host, int Port)> { [tenantId] = (pg.Host, pg.Port) };
            using var provider = fixture.BuildServiceProvider(connectionsDir, keysDir, destinationAllowList: allowMap);

            var opId = Guid.CreateVersion7();
            var infraRef = $"saas-tenant-databases/pg-{tenantId:N}@uid-compat-001";
            var cmd = new EnsureClinicalTenantReadyCommand(tenantId, opId, opId.ToString("D"), infraRef, 1, fp);

            await using (var scope = provider.CreateAsyncScope())
            {
                var handler = scope.ServiceProvider.GetRequiredService<EnsureClinicalTenantReadyHandler>();
                var ready = await handler.HandleAsync(cmd, ct);
                Assert.Contains("AddEncounterAppointmentUniqueness", ready.MigrationVersion, StringComparison.Ordinal);
            }

            Guid patientId;
            await using (var writeScope = provider.CreateAsyncScope())
            {
                var register = writeScope.ServiceProvider.GetRequiredService<RegisterPatientHandler>();
                var created = await register.HandleAsync(
                    new TenantExecutionContext(tenantId, ActorId),
                    new RegisterPatientCommand("Helena", "Vega", null, new DateOnly(1992, 6, 15), Curp: "VEGH920615MDFRRL02"),
                    ct);
                patientId = created.PatientId;
            }

            DateTimeOffset initialTimestamp;
            await using (var dbCheck = fixture.CreateDbContext(pg.VerifyFullConnectionString))
            {
                var meta = await dbCheck.TenantMetadata.SingleAsync(ct);
                initialTimestamp = meta.InitializedAtUtc;
            }

            // Inject unknown / future migration into history table
            await using (var conn = new NpgsqlConnection(pg.VerifyFullConnectionString))
            {
                await conn.OpenAsync(ct);
                await using var insertCmd = new NpgsqlCommand(
                    """
                    INSERT INTO clinical."__ef_migrations_history" ("MigrationId", "ProductVersion")
                    VALUES ('20991231235959_FutureUnknownClinicalSchema', '10.0.0');
                    """,
                    conn);
                await insertCmd.ExecuteNonQueryAsync(ct);
            }

            await using (var scope = provider.CreateAsyncScope())
            {
                var handler = scope.ServiceProvider.GetRequiredService<EnsureClinicalTenantReadyHandler>();
                var futureEx = await Assert.ThrowsAsync<ClinicalApplicationException>(() => handler.HandleAsync(cmd, ct));
                Assert.Equal(ClinicalErrorCode.PreconditionFailed, futureEx.ErrorCode);
                Assert.Equal("CLINICAL_INCOMPATIBLE_MIGRATION_HISTORY", futureEx.StableErrorCode);

                var rpcEx = ClinicalGrpcStatusMapper.ToRpcException(futureEx, NullLogger.Instance, ct);
                Assert.Equal(StatusCode.FailedPrecondition, rpcEx.StatusCode);
            }

            // Remove future row, delete initial migration so remaining prefix is out-of-order/gapped
            await using (var conn = new NpgsqlConnection(pg.VerifyFullConnectionString))
            {
                await conn.OpenAsync(ct);
                await using var tamperCmd = new NpgsqlCommand(
                    """
                    DELETE FROM clinical."__ef_migrations_history"
                    WHERE "MigrationId" IN ('20991231235959_FutureUnknownClinicalSchema', '20261129043333_InitialClinicalSchema');
                    """,
                    conn);
                await tamperCmd.ExecuteNonQueryAsync(ct);
            }

            await using (var scope = provider.CreateAsyncScope())
            {
                var handler = scope.ServiceProvider.GetRequiredService<EnsureClinicalTenantReadyHandler>();
                var incompatibleEx = await Assert.ThrowsAsync<ClinicalApplicationException>(() => handler.HandleAsync(cmd, ct));
                Assert.Equal(ClinicalErrorCode.PreconditionFailed, incompatibleEx.ErrorCode);
                Assert.Equal("CLINICAL_INCOMPATIBLE_MIGRATION_HISTORY", incompatibleEx.StableErrorCode);
            }

            // Confirm MigrateAsync did NOT run on the incompatible DB, metadata remained untouched, and clinical data is intact
            await using (var dbVerify = fixture.CreateDbContext(pg.VerifyFullConnectionString))
            {
                var appliedAfter = (await dbVerify.Database.GetAppliedMigrationsAsync(ct)).ToArray();
                Assert.Equal(
                    [
                        "20261129072208_ExtendTenantMetadataForPreparation",
                        "20261201225345_AddPrimaryAssignmentsAndAudit",
                        "20261202055052_AddClinicalCareModel",
                        "20261202073312_AddEncounterAppointmentUniqueness"
                    ],
                    appliedAfter);

                var metaAfter = await dbVerify.TenantMetadata.SingleAsync(ct);
                Assert.Equal(initialTimestamp, metaAfter.InitializedAtUtc);
                Assert.Equal(tenantId, metaAfter.TenantId);
                Assert.Equal(infraRef, metaAfter.InfrastructureResourceRef);
                Assert.Equal(opId, metaAfter.InitialProvisioningOperationId);
                Assert.Equal(fp, metaAfter.EncryptionKeyFingerprint);
            }

            await using (var readScope = provider.CreateAsyncScope())
            {
                var getPatient = readScope.ServiceProvider.GetRequiredService<Application.Features.Patients.GetPatient.GetPatientHandler>();
                var loaded = await getPatient.GetByIdAsync(new TenantExecutionContext(tenantId, ActorId), patientId, ct);
                Assert.NotNull(loaded);
                Assert.Equal("VEGH920615MDFRRL02", loaded.Curp);
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static async Task<int> CountUserTablesAsync(string verifyFullConnStr, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(verifyFullConnStr);
        await conn.OpenAsync(ct);
        const string sql = """
            SELECT COUNT(*)
            FROM information_schema.tables
            WHERE table_schema NOT IN ('pg_catalog', 'information_schema')
              AND table_type = 'BASE TABLE';
            """;
        await using var cmd = new NpgsqlCommand(sql, conn);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
    }

    private static async Task<GrpcServerHandle> StartGrpcTestServerAsync(
        string workDir,
        string connectionsDir,
        string keysDir,
        string trustDir,
        IReadOnlyDictionary<Guid, (string Host, int Port)> allowedDestinations,
        ILoggerProvider loggerProvider,
        CancellationToken ct)
    {
        using var caKey = RSA.Create(2048);
        var caReq = new CertificateRequest("CN=clinical-grpc-test-ca", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        caReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        caReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        var now = DateTimeOffset.UtcNow;
        using var caCert = caReq.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(5));

        var (serverCertPem, serverKeyPem) = MultiTenantPostgreSqlFixture.CreateSignedServerCertificate(
            "localhost",
            caCert,
            caKey,
            ["localhost"],
            [IPAddress.Loopback]);

        var certPath = Path.Combine(workDir, "grpc-tls.crt");
        var keyPath = Path.Combine(workDir, "grpc-tls.key");
        File.WriteAllText(certPath, serverCertPem);
        File.WriteAllText(keyPath, serverKeyPem);

        var serviceKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var httpPort = GetAvailableLoopbackPort();
        var grpcPort = GetAvailableLoopbackPort();

        var grpcOptions = new InternalGrpcOptions
        {
            Enabled = true,
            Port = grpcPort,
            BindAddress = IPAddress.Loopback.ToString(),
            ServerCertificatePath = certPath,
            ServerPrivateKeyPath = keyPath,
            InternalServiceKey = serviceKey
        };

        var grpcMaterial = grpcOptions.ValidateAndLoadMaterial();

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"{TenantDatabasesOptions.SectionName}:{nameof(TenantDatabasesOptions.SecretsDirectory)}"] = connectionsDir,
                [$"{TenantDatabasesOptions.SectionName}:{nameof(TenantDatabasesOptions.TrustDirectory)}"] = trustDir,
                [$"{TenantDatabasesOptions.SectionName}:{nameof(TenantDatabasesOptions.AllowedPort)}"] = "0",
                [$"{TenantEncryptionOptions.SectionName}:{nameof(TenantEncryptionOptions.KeysDirectory)}"] = keysDir
            })
            .Build();

        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Information);
        builder.Logging.AddProvider(loggerProvider);
        builder.Services.AddClinicalCore(config);
        builder.Services.AddSingleton<ITenantDestinationPolicy>(new DynamicDestinationPolicy(allowedDestinations));
        builder.Services.AddSingleton(grpcMaterial);
        builder.Services.AddSingleton(new InternalServiceKeyAuthenticator(grpcMaterial.InternalServiceKeyBytes));
        builder.Services.AddGrpc();

        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Listen(IPAddress.Loopback, httpPort, l => l.Protocols = HttpProtocols.Http1);
            kestrel.Listen(grpcMaterial.BindAddress, grpcMaterial.Port, l =>
            {
                l.Protocols = HttpProtocols.Http2;
                l.UseHttps(grpcMaterial.ServerCertificate);
            });
        });

        var app = builder.Build();
        app.MapGrpcService<ClinicalProvisioningGrpcService>();
        await app.StartAsync(ct);

        var publicCa = X509CertificateLoader.LoadCertificate(caCert.RawData);
        return new GrpcServerHandle(app, $"https://127.0.0.1:{grpcPort}", publicCa, serviceKey);
    }

    private static GrpcChannel CreateTrustedGrpcChannel(string address, X509Certificate2 trustedCa)
    {
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, cert, _, errors) =>
            {
                if (cert is null)
                {
                    return false;
                }

                if (errors == SslPolicyErrors.None)
                {
                    return true;
                }

                if (errors != SslPolicyErrors.RemoteCertificateChainErrors)
                {
                    return false;
                }

                using var chain = new X509Chain();
                chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                chain.ChainPolicy.CustomTrustStore.Add(trustedCa);
                chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                using var serverLeaf = X509CertificateLoader.LoadCertificate(cert.GetRawCertData());
                return chain.Build(serverLeaf);
            }
        };

        return GrpcChannel.ForAddress(address, new GrpcChannelOptions { HttpHandler = handler, DisposeHttpClient = true });
    }

    private static int GetAvailableLoopbackPort()
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "Saas.Clinical.sln")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new InvalidOperationException("Repository root not found.");
    }

    private sealed class GrpcServerHandle(
        WebApplication app,
        string address,
        X509Certificate2 caCertificate,
        string serviceKey) : IAsyncDisposable
    {
        public string Address { get; } = address;
        public X509Certificate2 CaCertificate { get; } = caCertificate;
        public string ServiceKey { get; } = serviceKey;

        public Metadata ValidMetadata() => new() { { "x-internal-service-key", ServiceKey } };

        public async ValueTask DisposeAsync()
        {
            await app.StopAsync();
            await app.DisposeAsync();
            CaCertificate.Dispose();
        }
    }

    private sealed class DynamicDestinationPolicy(IReadOnlyDictionary<Guid, (string Host, int Port)> allowed)
        : ITenantDestinationPolicy
    {
        public void ValidateDestination(Guid tenantId, string host, int port, InfrastructureResourceReference? expectedInfrastructureRef)
        {
            if (allowed.TryGetValue(tenantId, out var expected)
                && string.Equals(expected.Host, host.Trim(), StringComparison.OrdinalIgnoreCase)
                && expected.Port == port)
            {
                return;
            }

            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantIdentityMismatch,
                "Target database host or port mismatch.",
                "CLINICAL_DESTINATION_HOST_MISMATCH");
        }
    }

    private sealed class FixedDestinationPolicy(Guid expectedTenantId, string expectedHost, int expectedPort)
        : ITenantDestinationPolicy
    {
        public void ValidateDestination(Guid tenantId, string host, int port, InfrastructureResourceReference? expectedInfrastructureRef)
        {
            if (tenantId != expectedTenantId
                || !string.Equals(expectedHost, host.Trim(), StringComparison.OrdinalIgnoreCase)
                || port != expectedPort)
            {
                throw new ClinicalApplicationException(
                    ClinicalErrorCode.TenantIdentityMismatch,
                    "Destination mismatch.",
                    "CLINICAL_DESTINATION_HOST_MISMATCH");
            }
        }
    }

    private sealed record CapturedLogEntry(LogLevel LogLevel, string Message, Exception? Exception);

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<CapturedLogEntry> _entries = new();

        public IReadOnlyList<CapturedLogEntry> Entries => _entries.ToArray();

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(_entries);

        public string DumpMessages() => string.Join("\n", _entries.Select(e => e.Message));

        public void Dispose()
        {
        }

        private sealed class CapturingLogger(ConcurrentQueue<CapturedLogEntry> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                entries.Enqueue(new CapturedLogEntry(logLevel, formatter(state, exception), exception));
            }
        }
    }
}
