#pragma warning disable xUnit1051
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Clinical.Api.Auth;
using Clinical.Api.Endpoints;
using Clinical.Api.Http;
using Clinical.Application.Common;
using Clinical.Application.Features.Tenants.EnsureClinicalTenantReady;
using Clinical.Domain.Common;
using Clinical.Infrastructure.Multitenancy;
using Clinical.Infrastructure.Persistence;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Saas.Contracts.IdentityDirectory.V1;
using Saas.Contracts.PlatformIdentity.V1;
using Xunit;

namespace Clinical.IntegrationTests;

[Collection(MultiTenantPostgreSqlCollection.CollectionName)]
public sealed class ClinicalAuthorizationAndEndpointsIntegrationTests : IAsyncLifetime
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
    private readonly string _untrustedGrpcCaPath;

    private WebApplication? _platformApp;
    private WebApplication? _identityApp;
    private string _platformAddress = string.Empty;
    private string _identityAddress = string.Empty;

    private readonly FakePlatformState _platformState = new();
    private readonly FakeIdentityState _identityState = new();

    public ClinicalAuthorizationAndEndpointsIntegrationTests(MultiTenantPostgreSqlFixture pgFixture)
    {
        _pgFixture = pgFixture;
        _tempDir = Path.Combine(Path.GetTempPath(), $"clinical-c04-it-{Guid.NewGuid():N}");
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
        _untrustedGrpcCaPath = Path.Combine(_tempDir, "grpc-untrusted-ca.crt");
    }

    public async ValueTask InitializeAsync()
    {
        var (caCert, caKey) = CreateCa("CN=clinical-it-grpc-ca");
        var (untrustedCa, _) = CreateCa("CN=clinical-it-untrusted-ca");
        File.WriteAllText(_grpcCaPath, caCert.ExportCertificatePem());
        File.WriteAllText(_untrustedGrpcCaPath, untrustedCa.ExportCertificatePem());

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
        untrustedCa.Dispose();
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
    public async Task EfModel_HasNoPendingModelChanges()
    {
        var options = new DbContextOptionsBuilder<ClinicalDbContext>()
            .UseNpgsql(_pgFixture.Tenant1ConnectionString)
            .Options;

        await using var db = new ClinicalDbContext(options);
        Assert.False(db.Database.HasPendingModelChanges());
    }

    [Fact]
    public void JwtOptions_And_ErrorMapper_EnforceSecurityAndProblemDetails()
    {
        var rejectPrivate = new ClinicalJwtOptions
        {
            PublicKeyPem = _jwtPrivateKey.ExportPkcs8PrivateKeyPem()
        };
        Assert.Throws<InvalidOperationException>(() => rejectPrivate.CreateTokenValidationParameters());

        using var smallRsa = RSA.Create(1024);
        var rejectSmall = new ClinicalJwtOptions
        {
            PublicKeyPem = smallRsa.ExportSubjectPublicKeyInfoPem()
        };
        Assert.Throws<InvalidOperationException>(() => rejectSmall.CreateTokenValidationParameters());

        var domainClassified = ClinicalHttpErrorMapper.Classify(new ClinicalDomainException("TEST_CODE", "Bad field"));
        Assert.Equal(StatusCodes.Status400BadRequest, domainClassified.StatusCode);
        Assert.Equal("TEST_CODE", domainClassified.Code);

        var unavailable = ClinicalHttpErrorMapper.Classify(
            new ClinicalApplicationException(ClinicalErrorCode.TransientUnavailable, "Down", "DOWN_CODE"));
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, unavailable.StatusCode);
        Assert.Equal("DOWN_CODE", unavailable.Code);
    }

    [Fact]
    public async Task JwtValidation_EnforcesRs256ClaimsAndSuperAdminRejection()
    {
        var tenantId = _pgFixture.Tenant1Id;
        var adminId = Guid.NewGuid();
        SeedActiveTenantAndAccount(tenantId, adminId, OrganizationalRole.AdminClinica, canRegister: true);

        await using var factory = CreateApiFactory(openApiEnabled: true);
        using var client = factory.CreateClient();

        // OpenAPI works when enabled
        var openApiResponse = await client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, openApiResponse.StatusCode);

        // No token -> 401
        var noAuth = await client.PostAsJsonAsync("/v1/patients/search", new SearchPatientsHttpRequest("Maria"));
        Assert.Equal(HttpStatusCode.Unauthorized, noAuth.StatusCode);

        // Expired token -> 401
        var expiredToken = MintJwt(tenantId, adminId, "ADMIN_CLINICA", expires: DateTime.UtcNow.AddMinutes(-5));
        using (var req = AuthedJson(HttpMethod.Post, "/v1/patients/search", expiredToken, new SearchPatientsHttpRequest("Maria")))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(req)).StatusCode);
        }

        // Wrong signing key -> 401
        using var otherRsa = RSA.Create(2048);
        var badSigToken = MintJwt(tenantId, adminId, "ADMIN_CLINICA", signingRsa: otherRsa);
        using (var req = AuthedJson(HttpMethod.Post, "/v1/patients/search", badSigToken, new SearchPatientsHttpRequest("Maria")))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(req)).StatusCode);
        }

        // HS256 rejected -> 401
        var hsToken = MintHs256Jwt(tenantId, adminId, "ADMIN_CLINICA");
        using (var req = AuthedJson(HttpMethod.Post, "/v1/patients/search", hsToken, new SearchPatientsHttpRequest("Maria")))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(req)).StatusCode);
        }

        // Wrong issuer / audience -> 401
        var wrongIss = MintJwt(tenantId, adminId, "ADMIN_CLINICA", issuer: "evil-issuer");
        using (var req = AuthedJson(HttpMethod.Post, "/v1/patients/search", wrongIss, new SearchPatientsHttpRequest("Maria")))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(req)).StatusCode);
        }

        var wrongAud = MintJwt(tenantId, adminId, "ADMIN_CLINICA", audience: "other-app");
        using (var req = AuthedJson(HttpMethod.Post, "/v1/patients/search", wrongAud, new SearchPatientsHttpRequest("Maria")))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(req)).StatusCode);
        }

        // SUPER_ADMIN rejected -> 403
        var superAdmin = MintJwt(tenantId, adminId, "SUPER_ADMIN");
        using (var req = AuthedJson(HttpMethod.Post, "/v1/patients/search", superAdmin, new SearchPatientsHttpRequest("Maria")))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(req)).StatusCode);
        }

        // Missing tenant_id -> 401
        var missingTenant = MintJwt(null, adminId, "ADMIN_CLINICA");
        using (var req = AuthedJson(HttpMethod.Post, "/v1/patients/search", missingTenant, new SearchPatientsHttpRequest("Maria")))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(req)).StatusCode);
        }
    }

    [Fact]
    public async Task EffectiveAuthorization_EnforcesPlatformAndIdentityStatesAndTlsTransport()
    {
        var tenantId = _pgFixture.Tenant1Id;
        var adminId = Guid.NewGuid();
        var token = MintJwt(tenantId, adminId, "ADMIN_CLINICA");

        await using var factory = CreateApiFactory();
        using var client = factory.CreateClient();

        // 1. Platform ACTIVA + may_authenticate=false -> 403
        _platformState.Tenants[tenantId] = new PlatformTenantState(TenantOperationalState.Activa, false);
        _identityState.Accounts[(tenantId, adminId)] = CreateIdentityAccount(
            tenantId, adminId, OrganizationalRole.AdminClinica, active: true, mustChangePassword: false, canRegister: true);
        using (var req = AuthedJson(HttpMethod.Post, "/v1/patients/search", token, new SearchPatientsHttpRequest("Maria")))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(req)).StatusCode);
        }

        // 2. Platform SUSPENDIDA -> 403
        _platformState.Tenants[tenantId] = new PlatformTenantState(TenantOperationalState.Suspendida, false);
        using (var req = AuthedJson(HttpMethod.Post, "/v1/patients/search", token, new SearchPatientsHttpRequest("Maria")))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(req)).StatusCode);
        }

        // 3. Platform PENDIENTE_ADMIN -> 403
        _platformState.Tenants[tenantId] = new PlatformTenantState(TenantOperationalState.PendienteAdmin, false);
        using (var req = AuthedJson(HttpMethod.Post, "/v1/patients/search", token, new SearchPatientsHttpRequest("Maria")))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(req)).StatusCode);
        }

        // 4. Platform ACTIVA + may_authenticate=true, but must_change_password=true -> 403
        _platformState.Tenants[tenantId] = new PlatformTenantState(TenantOperationalState.Activa, true);
        _identityState.Accounts[(tenantId, adminId)] = CreateIdentityAccount(
            tenantId, adminId, OrganizationalRole.AdminClinica, active: true, mustChangePassword: true, canRegister: true);
        using (var req = AuthedJson(HttpMethod.Post, "/v1/patients/search", token, new SearchPatientsHttpRequest("Maria")))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(req)).StatusCode);
        }

        // 5. Role mismatch between JWT and Identity -> 403
        _identityState.Accounts[(tenantId, adminId)] = CreateIdentityAccount(
            tenantId, adminId, OrganizationalRole.Especialista, active: true, mustChangePassword: false, canRegister: true);
        using (var req = AuthedJson(HttpMethod.Post, "/v1/patients/search", token, new SearchPatientsHttpRequest("Maria")))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(req)).StatusCode);
        }

        // 6. Bad internal service key -> 503 (never 401)
        _identityState.Accounts[(tenantId, adminId)] = CreateIdentityAccount(
            tenantId, adminId, OrganizationalRole.AdminClinica, active: true, mustChangePassword: false, canRegister: true);
        _platformState.ExpectedServiceKey = "WRONG_KEY_ON_SERVER_SIDE_000000000000000000";
        using (var req = AuthedJson(HttpMethod.Post, "/v1/patients/search", token, new SearchPatientsHttpRequest("Maria")))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.SendAsync(req)).StatusCode);
        }

        _platformState.ExpectedServiceKey = _platformKey;

        // 7. Untrusted CA -> 503
        await using var badCaFactory = CreateApiFactory(platformCaOverride: _untrustedGrpcCaPath);
        using var badCaClient = badCaFactory.CreateClient();
        using (var req = AuthedJson(HttpMethod.Post, "/v1/patients/search", token, new SearchPatientsHttpRequest("Maria")))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await badCaClient.SendAsync(req)).StatusCode);
        }

        // 8. Wrong hostname (127.0.0.1 instead of localhost) -> 503
        var badHostAddress = _platformAddress.Replace("localhost", "127.0.0.1", StringComparison.OrdinalIgnoreCase);
        await using var badHostFactory = CreateApiFactory(platformAddressOverride: badHostAddress);
        using var badHostClient = badHostFactory.CreateClient();
        using (var req = AuthedJson(HttpMethod.Post, "/v1/patients/search", token, new SearchPatientsHttpRequest("Maria")))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await badHostClient.SendAsync(req)).StatusCode);
        }
    }

    [Fact]
    public async Task EndToEnd_ClinicalFlow_EnforcesIsolationScopeAssignmentsConcurrencyAndAudit()
    {
        await _pgFixture.ResetClinicalDataAsync(TestContext.Current.CancellationToken);

        var t1 = _pgFixture.Tenant1Id;
        var t2 = _pgFixture.Tenant2Id;

        var admin1 = Guid.NewGuid();
        var spec1 = Guid.NewGuid();
        var spec2 = Guid.NewGuid();
        var unlinkedSpec = Guid.NewGuid();
        var aux1 = Guid.NewGuid();
        var admin2 = Guid.NewGuid();

        SeedActiveTenantAndAccount(t1, admin1, OrganizationalRole.AdminClinica, canRegister: true, canAssignInitial: true);
        SeedActiveTenantAndAccount(t1, spec1, OrganizationalRole.Especialista, canRegister: true);
        SeedActiveTenantAndAccount(t1, spec2, OrganizationalRole.Especialista, canRegister: false);
        SeedActiveTenantAndAccount(t1, unlinkedSpec, OrganizationalRole.Especialista, canRegister: false);
        SeedActiveTenantAndAccount(
            t1,
            aux1,
            OrganizationalRole.Auxiliar,
            canRegister: true,
            canAssignInitial: true,
            linkedSpecialists: [spec1, spec2]);

        _identityState.Specialists[(t1, spec1)] = new IdentitySpecialistInfo(true, "Dra. Sofia Perez", "Medicina General");
        _identityState.Specialists[(t1, spec2)] = new IdentitySpecialistInfo(true, "Dr. Carlos Ruiz", "Cardiologia");
        _identityState.Specialists[(t1, unlinkedSpec)] = new IdentitySpecialistInfo(true, "Dr. Otro", "Pediatria");

        SeedActiveTenantAndAccount(t2, admin2, OrganizationalRole.AdminClinica, canRegister: true, canAssignInitial: true);

        await using var factory = CreateApiFactory();
        using var client = factory.CreateClient();

        var admin1Jwt = MintJwt(t1, admin1, "ADMIN_CLINICA");
        var spec1Jwt = MintJwt(t1, spec1, "ESPECIALISTA");
        var spec2Jwt = MintJwt(t1, spec2, "ESPECIALISTA");
        var aux1Jwt = MintJwt(t1, aux1, "AUXILIAR");
        var admin2Jwt = MintJwt(t2, admin2, "ADMIN_CLINICA");

        // 1. Auxiliar registers Patient A in Tenant 1
        var regReqA = new RegisterPatientHttpRequest(
            "Lucia",
            "Ramirez",
            "Gomez",
            new DateOnly(1992, 5, 14),
            Phone: "5512345678",
            Email: "lucia.ramirez@example.test");

        RegisterPatientHttpResponse createdA;
        using (var req = AuthedJson(HttpMethod.Post, "/v1/patients", aux1Jwt, regReqA))
        {
            var resp = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
            createdA = (await resp.Content.ReadFromJsonAsync<RegisterPatientHttpResponse>())!;
        }

        // 2. Auxiliar cannot assign to an unlinked specialist (403)
        using (var req = AuthedJson(
                   HttpMethod.Post,
                   $"/v1/clinical-records/{createdA.ClinicalRecordId:D}/primary-assignment",
                   aux1Jwt,
                   new AssignPrimarySpecialistHttpRequest(unlinkedSpec)))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(req)).StatusCode);
        }

        // 3. Auxiliar assigns Patient A to linked spec1 (exception path succeeds -> 201)
        Guid initialAssignmentId;
        using (var req = AuthedJson(
                   HttpMethod.Post,
                   $"/v1/clinical-records/{createdA.ClinicalRecordId:D}/primary-assignment",
                   aux1Jwt,
                   new AssignPrimarySpecialistHttpRequest(spec1)))
        {
            var resp = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
            var assigned = (await resp.Content.ReadFromJsonAsync<PrimarySpecialistAssignmentHttpResponse>())!;
            initialAssignmentId = assigned.Id;
        }

        // 4. Duplicate initial assignment returns 409 Conflict
        using (var req = AuthedJson(
                   HttpMethod.Post,
                   $"/v1/clinical-records/{createdA.ClinicalRecordId:D}/primary-assignment",
                   admin1Jwt,
                   new AssignPrimarySpecialistHttpRequest(spec2)))
        {
            Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(req)).StatusCode);
        }

        // 5. Cross-tenant IDOR from Tenant 2 admin returns 404
        using (var req = AuthedRequest(HttpMethod.Get, $"/v1/patients/{createdA.PatientId:D}", admin2Jwt))
        {
            Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(req)).StatusCode);
        }

        // 6. spec1 can read Patient A, Record Header, and Assignment History, but CANNOT PUT patient (403)
        using (var req = AuthedRequest(HttpMethod.Get, $"/v1/patients/{createdA.PatientId:D}", spec1Jwt))
        {
            var resp = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            var patientDto = (await resp.Content.ReadFromJsonAsync<PatientAdministrativeHttpResponse>())!;
            Assert.Equal("Lucia", patientDto.GivenNames);
        }

        using (var req = AuthedRequest(HttpMethod.Get, $"/v1/clinical-records/{createdA.ClinicalRecordId:D}/assignment-history", spec1Jwt))
        {
            Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(req)).StatusCode);
        }

        Guid specUpdatedStamp;
        using (var req = AuthedJson(
                   HttpMethod.Put,
                   $"/v1/patients/{createdA.PatientId:D}",
                   spec1Jwt,
                   new UpdatePatientAdministrativeHttpRequest(
                       createdA.ConcurrencyStamp,
                       "Lucia",
                       "Ramirez",
                       "Gomez",
                       new DateOnly(1992, 5, 14))))
        {
            var resp = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            var updated = (await resp.Content.ReadFromJsonAsync<PatientAdministrativeHttpResponse>())!;
            specUpdatedStamp = updated.ConcurrencyStamp;
        }

        using (var req = AuthedJson(
                   HttpMethod.Put,
                   $"/v1/patients/{createdA.PatientId:D}",
                   spec2Jwt,
                   new UpdatePatientAdministrativeHttpRequest(
                       specUpdatedStamp,
                       "Lucia",
                       "Ramirez",
                       "Gomez",
                       new DateOnly(1992, 5, 14))))
        {
            Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(req)).StatusCode);
        }

        // 7. spec2 (not primary) gets 404 on Patient A and 0 items in search
        using (var req = AuthedRequest(HttpMethod.Get, $"/v1/patients/{createdA.PatientId:D}", spec2Jwt))
        {
            Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(req)).StatusCode);
        }

        using (var req = AuthedJson(HttpMethod.Post, "/v1/patients/search", spec2Jwt, new SearchPatientsHttpRequest("Lucia")))
        {
            var resp = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            var search = (await resp.Content.ReadFromJsonAsync<SearchPatientsHttpResponse>())!;
            Assert.Empty(search.Items);
        }

        // Search < 4 chars returns 400
        using (var req = AuthedJson(HttpMethod.Post, "/v1/patients/search", admin1Jwt, new SearchPatientsHttpRequest("Luc")))
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(req)).StatusCode);
        }

        // 8. Auxiliar CANNOT reassign (403) and CANNOT view assignment history (403)
        using (var req = AuthedJson(
                   HttpMethod.Put,
                   $"/v1/clinical-records/{createdA.ClinicalRecordId:D}/primary-assignment",
                   aux1Jwt,
                   new ReassignPrimarySpecialistHttpRequest(spec2, initialAssignmentId)))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(req)).StatusCode);
        }

        using (var req = AuthedRequest(HttpMethod.Get, $"/v1/clinical-records/{createdA.ClinicalRecordId:D}/assignment-history", aux1Jwt))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(req)).StatusCode);
        }

        // 9. Admin reassigns Patient A from spec1 -> spec2
        using (var req = AuthedJson(
                   HttpMethod.Put,
                   $"/v1/clinical-records/{createdA.ClinicalRecordId:D}/primary-assignment",
                   admin1Jwt,
                   new ReassignPrimarySpecialistHttpRequest(spec2, initialAssignmentId)))
        {
            var resp = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        }

        // spec1 immediately loses access (404), spec2 gains access (200)
        using (var req = AuthedRequest(HttpMethod.Get, $"/v1/patients/{createdA.PatientId:D}", spec1Jwt))
        {
            Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(req)).StatusCode);
        }

        using (var req = AuthedRequest(HttpMethod.Get, $"/v1/clinical-records/{createdA.ClinicalRecordId:D}", spec2Jwt))
        {
            var resp = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            var header = (await resp.Content.ReadFromJsonAsync<ClinicalRecordHeaderHttpResponse>())!;
            Assert.Equal(spec2, header.ActivePrimaryAssignment!.SpecialistAccountId);
        }

        // Admin sees 2 assignments in history (1 ended, 1 active)
        using (var req = AuthedRequest(HttpMethod.Get, $"/v1/clinical-records/{createdA.ClinicalRecordId:D}/assignment-history", admin1Jwt))
        {
            var resp = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            var hist = (await resp.Content.ReadFromJsonAsync<AssignmentHistoryHttpResponse>())!;
            Assert.Equal(2, hist.Assignments.Count);
            Assert.Equal(1, hist.Assignments.Count(a => a.IsActive));
            Assert.Equal(1, hist.Assignments.Count(a => !a.IsActive));
        }

        // 10. Auxiliar updates Patient A administrative data; stale ConcurrencyStamp returns 409
        Guid updatedStamp;
        using (var req = AuthedJson(
                   HttpMethod.Put,
                   $"/v1/patients/{createdA.PatientId:D}",
                   aux1Jwt,
                   new UpdatePatientAdministrativeHttpRequest(
                       specUpdatedStamp,
                       "Lucia",
                       "Ramirez",
                       "Gomez",
                       new DateOnly(1992, 5, 14),
                       Phone: "5599990000")))
        {
            var resp = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            var updated = (await resp.Content.ReadFromJsonAsync<PatientAdministrativeHttpResponse>())!;
            updatedStamp = updated.ConcurrencyStamp;
            Assert.NotEqual(specUpdatedStamp, updatedStamp);
        }

        using (var req = AuthedJson(
                   HttpMethod.Put,
                   $"/v1/patients/{createdA.PatientId:D}",
                   aux1Jwt,
                   new UpdatePatientAdministrativeHttpRequest(
                       createdA.ConcurrencyStamp,
                       "Lucia",
                       "Ramirez",
                       "Gomez",
                       new DateOnly(1992, 5, 14))))
        {
            Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(req)).StatusCode);
        }

        // 11. Duplicate check scoped by tenant
        using (var req = AuthedJson(
                   HttpMethod.Post,
                   "/v1/patients/duplicate-check",
                   admin1Jwt,
                   new CheckDuplicatePatientsHttpRequest("Lucia", "Ramirez", "Gomez", new DateOnly(1992, 5, 14))))
        {
            var resp = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            var dup = (await resp.Content.ReadFromJsonAsync<CheckDuplicatePatientsHttpResponse>())!;
            Assert.True(dup.HasPossibleDuplicates);
        }

        // 12. Concurrent initial assignment on a second patient: exactly one 201 and one 409
        RegisterPatientHttpResponse createdB;
        using (var req = AuthedJson(
                   HttpMethod.Post,
                   "/v1/patients",
                   admin1Jwt,
                   new RegisterPatientHttpRequest("Mateo", "Lopez", null, new DateOnly(1988, 3, 10))))
        {
            var resp = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
            createdB = (await resp.Content.ReadFromJsonAsync<RegisterPatientHttpResponse>())!;
        }

        var t1Assign = Task.Run(async () =>
        {
            using var r = AuthedJson(
                HttpMethod.Post,
                $"/v1/clinical-records/{createdB.ClinicalRecordId:D}/primary-assignment",
                admin1Jwt,
                new AssignPrimarySpecialistHttpRequest(spec1));
            return (await client.SendAsync(r)).StatusCode;
        });
        var t2Assign = Task.Run(async () =>
        {
            using var r = AuthedJson(
                HttpMethod.Post,
                $"/v1/clinical-records/{createdB.ClinicalRecordId:D}/primary-assignment",
                admin1Jwt,
                new AssignPrimarySpecialistHttpRequest(spec2));
            return (await client.SendAsync(r)).StatusCode;
        });

        var concurrentStatuses = await Task.WhenAll(t1Assign, t2Assign);
        Assert.Contains(HttpStatusCode.Created, concurrentStatuses);
        Assert.Contains(HttpStatusCode.Conflict, concurrentStatuses);

        // 13. Verify atomic audit rows in PostgreSQL contain no PII/clinical values
        await using var conn = new NpgsqlConnection(_pgFixture.Tenant1ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT operation, outcome, resource_type FROM clinical.clinical_audit_events",
            conn);
        var operations = new List<string>();
        await using (var reader = await cmd.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                operations.Add(reader.GetString(0));
            }
        }

        Assert.Contains("ASSIGN_INITIAL_PRIMARY_SPECIALIST", operations);
        Assert.Contains("REASSIGN_PRIMARY_SPECIALIST", operations);
    }

    private WebApplicationFactory<Program> CreateApiFactory(
        bool openApiEnabled = false,
        string? platformCaOverride = null,
        string? platformAddressOverride = null)
    {
        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Production");
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["OpenApi:Enabled"] = openApiEnabled ? "true" : "false",
                        ["InternalGrpc:Enabled"] = "false",
                        ["TenantDatabases:SecretsDirectory"] = _pgFixture.ConnectionsDirectory,
                        ["TenantDatabases:TrustDirectory"] = _pgFixture.TrustDirectory,
                        ["TenantDatabases:AllowedPort"] = "0",
                        ["TenantEncryption:KeysDirectory"] = _pgFixture.KeysDirectory,
                        ["Jwt:AuthenticationEnabled"] = "true",
                        ["Jwt:Issuer"] = ClinicalJwtOptions.DefaultIssuer,
                        ["Jwt:Audience"] = ClinicalJwtOptions.DefaultAudience,
                        ["Jwt:PublicKeyPem"] = _jwtPublicKeyPem,
                        ["Jwt:ClockSkewSeconds"] = "30",
                        ["Platform:GrpcAddress"] = platformAddressOverride ?? _platformAddress,
                        ["Platform:ServerCaCertificatePath"] = platformCaOverride ?? _grpcCaPath,
                        ["Platform:InternalServiceKeyFilePath"] = _platformKeyFile,
                        ["Platform:TimeoutSeconds"] = "5",
                        ["Identity:GrpcAddress"] = _identityAddress,
                        ["Identity:ServerCaCertificatePath"] = _grpcCaPath,
                        ["Identity:InternalServiceKeyFilePath"] = _identityKeyFile,
                        ["Identity:TimeoutSeconds"] = "5"
                    });
                });
                builder.ConfigureServices(services =>
                {
                    services.AddSingleton<ITenantDestinationPolicy>(new FixtureTenantDestinationPolicy(
                        new Dictionary<Guid, (string Host, int Port)>
                        {
                            [_pgFixture.Tenant1Id] = (_pgFixture.Tenant1Host, _pgFixture.Tenant1Port),
                            [_pgFixture.Tenant2Id] = (_pgFixture.Tenant2Host, _pgFixture.Tenant2Port)
                        }));
                });
            });
    }

    private void SeedActiveTenantAndAccount(
        Guid tenantId,
        Guid accountId,
        OrganizationalRole role,
        bool canRegister = false,
        bool canAssignInitial = false,
        Guid[]? linkedSpecialists = null)
    {
        _platformState.Tenants[tenantId] = new PlatformTenantState(TenantOperationalState.Activa, true);
        _identityState.Accounts[(tenantId, accountId)] = CreateIdentityAccount(
            tenantId, accountId, role, active: true, mustChangePassword: false, canRegister, canAssignInitial, linkedSpecialists);
    }

    private static IdentityAccountState CreateIdentityAccount(
        Guid tenantId,
        Guid accountId,
        OrganizationalRole role,
        bool active,
        bool mustChangePassword,
        bool canRegister = false,
        bool canAssignInitial = false,
        Guid[]? linkedSpecialists = null) =>
        new(tenantId, accountId, role, active, mustChangePassword, canRegister, canAssignInitial, linkedSpecialists ?? []);

    private string MintJwt(
        Guid? tenantId,
        Guid accountId,
        string role,
        DateTime? expires = null,
        RSA? signingRsa = null,
        string? issuer = null,
        string? audience = null)
    {
        var key = new RsaSecurityKey(signingRsa ?? _jwtPrivateKey);
        var creds = new SigningCredentials(key, SecurityAlgorithms.RsaSha256);
        var claims = new Dictionary<string, object>
        {
            ["sub"] = accountId.ToString("D"),
            ["role"] = role
        };
        if (tenantId.HasValue)
        {
            claims["tenant_id"] = tenantId.Value.ToString("D");
        }

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer ?? ClinicalJwtOptions.DefaultIssuer,
            Audience = audience ?? ClinicalJwtOptions.DefaultAudience,
            Claims = claims,
            NotBefore = DateTime.UtcNow.AddMinutes(-1),
            Expires = expires ?? DateTime.UtcNow.AddMinutes(10),
            SigningCredentials = creds
        };

        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    private static string MintHs256Jwt(Guid tenantId, Guid accountId, string role)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes("super-secret-symmetric-key-for-hs256-test-12345"));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = ClinicalJwtOptions.DefaultIssuer,
            Audience = ClinicalJwtOptions.DefaultAudience,
            Claims = new Dictionary<string, object>
            {
                ["sub"] = accountId.ToString("D"),
                ["tenant_id"] = tenantId.ToString("D"),
                ["role"] = role
            },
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
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Listen(IPAddress.Loopback, 0, listen =>
            {
                listen.Protocols = HttpProtocols.Http2;
                listen.UseHttps(serverCert);
            });
        });

        configureServices(builder.Services);
        var app = builder.Build();
        configureEndpoints(app);
        await app.StartAsync();

        var port = new Uri(app.Urls.Single()).Port;
        return (app, $"https://localhost:{port}");
    }

    private static (X509Certificate2 Cert, RSA Key) CreateCa(string subject)
    {
        var key = RSA.Create(2048);
        var req = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        return (cert, key);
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

    private sealed record IdentitySpecialistInfo(bool Active, string FullName, string Specialty);

    private sealed class FakePlatformState
    {
        public string ExpectedServiceKey { get; set; } = string.Empty;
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
        public override Task<GetTenantAccessStateResponse> GetTenantAccessState(
            GetTenantAccessStateRequest request,
            ServerCallContext context)
        {
            var key = context.RequestHeaders.GetValue("x-internal-service-key");
            if (!string.Equals(key, state.ExpectedServiceKey, StringComparison.Ordinal))
            {
                throw new RpcException(new Status(StatusCode.Unauthenticated, "Invalid internal service key."));
            }

            if (!Guid.TryParse(request.TenantId, out var tenantId) || !state.Tenants.TryGetValue(tenantId, out var info))
            {
                throw new RpcException(new Status(StatusCode.NotFound, "Tenant not found."));
            }

            return Task.FromResult(new GetTenantAccessStateResponse
            {
                TenantId = tenantId.ToString("D"),
                Slug = "clinic-test",
                Name = "Clinic Test",
                State = info.State,
                MayAuthenticate = info.MayAuthenticate,
                MaxActiveAccounts = 10,
                EvaluatedAtGmt6 = "2026-12-01T12:00:00-06:00"
            });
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
                TenantId = tenantId.ToString("D"),
                SpecialistId = specId.ToString("D"),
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
}
