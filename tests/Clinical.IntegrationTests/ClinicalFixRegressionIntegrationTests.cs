#pragma warning disable xUnit1051
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Clinical.Api.Auth;
using Clinical.Api.Endpoints;
using Clinical.Application.Common;
using Clinical.Application.Features.Patients.GetPatient;
using Clinical.Application.Features.Patients.RegisterPatient;
using Clinical.Application.Features.Tenants.EnsureClinicalTenantReady;
using Clinical.Domain.Patients;
using Clinical.Infrastructure.Multitenancy;
using Clinical.Infrastructure.Persistence;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Saas.Contracts.IdentityDirectory.V1;
using Saas.Contracts.PlatformIdentity.V1;
using Xunit;

namespace Clinical.IntegrationTests;

[Collection(MultiTenantPostgreSqlCollection.CollectionName)]
public sealed class ClinicalFixRegressionIntegrationTests : IAsyncLifetime
{
    private readonly MultiTenantPostgreSqlFixture _pgFixture;
    private readonly string _tempDir;
    private readonly RSA _jwtPrivateKey;
    private readonly string _jwtPublicKeyPem;
    private readonly string _platformKey;
    private readonly string _identityKey;
    private readonly string _platformKeyFile;
    private readonly string _identityKeyFile;
    private readonly string _grpcCaPath;

    private WebApplication? _platformApp;
    private WebApplication? _identityApp;
    private string _platformAddress = string.Empty;
    private string _identityAddress = string.Empty;

    private readonly FakePlatformState _platformState = new();
    private readonly FakeIdentityState _identityState = new();

    public ClinicalFixRegressionIntegrationTests(MultiTenantPostgreSqlFixture pgFixture)
    {
        _pgFixture = pgFixture;
        _tempDir = Path.Combine(Path.GetTempPath(), $"clinical-c04fix-it-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        _jwtPrivateKey = RSA.Create(2048);
        _jwtPublicKeyPem = _jwtPrivateKey.ExportSubjectPublicKeyInfoPem();

        _platformKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
        _identityKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(40))
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');

        _platformKeyFile = Path.Combine(_tempDir, "platform-internal.key");
        _identityKeyFile = Path.Combine(_tempDir, "identity-internal.key");
        File.WriteAllText(_platformKeyFile, _platformKey);
        File.WriteAllText(_identityKeyFile, _identityKey);

        _grpcCaPath = Path.Combine(_tempDir, "grpc-ca.crt");
    }

    public async ValueTask InitializeAsync()
    {
        var (caCert, caKey) = CreateCa("CN=clinical-fix-grpc-ca");
        File.WriteAllText(_grpcCaPath, caCert.ExportCertificatePem());

        using var serverCert = CreateServerCert("localhost", caCert, caKey);
        var serverPfx = X509CertificateLoader.LoadPkcs12(serverCert.Export(X509ContentType.Pkcs12), null);

        _platformState.ExpectedServiceKey = _platformKey;
        _identityState.ExpectedServiceKey = _identityKey;

        (_platformApp, _platformAddress) = await StartGrpcServerAsync(
            serverPfx,
            services =>
            {
                services.AddSingleton(_platformState);
                services.AddGrpc();
            },
            app => app.MapGrpcService<FakeTenantAccessGrpcService>());

        (_identityApp, _identityAddress) = await StartGrpcServerAsync(
            serverPfx,
            services =>
            {
                services.AddSingleton(_identityState);
                services.AddGrpc();
            },
            app => app.MapGrpcService<FakeIdentityDirectoryGrpcService>());

        caKey.Dispose();
        caCert.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        if (_platformApp is not null)
        {
            await _platformApp.DisposeAsync();
        }

        if (_identityApp is not null)
        {
            await _identityApp.DisposeAsync();
        }

        _jwtPrivateKey.Dispose();

        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task StartupJwtValidation_FailsFastOnInvalidConfig_AndAllowsTechnicalModeWhenDisabled()
    {
        // 1. AuthenticationEnabled=true with empty key -> fails fast at startup
        await using (var missingKeyFactory = CreateApiFactory(authEnabled: true, publicKeyOverride: string.Empty))
        {
            Assert.Throws<InvalidOperationException>(() => missingKeyFactory.CreateClient());
        }

        // 2. PRIVATE KEY provided -> fails fast at startup
        await using (var privateKeyFactory = CreateApiFactory(authEnabled: true, publicKeyOverride: _jwtPrivateKey.ExportPkcs8PrivateKeyPem()))
        {
            Assert.Throws<InvalidOperationException>(() => privateKeyFactory.CreateClient());
        }

        // 3. < 2048-bit RSA key -> fails fast at startup
        using var smallRsa = RSA.Create(1024);
        await using (var smallKeyFactory = CreateApiFactory(authEnabled: true, publicKeyOverride: smallRsa.ExportSubjectPublicKeyInfoPem()))
        {
            Assert.Throws<InvalidOperationException>(() => smallKeyFactory.CreateClient());
        }

        // 4. Corrupt PEM -> fails fast at startup
        await using (var corruptFactory = CreateApiFactory(authEnabled: true, publicKeyOverride: "-----BEGIN PUBLIC KEY-----\nINVALID\n-----END PUBLIC KEY-----"))
        {
            Assert.ThrowsAny<Exception>(() => corruptFactory.CreateClient());
        }

        // 5. AuthenticationEnabled=false with no key -> boots cleanly, health 200, protected routes 401
        await using var techFactory = CreateApiFactory(authEnabled: false, publicKeyOverride: string.Empty);
        using var techClient = techFactory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await techClient.GetAsync("/health/live")).StatusCode);
        var validJwt = MintJwt(_pgFixture.Tenant1Id, Guid.NewGuid(), "ADMIN_CLINICA");
        using var protectedReq = AuthedJson(HttpMethod.Post, "/v1/patients/search", validJwt, new SearchPatientsHttpRequest("Maria"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await techClient.SendAsync(protectedReq)).StatusCode);
    }

    [Fact]
    public async Task AuthenticationDisabled_WithValidPublicKeyAndAuthorizedTenant_RejectsWith401WithoutExecutingBusinessOperation()
    {
        await _pgFixture.ResetClinicalDataAsync();

        var t1 = _pgFixture.Tenant1Id;
        var admin1 = Guid.NewGuid();
        SeedActive(t1, admin1, OrganizationalRole.AdminClinica, canRegister: true, canAssignInitial: true);
        var validJwt = MintJwt(t1, admin1, "ADMIN_CLINICA");

        // 1. AuthenticationEnabled=false EVEN WITH valid RSA public key + valid JWT + active tenant/account -> 401 and no DB write
        await using (var disabledFactory = CreateApiFactory(authEnabled: false, publicKeyOverride: _jwtPublicKeyPem))
        {
            using var client = disabledFactory.CreateClient();
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);

            using var req = AuthedJson(
                HttpMethod.Post,
                "/v1/patients",
                validJwt,
                new RegisterPatientHttpRequest("NoDebe", "Guardarse", null, new DateOnly(1990, 1, 1)));
            var resp = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);

            await using var db = _pgFixture.CreateDbContext(_pgFixture.Tenant1ConnectionString);
            Assert.Equal(0, await db.Patients.CountAsync());
        }

        // 2. AuthenticationEnabled=true with the exact same key, JWT, tenant and account -> succeeds (201 Created)
        await using (var enabledFactory = CreateApiFactory(authEnabled: true, publicKeyOverride: _jwtPublicKeyPem))
        {
            using var client = enabledFactory.CreateClient();
            using var req = AuthedJson(
                HttpMethod.Post,
                "/v1/patients",
                validJwt,
                new RegisterPatientHttpRequest("SiDebe", "Guardarse", null, new DateOnly(1990, 1, 1)));
            var resp = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
        }
    }

    [Fact]
    public async Task JwtAndEffectiveAuth_HandlesDuplicateClaimsMalformedTokenInactiveAccountTimeoutAndCancellation()
    {
        var t1 = _pgFixture.Tenant1Id;
        var accId = Guid.NewGuid();
        _platformState.Tenants[t1] = new PlatformTenantState(TenantOperationalState.Activa, true);
        _identityState.Accounts[(t1, accId)] = new IdentityAccountState(
            t1, accId, OrganizationalRole.AdminClinica, Active: false, MustChangePassword: false, true, true, []);

        var logCollector = new InMemoryLoggerProvider();
        await using var factory = CreateApiFactory(platformTimeoutSeconds: 1, identityTimeoutSeconds: 1, extraLoggerProvider: logCollector);
        using var client = factory.CreateClient();

        // 1. Malformed Bearer token -> 401
        using (var req = AuthedJson(HttpMethod.Post, "/v1/patients/search", "not.a.jwt", new SearchPatientsHttpRequest("Maria")))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(req)).StatusCode);
        }

        // 2. Duplicate role claim -> 401
        var dupRoleJwt = MintJwtWithClaims(new Dictionary<string, object>
        {
            ["sub"] = accId.ToString("D"),
            ["tenant_id"] = t1.ToString("D"),
            ["role"] = new[] { "ADMIN_CLINICA", "ESPECIALISTA" }
        });
        using (var req = AuthedJson(HttpMethod.Post, "/v1/patients/search", dupRoleJwt, new SearchPatientsHttpRequest("Maria")))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(req)).StatusCode);
        }

        // 3. Inactive account (active=false) -> 403
        var jwt = MintJwt(t1, accId, "ADMIN_CLINICA");
        using (var req = AuthedJson(HttpMethod.Post, "/v1/patients/search", jwt, new SearchPatientsHttpRequest("Maria")))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(req)).StatusCode);
        }

        // 4. Real gRPC deadline timeout -> 503
        _identityState.Accounts[(t1, accId)] = new IdentityAccountState(
            t1, accId, OrganizationalRole.AdminClinica, Active: true, MustChangePassword: false, true, true, []);
        _platformState.Delay = TimeSpan.FromSeconds(3);
        try
        {
            using var req = AuthedJson(HttpMethod.Post, "/v1/patients/search", jwt, new SearchPatientsHttpRequest("Maria"));
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.SendAsync(req)).StatusCode);
        }
        finally
        {
            _platformState.Delay = TimeSpan.Zero;
        }

        // 5. Caller cancellation during gRPC -> OperationCanceledException, NOT 503 and NOT LogError
        _platformState.Delay = TimeSpan.FromSeconds(5);
        logCollector.Entries.Clear();
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
            using var req = AuthedJson(HttpMethod.Post, "/v1/patients/search", jwt, new SearchPatientsHttpRequest("Maria"));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SendAsync(req, cts.Token));
            Assert.DoesNotContain(logCollector.Entries, e => e.Level >= LogLevel.Error && e.Message.Contains("Platform", StringComparison.Ordinal));
        }
        finally
        {
            _platformState.Delay = TimeSpan.Zero;
        }
    }

    [Fact]
    public async Task HttpMatrix_EnforcesPermissionsScopedDuplicatesAndEliminatesExistenceOracles()
    {
        await _pgFixture.ResetClinicalDataAsync();

        var t1 = _pgFixture.Tenant1Id;
        var t2 = _pgFixture.Tenant2Id;
        var admin1 = Guid.NewGuid();
        var admin2 = Guid.NewGuid();
        var specNoReg = Guid.NewGuid();
        var specWithReg = Guid.NewGuid();
        var auxNoReg = Guid.NewGuid();
        var auxWithAssign = Guid.NewGuid();

        SeedActive(t1, admin1, OrganizationalRole.AdminClinica, canRegister: true, canAssignInitial: true);
        SeedActive(t1, specNoReg, OrganizationalRole.Especialista, canRegister: false);
        SeedActive(t1, specWithReg, OrganizationalRole.Especialista, canRegister: true);
        SeedActive(t1, auxNoReg, OrganizationalRole.Auxiliar, canRegister: false, canAssignInitial: false);
        SeedActive(t1, auxWithAssign, OrganizationalRole.Auxiliar, canRegister: true, canAssignInitial: true, linked: [specWithReg]);
        SeedActive(t2, admin2, OrganizationalRole.AdminClinica, canRegister: true, canAssignInitial: true);

        _identityState.Specialists[(t1, specWithReg)] = new IdentitySpecialistInfo(true, "Dra. Ana Vega", "Pediatria");
        _identityState.Specialists[(t1, specNoReg)] = new IdentitySpecialistInfo(true, "Dr. Luis Mora", "Medicina");

        await using var factory = CreateApiFactory();
        using var client = factory.CreateClient();

        var admin1Jwt = MintJwt(t1, admin1, "ADMIN_CLINICA");
        var admin2Jwt = MintJwt(t2, admin2, "ADMIN_CLINICA");
        var specNoRegJwt = MintJwt(t1, specNoReg, "ESPECIALISTA");
        var specWithRegJwt = MintJwt(t1, specWithReg, "ESPECIALISTA");
        var auxNoRegJwt = MintJwt(t1, auxNoReg, "AUXILIAR");
        var auxWithAssignJwt = MintJwt(t1, auxWithAssign, "AUXILIAR");

        // Register a patient as admin1 (not assigned yet, and NOT created by auxWithAssign)
        var regResp = await client.SendAsync(AuthedJson(
            HttpMethod.Post, "/v1/patients", admin1Jwt,
            new RegisterPatientHttpRequest("Elena", "Torres", "Diaz", new DateOnly(1990, 8, 20))));
        Assert.Equal(HttpStatusCode.Created, regResp.StatusCode);
        var created = (await regResp.Content.ReadFromJsonAsync<RegisterPatientHttpResponse>())!;

        // 1. Register patient without can_register_patients -> 403 for both ESPECIALISTA and AUXILIAR
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(AuthedJson(
            HttpMethod.Post, "/v1/patients", specNoRegJwt,
            new RegisterPatientHttpRequest("Test", "Uno", null, new DateOnly(1995, 1, 1))))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(AuthedJson(
            HttpMethod.Post, "/v1/patients", auxNoRegJwt,
            new RegisterPatientHttpRequest("Test", "Dos", null, new DateOnly(1995, 1, 1))))).StatusCode);

        // 2. Duplicate check without can_register_patients -> 403; scoped for specWithReg -> 0 matches
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(AuthedJson(
            HttpMethod.Post, "/v1/patients/duplicate-check", specNoRegJwt,
            new CheckDuplicatePatientsHttpRequest("Elena", "Torres", "Diaz", new DateOnly(1990, 8, 20))))).StatusCode);
        var scopedDupResp = await client.SendAsync(AuthedJson(
            HttpMethod.Post, "/v1/patients/duplicate-check", specWithRegJwt,
            new CheckDuplicatePatientsHttpRequest("Elena", "Torres", "Diaz", new DateOnly(1990, 8, 20))));
        Assert.Equal(HttpStatusCode.OK, scopedDupResp.StatusCode);
        Assert.False((await scopedDupResp.Content.ReadFromJsonAsync<CheckDuplicatePatientsHttpResponse>())!.HasPossibleDuplicates);

        // 3. GET clinical-record header out-of-scope (specWithReg) and cross-tenant (admin2) -> 404
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(AuthedRequest(
            HttpMethod.Get, $"/v1/clinical-records/{created.ClinicalRecordId:D}", specWithRegJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(AuthedRequest(
            HttpMethod.Get, $"/v1/clinical-records/{created.ClinicalRecordId:D}", admin2Jwt))).StatusCode);

        // 4. H-01/H-02 Oracle elimination: existing vs nonexistent record/patient IDs return identical status codes
        var nonExistentId = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(AuthedRequest(
            HttpMethod.Get, $"/v1/clinical-records/{created.ClinicalRecordId:D}/assignment-history", auxWithAssignJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(AuthedRequest(
            HttpMethod.Get, $"/v1/clinical-records/{nonExistentId:D}/assignment-history", auxWithAssignJwt))).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/primary-assignment", specWithRegJwt,
            new AssignPrimarySpecialistHttpRequest(specWithReg)))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{nonExistentId:D}/primary-assignment", specWithRegJwt,
            new AssignPrimarySpecialistHttpRequest(specWithReg)))).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(AuthedJson(
            HttpMethod.Put, $"/v1/patients/{created.PatientId:D}", specWithRegJwt,
            new UpdatePatientAdministrativeHttpRequest(created.ConcurrencyStamp, "Elena", "Torres", "Diaz", new DateOnly(1990, 8, 20))))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(AuthedJson(
            HttpMethod.Put, $"/v1/patients/{nonExistentId:D}", specWithRegJwt,
            new UpdatePatientAdministrativeHttpRequest(created.ConcurrencyStamp, "Elena", "Torres", "Diaz", new DateOnly(1990, 8, 20))))).StatusCode);

        // 5. AUXILIAR trying to assign initial primary on a patient created by admin1 -> 404 (not 403/409)
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/primary-assignment", auxWithAssignJwt,
            new AssignPrimarySpecialistHttpRequest(specWithReg)))).StatusCode);
    }

    [Fact]
    public async Task AuxiliarAndSpecialistValidation_RejectsRevokedPermissionsInactiveCrossTenantAndIncoherentId()
    {
        await _pgFixture.ResetClinicalDataAsync();

        var t1 = _pgFixture.Tenant1Id;
        var t2 = _pgFixture.Tenant2Id;
        var admin1 = Guid.NewGuid();
        var aux1 = Guid.NewGuid();
        var activeSpec = Guid.NewGuid();
        var inactiveSpec = Guid.NewGuid();
        var crossTenantSpec = Guid.NewGuid();
        var incoherentIdSpec = Guid.NewGuid();

        SeedActive(t1, admin1, OrganizationalRole.AdminClinica, canRegister: true, canAssignInitial: true);
        SeedActive(t1, aux1, OrganizationalRole.Auxiliar, canRegister: true, canAssignInitial: true, linked: [activeSpec]);

        _identityState.Specialists[(t1, activeSpec)] = new IdentitySpecialistInfo(true, "Dra. Activa", "General");
        _identityState.Specialists[(t1, inactiveSpec)] = new IdentitySpecialistInfo(false, "Dr. Inactivo", "General");
        _identityState.Specialists[(t1, crossTenantSpec)] = new IdentitySpecialistInfo(true, "Dr. Ajeno", "General", OverrideTenantId: t2);
        _identityState.Specialists[(t1, incoherentIdSpec)] = new IdentitySpecialistInfo(true, "Dr. Incoherente", "General", OverrideSpecialistId: Guid.NewGuid());

        await using var factory = CreateApiFactory();
        using var client = factory.CreateClient();

        var admin1Jwt = MintJwt(t1, admin1, "ADMIN_CLINICA");
        var aux1Jwt = MintJwt(t1, aux1, "AUXILIAR");

        var reg = await client.SendAsync(AuthedJson(
            HttpMethod.Post, "/v1/patients", aux1Jwt,
            new RegisterPatientHttpRequest("Sofia", "Castro", null, new DateOnly(1993, 4, 10))));
        var created = (await reg.Content.ReadFromJsonAsync<RegisterPatientHttpResponse>())!;

        // 1. Inactive specialist -> 409 Conflict
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/primary-assignment", admin1Jwt,
            new AssignPrimarySpecialistHttpRequest(inactiveSpec)))).StatusCode);

        // 2. Specialist from another tenant -> 503 Incoherent response
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/primary-assignment", admin1Jwt,
            new AssignPrimarySpecialistHttpRequest(crossTenantSpec)))).StatusCode);

        // 3. Mismatched SpecialistId returned by Identity -> 503 Incoherent response
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/primary-assignment", admin1Jwt,
            new AssignPrimarySpecialistHttpRequest(incoherentIdSpec)))).StatusCode);

        // 4. Revoked CanAssignInitialPrimary on AUXILIAR -> 403
        _identityState.Accounts[(t1, aux1)] = new IdentityAccountState(
            t1, aux1, OrganizationalRole.Auxiliar, Active: true, MustChangePassword: false, true, CanAssignInitialPrimary: false, [activeSpec]);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/primary-assignment", aux1Jwt,
            new AssignPrimarySpecialistHttpRequest(activeSpec)))).StatusCode);

        // 5. Revoked linked_specialist_ids on AUXILIAR -> 403
        _identityState.Accounts[(t1, aux1)] = new IdentityAccountState(
            t1, aux1, OrganizationalRole.Auxiliar, Active: true, MustChangePassword: false, true, CanAssignInitialPrimary: true, []);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/primary-assignment", aux1Jwt,
            new AssignPrimarySpecialistHttpRequest(activeSpec)))).StatusCode);
    }

    [Fact]
    public async Task H01_DeterministicLock_AuxiliarUpdateRejectedAfterConcurrentReassignment()
    {
        await _pgFixture.ResetClinicalDataAsync();

        var t1 = _pgFixture.Tenant1Id;
        var admin1 = Guid.NewGuid();
        var aux1 = Guid.NewGuid();
        var specLinked = Guid.NewGuid();
        var specUnlinked = Guid.NewGuid();

        SeedActive(t1, admin1, OrganizationalRole.AdminClinica, canRegister: true, canAssignInitial: true);
        SeedActive(t1, aux1, OrganizationalRole.Auxiliar, canRegister: true, canAssignInitial: true, linked: [specLinked]);
        _identityState.Specialists[(t1, specLinked)] = new IdentitySpecialistInfo(true, "Dra. Vinculada", "General");
        _identityState.Specialists[(t1, specUnlinked)] = new IdentitySpecialistInfo(true, "Dr. No Vinculado", "Cardiologia");

        await using var factory = CreateApiFactory();
        using var client = factory.CreateClient();

        var admin1Jwt = MintJwt(t1, admin1, "ADMIN_CLINICA");
        var aux1Jwt = MintJwt(t1, aux1, "AUXILIAR");

        var reg = await client.SendAsync(AuthedJson(
            HttpMethod.Post, "/v1/patients", aux1Jwt,
            new RegisterPatientHttpRequest("Carlos", "Mendez", null, new DateOnly(1985, 6, 15), Phone: "5511112222")));
        var created = (await reg.Content.ReadFromJsonAsync<RegisterPatientHttpResponse>())!;

        await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/primary-assignment", aux1Jwt,
            new AssignPrimarySpecialistHttpRequest(specLinked)));

        // Hold FOR UPDATE lock on clinical_records in a raw PostgreSQL transaction and reassign to specUnlinked
        await using var lockConn = new NpgsqlConnection(_pgFixture.Tenant1ConnectionString);
        await lockConn.OpenAsync();
        await using var lockTx = await lockConn.BeginTransactionAsync();

        await using (var lockCmd = new NpgsqlCommand(
                         "SELECT id FROM clinical.clinical_records WHERE id = @rid FOR UPDATE",
                         lockConn,
                         lockTx))
        {
            lockCmd.Parameters.AddWithValue("rid", created.ClinicalRecordId);
            await lockCmd.ExecuteScalarAsync();
        }

        // Start AUXILIAR PUT /v1/patients/{id} concurrently; it will block waiting for clinical_records lock
        var auxUpdateTask = Task.Run(async () =>
        {
            using var req = AuthedJson(
                HttpMethod.Put,
                $"/v1/patients/{created.PatientId:D}",
                aux1Jwt,
                new UpdatePatientAdministrativeHttpRequest(
                    created.ConcurrencyStamp,
                    "CarlosModificado",
                    "Mendez",
                    null,
                    new DateOnly(1985, 6, 15)));
            return await client.SendAsync(req);
        });

        // Deterministically wait on pg_stat_activity until the HTTP update transaction is waiting on the Lock
        await using var obsConn = new NpgsqlConnection(_pgFixture.Tenant1ConnectionString);
        await obsConn.OpenAsync();
        var lockObserved = false;
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            await using var obsCmd = new NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE state = 'active' AND wait_event_type = 'Lock' AND query LIKE '%clinical_records%'",
                obsConn);
            var count = Convert.ToInt64(await obsCmd.ExecuteScalarAsync());
            if (count > 0)
            {
                lockObserved = true;
                break;
            }

            await Task.Delay(25);
        }

        Assert.True(lockObserved, "Expected concurrent PUT transaction to block on clinical_records row lock.");

        // Inside the holding transaction, end specLinked and assign specUnlinked using a deterministic instant strictly after persisted assigned_at_utc
        DateTimeOffset currentAssignedAtUtc;
        await using (var selectAssignedCmd = new NpgsqlCommand(
                         "SELECT assigned_at_utc FROM clinical.primary_specialist_assignments WHERE clinical_record_id = @rid AND ended_at_utc IS NULL",
                         lockConn,
                         lockTx))
        {
            selectAssignedCmd.Parameters.AddWithValue("rid", created.ClinicalRecordId);
            var scalar = await selectAssignedCmd.ExecuteScalarAsync();
            Assert.NotNull(scalar);
            currentAssignedAtUtc = scalar is DateTimeOffset dto
                ? dto.ToUniversalTime()
                : new DateTimeOffset(DateTime.SpecifyKind((DateTime)scalar, DateTimeKind.Utc));
        }

        var reassignAtUtc = currentAssignedAtUtc.AddMilliseconds(1);

        await using (var endCmd = new NpgsqlCommand(
                         "UPDATE clinical.primary_specialist_assignments SET ended_at_utc = @reassignAt, ended_by_account_id = @actor WHERE clinical_record_id = @rid AND ended_at_utc IS NULL",
                         lockConn,
                         lockTx))
        {
            endCmd.Parameters.AddWithValue("reassignAt", reassignAtUtc);
            endCmd.Parameters.AddWithValue("actor", admin1);
            endCmd.Parameters.AddWithValue("rid", created.ClinicalRecordId);
            var endedRows = await endCmd.ExecuteNonQueryAsync();
            Assert.Equal(1, endedRows);
        }

        await using (var insCmd = new NpgsqlCommand(
                         "INSERT INTO clinical.primary_specialist_assignments (id, clinical_record_id, specialist_account_id, assigned_at_utc, assigned_by_account_id) VALUES (@id, @rid, @spec, @reassignAt, @actor)",
                         lockConn,
                         lockTx))
        {
            insCmd.Parameters.AddWithValue("id", Guid.CreateVersion7());
            insCmd.Parameters.AddWithValue("rid", created.ClinicalRecordId);
            insCmd.Parameters.AddWithValue("spec", specUnlinked);
            insCmd.Parameters.AddWithValue("reassignAt", reassignAtUtc);
            insCmd.Parameters.AddWithValue("actor", admin1);
            var insertedRows = await insCmd.ExecuteNonQueryAsync();
            Assert.Equal(1, insertedRows);
        }

        await lockTx.CommitAsync();

        var auxResp = await auxUpdateTask;
        Assert.Equal(HttpStatusCode.NotFound, auxResp.StatusCode);

        // Verify admin1 still sees original unmodified GivenNames
        var getResp = await client.SendAsync(AuthedRequest(HttpMethod.Get, $"/v1/patients/{created.PatientId:D}", admin1Jwt));
        var current = (await getResp.Content.ReadFromJsonAsync<PatientAdministrativeHttpResponse>())!;
        Assert.Equal("Carlos", current.GivenNames);
    }

    [Fact]
    public async Task H03_ConcurrentReassignmentsRaceAndRollback_PreserveIntegrityAndHistory()
    {
        await _pgFixture.ResetClinicalDataAsync();

        var t1 = _pgFixture.Tenant1Id;
        var admin1 = Guid.NewGuid();
        var spec1 = Guid.NewGuid();
        var spec2 = Guid.NewGuid();
        var spec3 = Guid.NewGuid();

        SeedActive(t1, admin1, OrganizationalRole.AdminClinica, canRegister: true, canAssignInitial: true);
        _identityState.Specialists[(t1, spec1)] = new IdentitySpecialistInfo(true, "Dr. Uno", "General");
        _identityState.Specialists[(t1, spec2)] = new IdentitySpecialistInfo(true, "Dr. Dos", "General");
        _identityState.Specialists[(t1, spec3)] = new IdentitySpecialistInfo(true, "Dr. Tres", "General");

        await using var factory = CreateApiFactory();
        using var client = factory.CreateClient();
        var admin1Jwt = MintJwt(t1, admin1, "ADMIN_CLINICA");

        var reg = await client.SendAsync(AuthedJson(
            HttpMethod.Post, "/v1/patients", admin1Jwt,
            new RegisterPatientHttpRequest("Laura", "Nunez", null, new DateOnly(1991, 2, 12))));
        var created = (await reg.Content.ReadFromJsonAsync<RegisterPatientHttpResponse>())!;

        var initResp = await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/primary-assignment", admin1Jwt,
            new AssignPrimarySpecialistHttpRequest(spec1)));
        var initial = (await initResp.Content.ReadFromJsonAsync<PrimarySpecialistAssignmentHttpResponse>())!;

        // 1. Reassign to same specialist -> 409
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(AuthedJson(
            HttpMethod.Put, $"/v1/clinical-records/{created.ClinicalRecordId:D}/primary-assignment", admin1Jwt,
            new ReassignPrimarySpecialistHttpRequest(spec1, initial.Id)))).StatusCode);

        // 2. Two concurrent PUT reassignments with same ExpectedActiveAssignmentId -> one 200, one 409
        var putA = Task.Run(() => client.SendAsync(AuthedJson(
            HttpMethod.Put, $"/v1/clinical-records/{created.ClinicalRecordId:D}/primary-assignment", admin1Jwt,
            new ReassignPrimarySpecialistHttpRequest(spec2, initial.Id))));
        var putB = Task.Run(() => client.SendAsync(AuthedJson(
            HttpMethod.Put, $"/v1/clinical-records/{created.ClinicalRecordId:D}/primary-assignment", admin1Jwt,
            new ReassignPrimarySpecialistHttpRequest(spec3, initial.Id))));

        var putResults = await Task.WhenAll(putA, putB);
        var codes = putResults.Select(r => r.StatusCode).ToArray();
        Assert.Contains(HttpStatusCode.OK, codes);
        Assert.Contains(HttpStatusCode.Conflict, codes);

        var winner = await putResults.Single(r => r.StatusCode == HttpStatusCode.OK)
            .Content.ReadFromJsonAsync<PrimarySpecialistAssignmentHttpResponse>();

        // 3. Rollback after first SaveChangesAsync when auditFactory throws
        using var sp = _pgFixture.BuildServiceProvider();
        using (var scope = sp.CreateScope())
        {
            var persistence = scope.ServiceProvider.GetRequiredService<IPrimaryAssignmentPersistence>();
            await Assert.ThrowsAsync<ClinicalApplicationException>(() =>
                persistence.ReassignAsync(
                    t1,
                    created.ClinicalRecordId,
                    winner!.Id,
                    spec1,
                    admin1,
                    DateTimeOffset.UtcNow,
                    _ => throw new InvalidOperationException("Simulated failure after closing previous assignment."),
                    CancellationToken.None));
        }

        // Verify winner assignment is still active and history has exactly 2 rows (1 ended, 1 active)
        var histResp = await client.SendAsync(AuthedRequest(
            HttpMethod.Get, $"/v1/clinical-records/{created.ClinicalRecordId:D}/assignment-history", admin1Jwt));
        var hist = (await histResp.Content.ReadFromJsonAsync<AssignmentHistoryHttpResponse>())!;
        Assert.Equal(2, hist.Assignments.Count);
        Assert.Equal(winner!.Id, hist.Assignments.Single(a => a.IsActive).Id);

        // 4. Race POST (initial) vs PUT (reassign) on a new unassigned record -> clean conflict, single active assignment
        var reg2 = await client.SendAsync(AuthedJson(
            HttpMethod.Post, "/v1/patients", admin1Jwt,
            new RegisterPatientHttpRequest("Pedro", "Sosa", null, new DateOnly(1987, 9, 3))));
        var created2 = (await reg2.Content.ReadFromJsonAsync<RegisterPatientHttpResponse>())!;

        var racePost = Task.Run(() => client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created2.ClinicalRecordId:D}/primary-assignment", admin1Jwt,
            new AssignPrimarySpecialistHttpRequest(spec1))));
        var racePut = Task.Run(() => client.SendAsync(AuthedJson(
            HttpMethod.Put, $"/v1/clinical-records/{created2.ClinicalRecordId:D}/primary-assignment", admin1Jwt,
            new ReassignPrimarySpecialistHttpRequest(spec2, Guid.NewGuid()))));

        var raceResults = await Task.WhenAll(racePost, racePut);
        Assert.Equal(HttpStatusCode.Created, raceResults[0].StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, raceResults[1].StatusCode);
    }

    [Fact]
    public async Task SchemaEvolution_Clinical03ToClinical04_AdvancesSafelyAndPreservesEncryptedData()
    {
        var tenantId = Guid.Parse("30000000-0000-7000-8000-000000000003");
        var opId = Guid.Parse("33333333-3333-7333-8333-333333333303");
        var infraRef = $"saas-tenant-databases/pg-{tenantId:N}@uid-t3-0003";
        var actorId = Guid.NewGuid();

        await using var pg = await _pgFixture.StartEmptyTlsPostgresContainerAsync(
            tenantId,
            MultiTenantPostgreSqlFixture.CaAuthorityKind.Common);
        var keyBytes = RandomNumberGenerator.GetBytes(32);
        var keyBase64 = Convert.ToBase64String(keyBytes);
        var fp = Clinical.Infrastructure.Security.ClinicalEncryptionKeyFingerprint.Compute(tenantId, 1, keyBytes);

        var connFile = Path.Combine(_tempDir, $"{tenantId:D}.connection");
        var keyFile = Path.Combine(_tempDir, $"{tenantId:D}.v1.key");
        File.WriteAllText(connFile, pg.RequireConnectionString);
        File.WriteAllText(keyFile, keyBase64);

        // 1. Apply ONLY the first two CLINICAL-03 migrations
        await using (var db = _pgFixture.CreateDbContext(pg.VerifyFullConnectionString))
        {
            await db.Database.MigrateAsync("20261129072208_ExtendTenantMetadataForPreparation");
            var applied = (await db.Database.GetAppliedMigrationsAsync()).ToArray();
            Assert.Equal(2, applied.Length);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO clinical.tenant_metadata (
                    singleton_id, tenant_id, initialized_at_utc, infrastructure_resource_ref,
                    initial_provisioning_operation_id, initial_provisioning_request_id,
                    encryption_key_version, encryption_key_fingerprint)
                VALUES (
                    1, {tenantId}, {DateTimeOffset.UtcNow}, {infraRef},
                    {opId}, 'req-c03', 1, {fp});
                """);
        }

        using var sp = _pgFixture.BuildServiceProvider(
            connectionsDirectory: _tempDir,
            keysDirectory: _tempDir,
            destinationAllowList: new Dictionary<Guid, (string Host, int Port)> { [tenantId] = (pg.Host, pg.Port) });

        // 2. Register an encrypted patient under CLINICAL-03 schema
        Guid patientId;
        using (var scope = sp.CreateScope())
        {
            var reg = scope.ServiceProvider.GetRequiredService<RegisterPatientHandler>();
            var res = await reg.HandleAsync(
                new TenantExecutionContext(tenantId, actorId),
                new RegisterPatientCommand("Valeria", "Guzman", null, new DateOnly(1994, 11, 5), Curp: "GUVL941105MDFRRL01"),
                CancellationToken.None);
            patientId = res.PatientId;
        }

        // 3. Advance schema via EnsureClinicalTenantReadyHandler -> READY + 3rd migration + idempotent repeat
        var prepCmd = new EnsureClinicalTenantReadyCommand(
            tenantId, opId, "req-c03", infraRef, 1, fp);

        using (var scope = sp.CreateScope())
        {
            var prep = scope.ServiceProvider.GetRequiredService<EnsureClinicalTenantReadyHandler>();
            var r1 = await prep.HandleAsync(prepCmd, CancellationToken.None);
            Assert.Equal(tenantId, r1.TenantId);
            Assert.Contains("AddEncounterAppointmentUniqueness", r1.MigrationVersion, StringComparison.Ordinal);

            var r2 = await prep.HandleAsync(prepCmd, CancellationToken.None);
            Assert.Equal(r1.MigrationVersion, r2.MigrationVersion);
        }

        // 4. Verify encrypted patient decrypts cleanly, TenantMetadata preserved, and new tables exist
        using (var scope = sp.CreateScope())
        {
            var get = scope.ServiceProvider.GetRequiredService<GetPatientHandler>();
            var loaded = await get.GetByIdAsync(new TenantExecutionContext(tenantId, actorId), patientId, CancellationToken.None);
            Assert.NotNull(loaded);
            Assert.Equal("GUVL941105MDFRRL01", loaded.Curp);
        }

        await using (var dbVerify = _pgFixture.CreateDbContext(pg.VerifyFullConnectionString))
        {
            var applied = (await dbVerify.Database.GetAppliedMigrationsAsync()).ToArray();
            Assert.Equal(5, applied.Length);
            Assert.False(dbVerify.Database.HasPendingModelChanges());
            var meta = await dbVerify.TenantMetadata.SingleAsync();
            Assert.Equal(infraRef, meta.InfrastructureResourceRef);
            Assert.Equal(fp, meta.EncryptionKeyFingerprint);
            Assert.Equal(0, await dbVerify.PrimarySpecialistAssignments.CountAsync());
            Assert.Equal(0, await dbVerify.ClinicalAuditEvents.CountAsync());
        }
    }

    [Fact]
    public async Task FunctionalAudit_RecordsAllOperationsAndDenials_WithoutPiiOrSensitiveData()
    {
        await _pgFixture.ResetClinicalDataAsync();

        var t1 = _pgFixture.Tenant1Id;
        var admin1 = Guid.NewGuid();
        var spec1 = Guid.NewGuid();
        var auxNoReg = Guid.NewGuid();

        SeedActive(t1, admin1, OrganizationalRole.AdminClinica, canRegister: true, canAssignInitial: true);
        SeedActive(t1, auxNoReg, OrganizationalRole.Auxiliar, canRegister: false, canAssignInitial: false);
        _identityState.Specialists[(t1, spec1)] = new IdentitySpecialistInfo(true, "Dr. Auditable", "General");

        await using var factory = CreateApiFactory();
        using var client = factory.CreateClient();

        var admin1Jwt = MintJwt(t1, admin1, "ADMIN_CLINICA");
        var auxNoRegJwt = MintJwt(t1, auxNoReg, "AUXILIAR");

        // Trigger REGISTER_PATIENT (Succeeded + Denied), SEARCH_PATIENTS, CHECK_DUPLICATE_PATIENTS, UPDATE_PATIENT_ADMINISTRATIVE
        var regResp = await client.SendAsync(AuthedJson(
            HttpMethod.Post, "/v1/patients", admin1Jwt,
            new RegisterPatientHttpRequest("SecretGivenNamePii", "SecretSurnamePii", null, new DateOnly(1990, 1, 1))));
        var created = (await regResp.Content.ReadFromJsonAsync<RegisterPatientHttpResponse>())!;

        await client.SendAsync(AuthedJson(
            HttpMethod.Post, "/v1/patients", auxNoRegJwt,
            new RegisterPatientHttpRequest("DeniedName", "DeniedLast", null, new DateOnly(1990, 1, 1))));

        await client.SendAsync(AuthedJson(
            HttpMethod.Post, "/v1/patients/search", admin1Jwt,
            new SearchPatientsHttpRequest("SecretGivenNamePii")));

        await client.SendAsync(AuthedJson(
            HttpMethod.Post, "/v1/patients/duplicate-check", admin1Jwt,
            new CheckDuplicatePatientsHttpRequest("SecretGivenNamePii", "SecretSurnamePii", null, new DateOnly(1990, 1, 1))));

        await client.SendAsync(AuthedJson(
            HttpMethod.Put, $"/v1/patients/{created.PatientId:D}", admin1Jwt,
            new UpdatePatientAdministrativeHttpRequest(created.ConcurrencyStamp, "SecretUpdatedPii", "SecretSurnamePii", null, new DateOnly(1990, 1, 1))));

        await using var conn = new NpgsqlConnection(_pgFixture.Tenant1ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT operation, outcome, reason_code, correlation_id FROM clinical.clinical_audit_events",
            conn);
        var rows = new List<(string Op, string Outcome, string? Reason, string? Corr)>();
        await using (var reader = await cmd.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                rows.Add((
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3)));
            }
        }

        Assert.Contains(rows, r => r.Op == "REGISTER_PATIENT" && r.Outcome == "Succeeded");
        Assert.Contains(rows, r => r.Op == "REGISTER_PATIENT" && r.Outcome == "Denied");
        Assert.Contains(rows, r => r.Op == "SEARCH_PATIENTS" && r.Outcome == "Succeeded");
        Assert.Contains(rows, r => r.Op == "CHECK_DUPLICATE_PATIENTS" && r.Outcome == "Succeeded");
        Assert.Contains(rows, r => r.Op == "UPDATE_PATIENT_ADMINISTRATIVE" && r.Outcome == "Succeeded");

        // Ensure zero patient PII or search terms appear in any audit field
        foreach (var row in rows)
        {
            var combined = $"{row.Op}|{row.Outcome}|{row.Reason}|{row.Corr}";
            Assert.DoesNotContain("SecretGivenNamePii", combined, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("SecretSurnamePii", combined, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("SecretUpdatedPii", combined, StringComparison.OrdinalIgnoreCase);
        }
    }

    private WebApplicationFactory<Program> CreateApiFactory(
        bool authEnabled = true,
        string? publicKeyOverride = null,
        int platformTimeoutSeconds = 5,
        int identityTimeoutSeconds = 5,
        ILoggerProvider? extraLoggerProvider = null)
    {
        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Production");
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["OpenApi:Enabled"] = "false",
                        ["InternalGrpc:Enabled"] = "false",
                        ["TenantDatabases:SecretsDirectory"] = _pgFixture.ConnectionsDirectory,
                        ["TenantDatabases:TrustDirectory"] = _pgFixture.TrustDirectory,
                        ["TenantDatabases:AllowedPort"] = "0",
                        ["TenantEncryption:KeysDirectory"] = _pgFixture.KeysDirectory,
                        ["Jwt:AuthenticationEnabled"] = authEnabled ? "true" : "false",
                        ["Jwt:Issuer"] = ClinicalJwtOptions.DefaultIssuer,
                        ["Jwt:Audience"] = ClinicalJwtOptions.DefaultAudience,
                        ["Jwt:PublicKeyPem"] = publicKeyOverride ?? _jwtPublicKeyPem,
                        ["Jwt:ClockSkewSeconds"] = "30",
                        ["Platform:GrpcAddress"] = _platformAddress,
                        ["Platform:ServerCaCertificatePath"] = _grpcCaPath,
                        ["Platform:InternalServiceKeyFilePath"] = _platformKeyFile,
                        ["Platform:TimeoutSeconds"] = platformTimeoutSeconds.ToString(),
                        ["Identity:GrpcAddress"] = _identityAddress,
                        ["Identity:ServerCaCertificatePath"] = _grpcCaPath,
                        ["Identity:InternalServiceKeyFilePath"] = _identityKeyFile,
                        ["Identity:TimeoutSeconds"] = identityTimeoutSeconds.ToString()
                    });
                });
                builder.ConfigureServices(services =>
                {
                    if (extraLoggerProvider is not null)
                    {
                        services.AddLogging(l => l.AddProvider(extraLoggerProvider));
                    }

                    services.AddSingleton<ITenantDestinationPolicy>(new FixtureTenantDestinationPolicy(
                        new Dictionary<Guid, (string Host, int Port)>
                        {
                            [_pgFixture.Tenant1Id] = (_pgFixture.Tenant1Host, _pgFixture.Tenant1Port),
                            [_pgFixture.Tenant2Id] = (_pgFixture.Tenant2Host, _pgFixture.Tenant2Port)
                        }));
                });
            });
    }

    private void SeedActive(
        Guid tenantId,
        Guid accountId,
        OrganizationalRole role,
        bool canRegister = false,
        bool canAssignInitial = false,
        Guid[]? linked = null)
    {
        _platformState.Tenants[tenantId] = new PlatformTenantState(TenantOperationalState.Activa, true);
        _identityState.Accounts[(tenantId, accountId)] = new IdentityAccountState(
            tenantId, accountId, role, Active: true, MustChangePassword: false, canRegister, canAssignInitial, linked ?? []);
    }

    private string MintJwt(Guid tenantId, Guid accountId, string role) =>
        MintJwtWithClaims(new Dictionary<string, object>
        {
            ["sub"] = accountId.ToString("D"),
            ["tenant_id"] = tenantId.ToString("D"),
            ["role"] = role
        });

    private string MintJwtWithClaims(IDictionary<string, object> claims)
    {
        var creds = new SigningCredentials(new RsaSecurityKey(_jwtPrivateKey), SecurityAlgorithms.RsaSha256);
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = ClinicalJwtOptions.DefaultIssuer,
            Audience = ClinicalJwtOptions.DefaultAudience,
            Claims = claims,
            NotBefore = DateTime.UtcNow.AddMinutes(-1),
            Expires = DateTime.UtcNow.AddMinutes(10),
            SigningCredentials = creds
        };

        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    private static HttpRequestMessage AuthedRequest(HttpMethod method, string path, string jwt)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
        return request;
    }

    private static HttpRequestMessage AuthedJson<T>(HttpMethod method, string path, string jwt, T payload)
    {
        var request = AuthedRequest(method, path, jwt);
        request.Content = JsonContent.Create(payload);
        return request;
    }

    private static async Task<(WebApplication App, string Address)> StartGrpcServerAsync(
        X509Certificate2 serverCert,
        Action<IServiceCollection> configureServices,
        Action<WebApplication> configureEndpoints)
    {
        var builder = WebApplication.CreateBuilder();
        using var portProbe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        portProbe.Start();
        var port = ((IPEndPoint)portProbe.LocalEndpoint).Port;
        portProbe.Stop();

        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Listen(IPAddress.Loopback, port, listen =>
            {
                listen.Protocols = HttpProtocols.Http2;
                listen.UseHttps(serverCert);
            });
            if (System.Net.Sockets.Socket.OSSupportsIPv6)
            {
                kestrel.Listen(IPAddress.IPv6Loopback, port, listen =>
                {
                    listen.Protocols = HttpProtocols.Http2;
                    listen.UseHttps(serverCert);
                });
            }
        });

        configureServices(builder.Services);
        var app = builder.Build();
        configureEndpoints(app);
        await app.StartAsync();

        return (app, $"https://localhost:{port}");
    }

    private static (X509Certificate2 Cert, RSA Key) CreateCa(string subject)
    {
        var key = RSA.Create(2048);
        var req = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        return (req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30)), key);
    }

    private static X509Certificate2 CreateServerCert(string dnsName, X509Certificate2 caCert, RSA caKey)
    {
        using var key = RSA.Create(2048);
        var req = new CertificateRequest($"CN={dnsName}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], true));
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(dnsName);
        req.CertificateExtensions.Add(san.Build());
        using var signed = req.Create(caCert, DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(10), RandomNumberGenerator.GetBytes(16));
        return signed.CopyWithPrivateKey(key);
    }

    private sealed record PlatformTenantState(TenantOperationalState State, bool MayAuthenticate);

    private sealed record IdentityAccountState(
        Guid TenantId,
        Guid AccountId,
        OrganizationalRole Role,
        bool Active,
        bool MustChangePassword,
        bool CanRegisterPatients,
        bool CanAssignInitialPrimary,
        Guid[] LinkedSpecialistIds);

    private sealed record IdentitySpecialistInfo(
        bool Active,
        string FullName,
        string Specialty,
        Guid? OverrideTenantId = null,
        Guid? OverrideSpecialistId = null);

    private sealed class FakePlatformState
    {
        public string ExpectedServiceKey { get; set; } = string.Empty;
        public TimeSpan Delay { get; set; } = TimeSpan.Zero;
        public ConcurrentDictionary<Guid, PlatformTenantState> Tenants { get; } = new();
    }

    private sealed class FakeIdentityState
    {
        public string ExpectedServiceKey { get; set; } = string.Empty;
        public ConcurrentDictionary<(Guid TenantId, Guid AccountId), IdentityAccountState> Accounts { get; } = new();
        public ConcurrentDictionary<(Guid TenantId, Guid SpecialistId), IdentitySpecialistInfo> Specialists { get; } = new();
    }

    private sealed class FakeTenantAccessGrpcService(FakePlatformState state) : TenantAccessService.TenantAccessServiceBase
    {
        public override async Task<GetTenantAccessStateResponse> GetTenantAccessState(
            GetTenantAccessStateRequest request,
            ServerCallContext context)
        {
            if (state.Delay > TimeSpan.Zero)
            {
                await Task.Delay(state.Delay, context.CancellationToken);
            }

            var key = context.RequestHeaders.GetValue("x-internal-service-key");
            if (!string.Equals(key, state.ExpectedServiceKey, StringComparison.Ordinal))
            {
                throw new RpcException(new Status(StatusCode.Unauthenticated, "Invalid internal service key."));
            }

            if (!Guid.TryParse(request.TenantId, out var tenantId) || !state.Tenants.TryGetValue(tenantId, out var info))
            {
                throw new RpcException(new Status(StatusCode.NotFound, "Tenant not found."));
            }

            return new GetTenantAccessStateResponse
            {
                TenantId = tenantId.ToString("D"),
                Slug = "clinic-test",
                Name = "Clinic Test",
                State = info.State,
                MayAuthenticate = info.MayAuthenticate,
                MaxActiveAccounts = 10,
                EvaluatedAtGmt6 = "2026-12-01T12:00:00-06:00"
            };
        }
    }

    private sealed class FakeIdentityDirectoryGrpcService(FakeIdentityState state) : IdentityDirectoryService.IdentityDirectoryServiceBase
    {
        public override Task<GetAccountAuthorizationContextResponse> GetAccountAuthorizationContext(
            GetAccountAuthorizationContextRequest request,
            ServerCallContext context)
        {
            var key = context.RequestHeaders.GetValue("x-internal-service-key");
            if (!string.Equals(key, state.ExpectedServiceKey, StringComparison.Ordinal))
            {
                throw new RpcException(new Status(StatusCode.Unauthenticated, "Invalid internal service key."));
            }

            if (!Guid.TryParse(request.TenantId, out var tenantId)
                || !Guid.TryParse(request.AccountId, out var accountId)
                || !state.Accounts.TryGetValue((tenantId, accountId), out var acc))
            {
                throw new RpcException(new Status(StatusCode.NotFound, "Account not found."));
            }

            var response = new GetAccountAuthorizationContextResponse
            {
                TenantId = tenantId.ToString("D"),
                AccountId = accountId.ToString("D"),
                Role = acc.Role,
                Active = acc.Active,
                MustChangePassword = acc.MustChangePassword,
                Permissions = new StaffPermissionsSnapshot
                {
                    CanPrescribe = acc.Role == OrganizationalRole.Especialista,
                    CanRegisterPatients = acc.CanRegisterPatients,
                    CanAssignInitialPrimary = acc.CanAssignInitialPrimary,
                    CanUploadStudies = true
                }
            };

            foreach (var specId in acc.LinkedSpecialistIds)
            {
                response.LinkedSpecialistIds.Add(specId.ToString("D"));
            }

            return Task.FromResult(response);
        }

        public override Task<GetSpecialistResponse> GetSpecialist(
            GetSpecialistRequest request,
            ServerCallContext context)
        {
            var key = context.RequestHeaders.GetValue("x-internal-service-key");
            if (!string.Equals(key, state.ExpectedServiceKey, StringComparison.Ordinal))
            {
                throw new RpcException(new Status(StatusCode.Unauthenticated, "Invalid internal service key."));
            }

            if (!Guid.TryParse(request.TenantId, out var tenantId)
                || !Guid.TryParse(request.SpecialistId, out var specId)
                || !state.Specialists.TryGetValue((tenantId, specId), out var spec))
            {
                throw new RpcException(new Status(StatusCode.NotFound, "Specialist not found."));
            }

            return Task.FromResult(new GetSpecialistResponse
            {
                TenantId = (spec.OverrideTenantId ?? tenantId).ToString("D"),
                SpecialistId = (spec.OverrideSpecialistId ?? specId).ToString("D"),
                Active = spec.Active,
                FullName = spec.FullName,
                Specialty = spec.Specialty,
                CanPrescribe = true
            });
        }
    }

    private sealed class FixtureTenantDestinationPolicy(IReadOnlyDictionary<Guid, (string Host, int Port)> allowed)
        : ITenantDestinationPolicy
    {
        public void ValidateDestination(
            Guid tenantId,
            string host,
            int port,
            InfrastructureResourceReference? expectedInfrastructureRef)
        {
            if (allowed.TryGetValue(tenantId, out var expected)
                && string.Equals(expected.Host, host.Trim(), StringComparison.OrdinalIgnoreCase)
                && expected.Port == port)
            {
                return;
            }

            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantIdentityMismatch,
                "Target database host or port does not match expected test tenant endpoint.",
                "CLINICAL_DESTINATION_HOST_MISMATCH");
        }
    }

    private sealed class InMemoryLoggerProvider : ILoggerProvider
    {
        public ConcurrentQueue<(LogLevel Level, string Message)> Entries { get; } = new();

        public ILogger CreateLogger(string categoryName) => new InMemoryLogger(Entries);

        public void Dispose()
        {
        }

        private sealed class InMemoryLogger(ConcurrentQueue<(LogLevel Level, string Message)> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                entries.Enqueue((logLevel, formatter(state, exception)));
        }
    }
}
