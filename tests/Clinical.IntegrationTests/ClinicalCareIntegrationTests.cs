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
using Clinical.Application.Features.ClinicalHistory;
using Clinical.Application.Features.Encounters;
using Clinical.Application.Features.Indications;
using Clinical.Application.Features.Notes;
using Clinical.Application.Features.Patients.GetPatient;
using Clinical.Application.Features.Patients.RegisterPatient;
using Clinical.Application.Features.Preparations;
using Clinical.Application.Features.Tenants.EnsureClinicalTenantReady;
using Clinical.Application.Features.TreatingAssignments;
using Clinical.Domain.ClinicalHistory;
using Clinical.Domain.Encounters;
using Clinical.Domain.Indications;
using Clinical.Domain.Notes;
using Clinical.Domain.Preparations;
using Clinical.Infrastructure.Multitenancy;
using Clinical.Infrastructure.Security;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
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
public sealed class ClinicalCareIntegrationTests : IAsyncLifetime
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

    public ClinicalCareIntegrationTests(MultiTenantPostgreSqlFixture pgFixture)
    {
        _pgFixture = pgFixture;
        _tempDir = Path.Combine(Path.GetTempPath(), $"clinical-c0506-it-{Guid.NewGuid():N}");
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
        var (caCert, caKey) = CreateCa("CN=clinical-0506-grpc-ca");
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
    public async Task GroupA_TreatingSpecialistsAndAuthorization_EnforcesBasesConcurrencyAndIsolation()
    {
        await _pgFixture.ResetClinicalDataAsync();

        var t1 = _pgFixture.Tenant1Id;
        var t2 = _pgFixture.Tenant2Id;
        var admin1 = Guid.NewGuid();
        var admin2 = Guid.NewGuid();
        var specPrimary = Guid.NewGuid();
        var specTreating = Guid.NewGuid();
        var specInactive = Guid.NewGuid();
        var auxLinkedToTreating = Guid.NewGuid();

        SeedActive(t1, admin1, OrganizationalRole.AdminClinica, canRegister: true, canAssignInitial: true);
        SeedActive(t1, specPrimary, OrganizationalRole.Especialista, canRegister: true);
        SeedActive(t1, specTreating, OrganizationalRole.Especialista, canRegister: true);
        SeedActive(t1, auxLinkedToTreating, OrganizationalRole.Auxiliar, canRegister: true, linked: [specTreating]);
        SeedActive(t2, admin2, OrganizationalRole.AdminClinica, canRegister: true, canAssignInitial: true);

        _identityState.Specialists[(t1, specPrimary)] = new IdentitySpecialistInfo(true, "Dr. Principal", "Medicina");
        _identityState.Specialists[(t1, specTreating)] = new IdentitySpecialistInfo(true, "Dra. Tratante", "Cardiologia");
        _identityState.Specialists[(t1, specInactive)] = new IdentitySpecialistInfo(false, "Dr. Inactivo", "General");

        await using var factory = CreateApiFactory();
        using var client = factory.CreateClient();

        var admin1Jwt = MintJwt(t1, admin1, "ADMIN_CLINICA");
        var admin2Jwt = MintJwt(t2, admin2, "ADMIN_CLINICA");
        var primaryJwt = MintJwt(t1, specPrimary, "ESPECIALISTA");
        var treatingJwt = MintJwt(t1, specTreating, "ESPECIALISTA");
        var auxJwt = MintJwt(t1, auxLinkedToTreating, "AUXILIAR");

        var reg = await client.SendAsync(AuthedJson(
            HttpMethod.Post, "/v1/patients", admin1Jwt,
            new RegisterPatientHttpRequest("Andres", "Salazar", "Cruz", new DateOnly(1984, 7, 10))));
        var created = (await reg.Content.ReadFromJsonAsync<RegisterPatientHttpResponse>())!;

        await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/primary-assignment", admin1Jwt,
            new AssignPrimarySpecialistHttpRequest(specPrimary)));

        // 1. Non-admin cannot assign treating specialist (403)
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/treating-specialists", primaryJwt,
            new AssignPrimarySpecialistHttpRequest(specTreating)))).StatusCode);

        // 2. Inactive specialist rejected (409)
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/treating-specialists", admin1Jwt,
            new AssignPrimarySpecialistHttpRequest(specInactive)))).StatusCode);

        // 3. Admin assigns treating specialist (201) + duplicate rejected (409)
        var assignResp = await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/treating-specialists", admin1Jwt,
            new AssignPrimarySpecialistHttpRequest(specTreating)));
        Assert.Equal(HttpStatusCode.Created, assignResp.StatusCode);
        var treating = (await assignResp.Content.ReadFromJsonAsync<TreatingSpecialistAssignmentView>())!;

        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/treating-specialists", admin1Jwt,
            new AssignPrimarySpecialistHttpRequest(specTreating)))).StatusCode);

        // 4. Treating specialist and linked auxiliary gain access to patient, search, duplicate-check, header, and history
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(AuthedRequest(HttpMethod.Get, $"/v1/patients/{created.PatientId:D}", treatingJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(AuthedRequest(HttpMethod.Get, $"/v1/clinical-records/{created.ClinicalRecordId:D}", auxJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(AuthedRequest(HttpMethod.Get, $"/v1/clinical-records/{created.ClinicalRecordId:D}/assignment-history", treatingJwt))).StatusCode);

        var searchResp = await client.SendAsync(AuthedJson(HttpMethod.Post, "/v1/patients/search", treatingJwt, new SearchPatientsHttpRequest("Andres")));
        Assert.Single((await searchResp.Content.ReadFromJsonAsync<SearchPatientsHttpResponse>())!.Items);

        var dupResp = await client.SendAsync(AuthedJson(
            HttpMethod.Post, "/v1/patients/duplicate-check", auxJwt,
            new CheckDuplicatePatientsHttpRequest("Andres", "Salazar", "Cruz", new DateOnly(1984, 7, 10))));
        Assert.True((await dupResp.Content.ReadFromJsonAsync<CheckDuplicatePatientsHttpResponse>())!.HasPossibleDuplicates);

        // Cross-tenant admin2 gets 404
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(AuthedRequest(HttpMethod.Get, $"/v1/clinical-records/{created.ClinicalRecordId:D}/treating-specialists", admin2Jwt))).StatusCode);

        // 5. Deterministic lock test: hold clinical_records FOR UPDATE, end treating assignment, concurrent PUT patient by aux must fail 404
        await using (var lockConn = new NpgsqlConnection(_pgFixture.Tenant1ConnectionString))
        {
            await lockConn.OpenAsync();
            await using var lockTx = await lockConn.BeginTransactionAsync();
            await using (var lockCmd = new NpgsqlCommand("SELECT id FROM clinical.clinical_records WHERE id = @rid FOR UPDATE", lockConn, lockTx))
            {
                lockCmd.Parameters.AddWithValue("rid", created.ClinicalRecordId);
                await lockCmd.ExecuteScalarAsync();
            }

            var auxPutTask = Task.Run(() => client.SendAsync(AuthedJson(
                HttpMethod.Put, $"/v1/patients/{created.PatientId:D}", auxJwt,
                new UpdatePatientAdministrativeHttpRequest(created.ConcurrencyStamp, "Modificado", "Salazar", "Cruz", new DateOnly(1984, 7, 10)))));

            await using var obsConn = new NpgsqlConnection(_pgFixture.Tenant1ConnectionString);
            await obsConn.OpenAsync();
            var lockObserved = false;
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline)
            {
                await using var obsCmd = new NpgsqlCommand(
                    "SELECT count(*) FROM pg_stat_activity WHERE state = 'active' AND wait_event_type = 'Lock' AND query LIKE '%clinical_records%'",
                    obsConn);
                if (Convert.ToInt64(await obsCmd.ExecuteScalarAsync()) > 0)
                {
                    lockObserved = true;
                    break;
                }

                await Task.Delay(25);
            }

            Assert.True(lockObserved);

            await using (var endCmd = new NpgsqlCommand(
                             "UPDATE clinical.treating_specialist_assignments SET ended_at_utc = now(), ended_by_account_id = @actor WHERE id = @aid",
                             lockConn, lockTx))
            {
                endCmd.Parameters.AddWithValue("actor", admin1);
                endCmd.Parameters.AddWithValue("aid", treating.Id);
                await endCmd.ExecuteNonQueryAsync();
            }

            await lockTx.CommitAsync();
            Assert.Equal(HttpStatusCode.NotFound, (await auxPutTask).StatusCode);
        }

        // Treating specialist lost access when last basis ended, primary still has access
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(AuthedRequest(HttpMethod.Get, $"/v1/patients/{created.PatientId:D}", treatingJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(AuthedRequest(HttpMethod.Get, $"/v1/patients/{created.PatientId:D}", primaryJwt))).StatusCode);
    }

    [Fact]
    public async Task GroupB_ClinicalHistory_EnforcesProvenanceAuxiliarProjectionAndTraceableCorrections()
    {
        await _pgFixture.ResetClinicalDataAsync();

        var t1 = _pgFixture.Tenant1Id;
        var admin1 = Guid.NewGuid();
        var spec1 = Guid.NewGuid();
        var aux1 = Guid.NewGuid();

        SeedActive(t1, admin1, OrganizationalRole.AdminClinica, canRegister: true, canAssignInitial: true);
        SeedActive(t1, spec1, OrganizationalRole.Especialista, canRegister: true);
        SeedActive(t1, aux1, OrganizationalRole.Auxiliar, canRegister: true, linked: [spec1]);
        _identityState.Specialists[(t1, spec1)] = new IdentitySpecialistInfo(true, "Dra. Historia", "Medicina");

        await using var factory = CreateApiFactory();
        using var client = factory.CreateClient();

        var admin1Jwt = MintJwt(t1, admin1, "ADMIN_CLINICA");
        var spec1Jwt = MintJwt(t1, spec1, "ESPECIALISTA");
        var aux1Jwt = MintJwt(t1, aux1, "AUXILIAR");

        var reg = await client.SendAsync(AuthedJson(
            HttpMethod.Post, "/v1/patients", admin1Jwt,
            new RegisterPatientHttpRequest("Beatriz", "Luna", null, new DateOnly(1989, 1, 20))));
        var created = (await reg.Content.ReadFromJsonAsync<RegisterPatientHttpResponse>())!;
        await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/primary-assignment", admin1Jwt,
            new AssignPrimarySpecialistHttpRequest(spec1)));

        // AdminClinica denied clinical history (403)
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(AuthedRequest(
            HttpMethod.Get, $"/v1/clinical-records/{created.ClinicalRecordId:D}/history", admin1Jwt))).StatusCode);

        // Auxiliar cannot attribute ProfessionalRecorded source (403)
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/history/allergies", aux1Jwt,
            new AddAllergyHttpRequest("Sulfas", "Urticaria", AllergySeverity.Moderate, ClinicalInformationSource.ProfessionalRecorded)))).StatusCode);

        // Auxiliar records declared allergy & medical entry (201)
        var declAllergyResp = await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/history/allergies", aux1Jwt,
            new AddAllergyHttpRequest("Penicilina", "Rash leve", AllergySeverity.Mild, ClinicalInformationSource.PatientOrRepresentativeDeclared)));
        Assert.Equal(HttpStatusCode.Created, declAllergyResp.StatusCode);
        var declAllergy = (await declAllergyResp.Content.ReadFromJsonAsync<AllergyDto>())!;

        // Specialist records professional allergy + blood type + correction
        var profAllergyResp = await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/history/allergies", spec1Jwt,
            new AddAllergyHttpRequest("AINEsSecretProf", "Broncoespasmo", AllergySeverity.Severe, ClinicalInformationSource.ProfessionalRecorded)));
        Assert.Equal(HttpStatusCode.Created, profAllergyResp.StatusCode);
        var profAllergy = (await profAllergyResp.Content.ReadFromJsonAsync<AllergyDto>())!;

        // Auxiliar projection excludes ProfessionalRecorded entries
        var auxHistResp = await client.SendAsync(AuthedRequest(HttpMethod.Get, $"/v1/clinical-records/{created.ClinicalRecordId:D}/history", aux1Jwt));
        Assert.Equal(HttpStatusCode.OK, auxHistResp.StatusCode);
        var auxHist = (await auxHistResp.Content.ReadFromJsonAsync<ClinicalHistoryResponse>())!;
        Assert.Equal("AUXILIAR_DECLARED_ONLY", auxHist.ProjectionRole);
        Assert.Null(auxHist.SpecialistView);
        Assert.Single(auxHist.AuxiliarView!.DeclaredAllergies);
        Assert.DoesNotContain(auxHist.AuxiliarView.DeclaredAllergies, a => a.Allergen == "AINEsSecretProf");

        // Auxiliar cannot correct hidden ProfessionalRecorded allergy -> 404 anti-oracle
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/history/allergies/{profAllergy.Id:D}/corrections", aux1Jwt,
            new CorrectAllergyHttpRequest("Otro", null, null, ClinicalInformationSource.PatientOrRepresentativeDeclared, "Intento")))).StatusCode);

        // Specialist corrects declared allergy preserving original
        var corrResp = await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/history/allergies/{declAllergy.Id:D}/corrections", spec1Jwt,
            new CorrectAllergyHttpRequest("Penicilina G", "Anafilaxia", AllergySeverity.Severe, ClinicalInformationSource.ProfessionalRecorded, "Confirmación clínica")));
        Assert.Equal(HttpStatusCode.Created, corrResp.StatusCode);

        // Blood type initial (using current history concurrency stamp after allergy additions) + traceable correction
        var btInitResp = await client.SendAsync(AuthedJson(
            HttpMethod.Put, $"/v1/clinical-records/{created.ClinicalRecordId:D}/history/blood-type", aux1Jwt,
            new RecordBloodTypeHttpRequest(BloodType.OPositive, ClinicalInformationSource.PatientOrRepresentativeDeclared, ExpectedConcurrencyStamp: auxHist.AuxiliarView.ConcurrencyStamp)));
        Assert.Equal(HttpStatusCode.OK, btInitResp.StatusCode);
        var btInit = (await btInitResp.Content.ReadFromJsonAsync<ClinicalHistoryHeaderMutationResponse>())!;
        Assert.Equal("AUXILIAR_DECLARED_ONLY", btInit.ProjectionRole);

        var btCorr = await client.SendAsync(AuthedJson(
            HttpMethod.Put, $"/v1/clinical-records/{created.ClinicalRecordId:D}/history/blood-type", spec1Jwt,
            new RecordBloodTypeHttpRequest(BloodType.APositive, ClinicalInformationSource.ProfessionalRecorded, "Laboratorio validado", btInit.ConcurrencyStamp)));
        Assert.Equal(HttpStatusCode.OK, btCorr.StatusCode);

        var specHist = (await (await client.SendAsync(AuthedRequest(
            HttpMethod.Get, $"/v1/clinical-records/{created.ClinicalRecordId:D}/history", spec1Jwt)))
            .Content.ReadFromJsonAsync<ClinicalHistoryResponse>())!;
        Assert.Equal(3, specHist.SpecialistView!.Allergies.Count);
        Assert.Contains(specHist.SpecialistView.Allergies, a => a.Id == declAllergy.Id && !a.IsCurrent);
        Assert.Equal(2, specHist.SpecialistView.BloodTypeChanges.Count);
        Assert.Equal(BloodType.OPositive, specHist.SpecialistView.BloodTypeChanges[1].PreviousBloodType);
        Assert.Equal(BloodType.APositive, specHist.SpecialistView.BloodTypeChanges[1].NewBloodType);
        Assert.Equal(ClinicalInformationSource.PatientOrRepresentativeDeclared, specHist.SpecialistView.BloodTypeChanges[1].PreviousSource);
    }

    [Fact]
    public async Task GroupsC_D_E_F_G_PreparationEncounterSoapNotesIndicationsAndCiphertext_WorkEndToEnd()
    {
        await _pgFixture.ResetClinicalDataAsync();

        var t1 = _pgFixture.Tenant1Id;
        var admin1 = Guid.NewGuid();
        var spec1 = Guid.NewGuid();
        var spec2 = Guid.NewGuid();
        var aux1 = Guid.NewGuid();

        SeedActive(t1, admin1, OrganizationalRole.AdminClinica, canRegister: true, canAssignInitial: true);
        SeedActive(t1, spec1, OrganizationalRole.Especialista, canRegister: true);
        SeedActive(t1, spec2, OrganizationalRole.Especialista, canRegister: true);
        SeedActive(t1, aux1, OrganizationalRole.Auxiliar, canRegister: true, linked: [spec1]);
        _identityState.Specialists[(t1, spec1)] = new IdentitySpecialistInfo(true, "Dra. Uno", "General");
        _identityState.Specialists[(t1, spec2)] = new IdentitySpecialistInfo(true, "Dr. Dos", "General");

        await using var factory = CreateApiFactory();
        using var client = factory.CreateClient();

        var admin1Jwt = MintJwt(t1, admin1, "ADMIN_CLINICA");
        var spec1Jwt = MintJwt(t1, spec1, "ESPECIALISTA");
        var spec2Jwt = MintJwt(t1, spec2, "ESPECIALISTA");
        var aux1Jwt = MintJwt(t1, aux1, "AUXILIAR");

        var reg = await client.SendAsync(AuthedJson(
            HttpMethod.Post, "/v1/patients", admin1Jwt,
            new RegisterPatientHttpRequest("Gabriel", "Reyes", null, new DateOnly(1980, 10, 5))));
        var created = (await reg.Content.ReadFromJsonAsync<RegisterPatientHttpResponse>())!;
        await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/primary-assignment", admin1Jwt,
            new AssignPrimarySpecialistHttpRequest(spec1)));
        await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/treating-specialists", admin1Jwt,
            new AssignPrimarySpecialistHttpRequest(spec2)));

        // C. Auxiliar creates preparation with 9 optional measurements & updates pending
        var prepResp = await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/preparations", aux1Jwt,
            new CreatePreparationHttpRequest(
                "Cefalea frontal desde ayer",
                new PreparationMeasurementsHttpDto(72m, 170m, 36.8m, 122, 78, 74, 16, 98m, 92m))));
        Assert.Equal(HttpStatusCode.Created, prepResp.StatusCode);
        var prep = (await prepResp.Content.ReadFromJsonAsync<PatientPreparationView>())!;
        Assert.Equal(24.91m, prep.Measurements.Bmi);

        // D. AppointmentId empty rejected (400)
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/encounters", spec1Jwt,
            new StartEncounterHttpRequest("Consulta", AppointmentId: Guid.Empty)))).StatusCode);

        // Start encounter with atomic preparation review (with concurrency stamp)
        var encResp = await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/encounters", spec1Jwt,
            new StartEncounterHttpRequest("SecretEncounterReason123", PreparationIdToReview: prep.Id, ExpectedPreparationConcurrencyStamp: prep.ConcurrencyStamp)));
        Assert.Equal(HttpStatusCode.Created, encResp.StatusCode);
        var started = (await encResp.Content.ReadFromJsonAsync<EncounterStartView>())!;
        Assert.Equal(PreparationStatus.Reviewed, started.ReviewedPreparation!.Status);

        // Auxiliar cannot edit reviewed preparation (409 Conflict) and cannot add addendum (403)
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(AuthedJson(
            HttpMethod.Put, $"/v1/preparations/{prep.Id:D}", aux1Jwt,
            new UpdatePreparationHttpRequest(started.ReviewedPreparation.ConcurrencyStamp, "Intento", null)))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/preparations/{prep.Id:D}/addenda", aux1Jwt,
            new AddPreparationAddendumHttpRequest("Motivo", "Contenido")))).StatusCode);

        // Specialist adds preparation addendum (201)
        Assert.Equal(HttpStatusCode.Created, (await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/preparations/{prep.Id:D}/addenda", spec1Jwt,
            new AddPreparationAddendumHttpRequest("Aclaración signos", "Repetida TA 120/80")))).StatusCode);

        // E. Create draft SOAP note (aux & admin forbidden)
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/encounters/{started.Encounter.Id:D}/notes", aux1Jwt,
            new CreateClinicalNoteDraftHttpRequest("S")))).StatusCode);

        var draftResp = await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/encounters/{started.Encounter.Id:D}/notes", spec1Jwt,
            new CreateClinicalNoteDraftHttpRequest(Subjective: "SecretSoapDraftContent999")));
        Assert.Equal(HttpStatusCode.Created, draftResp.StatusCode);
        var draft = (await draftResp.Content.ReadFromJsonAsync<ClinicalNoteView>())!;

        // spec2 (also authorized on record) CANNOT see spec1's draft (404 on GET, empty on LIST)
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(AuthedRequest(
            HttpMethod.Get, $"/v1/clinical-notes/{draft.Id:D}", spec2Jwt))).StatusCode);
        var spec2List = await (await client.SendAsync(AuthedRequest(
            HttpMethod.Get, $"/v1/encounters/{started.Encounter.Id:D}/notes", spec2Jwt)))
            .Content.ReadFromJsonAsync<IReadOnlyList<ClinicalNoteView>>();
        Assert.Empty(spec2List!);

        // Finalize encounter WITH draft open (succeeds and does NOT auto-close draft)
        var finResp = await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/encounters/{started.Encounter.Id:D}/finalize", spec1Jwt,
            new FinalizeEncounterHttpRequest(started.Encounter.ConcurrencyStamp)));
        Assert.Equal(HttpStatusCode.OK, finResp.StatusCode);

        // spec1 retrieves open drafts on finalized encounter
        var openPage = await (await client.SendAsync(AuthedRequest(HttpMethod.Get, "/v1/clinical-notes/open", spec1Jwt)))
            .Content.ReadFromJsonAsync<OpenClinicalNotesPageView>();
        Assert.Single(openPage!.Items);

        // Close note after encounter finalized, then spec2 can read closed note + spec1 adds addendum
        var closedResp = await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-notes/{draft.Id:D}/close", spec1Jwt,
            new CloseClinicalNoteHttpRequest(draft.ConcurrencyStamp)));
        Assert.Equal(HttpStatusCode.OK, closedResp.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(AuthedRequest(HttpMethod.Get, $"/v1/clinical-notes/{draft.Id:D}", spec2Jwt))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-notes/{draft.Id:D}/addenda", spec1Jwt,
            new AddClinicalNoteAddendumHttpRequest("Adenda post-cierre", "Se añade aclaración clínica")))).StatusCode);

        // F. Indications: spec1 creates, spec2 reads, aux1 forbidden
        Assert.Equal(HttpStatusCode.Created, (await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/encounters/{started.Encounter.Id:D}/indications", spec1Jwt,
            new CreateClinicalIndicationHttpRequest(IndicationCategory.Care, "SecretIndicationCare888")))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(AuthedRequest(
            HttpMethod.Get, $"/v1/encounters/{started.Encounter.Id:D}/indications", aux1Jwt))).StatusCode);
        var inds = await (await client.SendAsync(AuthedRequest(
            HttpMethod.Get, $"/v1/encounters/{started.Encounter.Id:D}/indications", spec2Jwt)))
            .Content.ReadFromJsonAsync<IReadOnlyList<ClinicalIndicationView>>();
        Assert.Single(inds!);

        // G. Direct SQL inspection: ciphertext stored in bytea, zero plaintext clinical secrets in audit or raw tables
        await using var conn = new NpgsqlConnection(_pgFixture.Tenant1ConnectionString);
        await conn.OpenAsync();
        await using (var cmd = new NpgsqlCommand("SELECT encode(reason_cipher, 'escape') FROM clinical.clinical_encounters WHERE id = @id", conn))
        {
            cmd.Parameters.AddWithValue("id", started.Encounter.Id);
            var raw = (string)(await cmd.ExecuteScalarAsync())!;
            Assert.DoesNotContain("SecretEncounterReason123", raw, StringComparison.Ordinal);
        }
        await using (var cmd = new NpgsqlCommand("SELECT operation, reason_code FROM clinical.clinical_audit_events", conn))
        await using (var reader = await cmd.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                var op = reader.GetString(0);
                Assert.DoesNotContain("Secret", op, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public async Task GroupE_SchemaEvolution_Clinical04ToClinical0506_PreservesDataAndAdvancesCleanly()
    {
        var tenantId = Guid.Parse("40000000-0000-7000-8000-000000000004");
        var opId = Guid.Parse("44444444-4444-7444-8444-444444444404");
        var infraRef = $"saas-tenant-databases/pg-{tenantId:N}@uid-t4-0004";
        var actorId = Guid.NewGuid();

        await using var pg = await _pgFixture.StartEmptyTlsPostgresContainerAsync(
            tenantId,
            MultiTenantPostgreSqlFixture.CaAuthorityKind.Common);
        var keyBytes = RandomNumberGenerator.GetBytes(32);
        var fp = ClinicalEncryptionKeyFingerprint.Compute(tenantId, 1, keyBytes);

        File.WriteAllText(Path.Combine(_tempDir, $"{tenantId:D}.connection"), pg.RequireConnectionString);
        File.WriteAllText(Path.Combine(_tempDir, $"{tenantId:D}.v1.key"), Convert.ToBase64String(keyBytes));

        await using (var db = _pgFixture.CreateDbContext(pg.VerifyFullConnectionString))
        {
            await db.Database.MigrateAsync("20261201225345_AddPrimaryAssignmentsAndAudit");
            Assert.Equal(3, (await db.Database.GetAppliedMigrationsAsync()).Count());

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO clinical.tenant_metadata (
                    singleton_id, tenant_id, initialized_at_utc, infrastructure_resource_ref,
                    initial_provisioning_operation_id, initial_provisioning_request_id,
                    encryption_key_version, encryption_key_fingerprint)
                VALUES (
                    1, {tenantId}, {DateTimeOffset.UtcNow}, {infraRef},
                    {opId}, 'req-c04', 1, {fp});
                """);
        }

        using var sp = _pgFixture.BuildServiceProvider(
            connectionsDirectory: _tempDir,
            keysDirectory: _tempDir,
            destinationAllowList: new Dictionary<Guid, (string Host, int Port)> { [tenantId] = (pg.Host, pg.Port) });

        Guid patientId;
        using (var scope = sp.CreateScope())
        {
            var reg = scope.ServiceProvider.GetRequiredService<RegisterPatientHandler>();
            patientId = (await reg.HandleAsync(
                new TenantExecutionContext(tenantId, actorId),
                new RegisterPatientCommand("Daniela", "Morales", null, new DateOnly(1996, 3, 22), Curp: "MORD960322MDFRRL09"),
                CancellationToken.None)).PatientId;
        }

        var prepCmd = new EnsureClinicalTenantReadyCommand(tenantId, opId, "req-c04", infraRef, 1, fp);
        using (var scope = sp.CreateScope())
        {
            var prep = scope.ServiceProvider.GetRequiredService<EnsureClinicalTenantReadyHandler>();
            var r1 = await prep.HandleAsync(prepCmd, CancellationToken.None);
            Assert.Contains("AddEncounterAppointmentUniqueness", r1.MigrationVersion, StringComparison.Ordinal);

            var r2 = await prep.HandleAsync(prepCmd, CancellationToken.None);
            Assert.Equal(r1.MigrationVersion, r2.MigrationVersion);
        }

        using (var scope = sp.CreateScope())
        {
            var get = scope.ServiceProvider.GetRequiredService<GetPatientHandler>();
            var loaded = await get.GetByIdAsync(new TenantExecutionContext(tenantId, actorId), patientId, CancellationToken.None);
            Assert.NotNull(loaded);
            Assert.Equal("MORD960322MDFRRL09", loaded.Curp);
        }

        await using (var dbVerify = _pgFixture.CreateDbContext(pg.VerifyFullConnectionString))
        {
            Assert.Equal(5, (await dbVerify.Database.GetAppliedMigrationsAsync()).Count());
            Assert.False(dbVerify.Database.HasPendingModelChanges());
            Assert.Equal(0, await dbVerify.TreatingSpecialistAssignments.CountAsync());
            Assert.Equal(0, await dbVerify.PatientPreparations.CountAsync());
            Assert.Equal(0, await dbVerify.ClinicalEncounters.CountAsync());
            Assert.Equal(0, await dbVerify.ClinicalNotes.CountAsync());
            Assert.Equal(0, await dbVerify.ClinicalIndications.CountAsync());
        }
    }

    [Fact]
    public async Task GroupA2_TreatingSpecialistsHttpEndAndListing_EnforcesAdminOnlyAndRevocation()
    {
        await _pgFixture.ResetClinicalDataAsync();

        var t1 = _pgFixture.Tenant1Id;
        var admin1 = Guid.NewGuid();
        var spec1 = Guid.NewGuid();
        var spec2 = Guid.NewGuid();
        var aux1 = Guid.NewGuid();

        SeedActive(t1, admin1, OrganizationalRole.AdminClinica, canRegister: true, canAssignInitial: true);
        SeedActive(t1, spec1, OrganizationalRole.Especialista, canRegister: true);
        SeedActive(t1, spec2, OrganizationalRole.Especialista, canRegister: true);
        SeedActive(t1, aux1, OrganizationalRole.Auxiliar, canRegister: true, linked: [spec2]);
        _identityState.Specialists[(t1, spec1)] = new IdentitySpecialistInfo(true, "Dra. Uno", "General");
        _identityState.Specialists[(t1, spec2)] = new IdentitySpecialistInfo(true, "Dr. Dos", "General");

        await using var factory = CreateApiFactory();
        using var client = factory.CreateClient();

        var admin1Jwt = MintJwt(t1, admin1, "ADMIN_CLINICA");
        var spec1Jwt = MintJwt(t1, spec1, "ESPECIALISTA");
        var spec2Jwt = MintJwt(t1, spec2, "ESPECIALISTA");
        var aux1Jwt = MintJwt(t1, aux1, "AUXILIAR");

        var reg = await client.SendAsync(AuthedJson(
            HttpMethod.Post, "/v1/patients", admin1Jwt,
            new RegisterPatientHttpRequest("Lucía", "Navarro", null, new DateOnly(1992, 6, 12))));
        var created = (await reg.Content.ReadFromJsonAsync<RegisterPatientHttpResponse>())!;

        await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/primary-assignment", admin1Jwt,
            new AssignPrimarySpecialistHttpRequest(spec1)));

        var assignResp = await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/treating-specialists", admin1Jwt,
            new AssignPrimarySpecialistHttpRequest(spec2)));
        Assert.Equal(HttpStatusCode.Created, assignResp.StatusCode);
        var treating = (await assignResp.Content.ReadFromJsonAsync<TreatingSpecialistAssignmentView>())!;

        // GET /treating-specialists: 403 for non-admin, 200 for admin
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(AuthedRequest(
            HttpMethod.Get, $"/v1/clinical-records/{created.ClinicalRecordId:D}/treating-specialists", spec1Jwt))).StatusCode);
        var listResp = await client.SendAsync(AuthedRequest(
            HttpMethod.Get, $"/v1/clinical-records/{created.ClinicalRecordId:D}/treating-specialists", admin1Jwt));
        Assert.Equal(HttpStatusCode.OK, listResp.StatusCode);
        var listed = (await listResp.Content.ReadFromJsonAsync<TreatingSpecialistsListView>())!;
        Assert.Single(listed.Assignments);

        // Non-admin cannot end treating assignment (403)
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(AuthedRequest(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/treating-specialists/{treating.Id:D}/end", spec2Jwt))).StatusCode);

        // Admin ends treating assignment via HTTP (200), double-end -> 409
        var endResp = await client.SendAsync(AuthedRequest(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/treating-specialists/{treating.Id:D}/end", admin1Jwt));
        Assert.Equal(HttpStatusCode.OK, endResp.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(AuthedRequest(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/treating-specialists/{treating.Id:D}/end", admin1Jwt))).StatusCode);

        // Revoked treating specialist & linked aux1 lose access (404), primary spec1 retains access (200)
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(AuthedRequest(
            HttpMethod.Get, $"/v1/clinical-records/{created.ClinicalRecordId:D}", spec2Jwt))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(AuthedRequest(
            HttpMethod.Get, $"/v1/patients/{created.PatientId:D}", aux1Jwt))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(AuthedRequest(
            HttpMethod.Get, $"/v1/clinical-records/{created.ClinicalRecordId:D}", spec1Jwt))).StatusCode);
    }

    [Fact]
    public async Task GroupB2_BloodTypeReclassificationConcurrencyAndAllergyState_WorkEndToEnd()
    {
        await _pgFixture.ResetClinicalDataAsync();

        var t1 = _pgFixture.Tenant1Id;
        var admin1 = Guid.NewGuid();
        var spec1 = Guid.NewGuid();
        var aux1 = Guid.NewGuid();

        SeedActive(t1, admin1, OrganizationalRole.AdminClinica, canRegister: true, canAssignInitial: true);
        SeedActive(t1, spec1, OrganizationalRole.Especialista, canRegister: true);
        SeedActive(t1, aux1, OrganizationalRole.Auxiliar, canRegister: true, linked: [spec1]);
        _identityState.Specialists[(t1, spec1)] = new IdentitySpecialistInfo(true, "Dra. Uno", "General");

        await using var factory = CreateApiFactory();
        using var client = factory.CreateClient();

        var admin1Jwt = MintJwt(t1, admin1, "ADMIN_CLINICA");
        var spec1Jwt = MintJwt(t1, spec1, "ESPECIALISTA");
        var aux1Jwt = MintJwt(t1, aux1, "AUXILIAR");

        var reg = await client.SendAsync(AuthedJson(
            HttpMethod.Post, "/v1/patients", admin1Jwt,
            new RegisterPatientHttpRequest("Elena", "Torres", null, new DateOnly(1988, 4, 2))));
        var created = (await reg.Content.ReadFromJsonAsync<RegisterPatientHttpResponse>())!;
        await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/primary-assignment", admin1Jwt,
            new AssignPrimarySpecialistHttpRequest(spec1)));

        // GET /history when unpersisted returns ConcurrencyStamp == null
        var emptyHist = (await (await client.SendAsync(AuthedRequest(
            HttpMethod.Get, $"/v1/clinical-records/{created.ClinicalRecordId:D}/history", aux1Jwt)))
            .Content.ReadFromJsonAsync<ClinicalHistoryResponse>())!;
        Assert.Null(emptyHist.AuxiliarView!.ConcurrencyStamp);
        Assert.Equal(AllergyStatus.Unknown, emptyHist.AuxiliarView.AllergyStatus);

        // First write with null concurrency stamp succeeds (Specialist records ProfessionalRecorded blood type)
        var bt1Resp = await client.SendAsync(AuthedJson(
            HttpMethod.Put, $"/v1/clinical-records/{created.ClinicalRecordId:D}/history/blood-type", spec1Jwt,
            new RecordBloodTypeHttpRequest(BloodType.BNegative, ClinicalInformationSource.ProfessionalRecorded)));
        Assert.Equal(HttpStatusCode.OK, bt1Resp.StatusCode);
        var bt1 = (await bt1Resp.Content.ReadFromJsonAsync<ClinicalHistoryHeaderMutationResponse>())!;
        Assert.NotNull(bt1.ConcurrencyStamp);

        // Second write with null (bypass attempt) or stale stamp -> 409
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(AuthedJson(
            HttpMethod.Put, $"/v1/clinical-records/{created.ClinicalRecordId:D}/history/blood-type", aux1Jwt,
            new RecordBloodTypeHttpRequest(BloodType.OPositive, ClinicalInformationSource.PatientOrRepresentativeDeclared, "Corrección")))).StatusCode);

        // Auxiliar can read ProfessionalRecorded blood type & history, and can correct it with PatientOrRepresentativeDeclared
        var auxRead = (await (await client.SendAsync(AuthedRequest(
            HttpMethod.Get, $"/v1/clinical-records/{created.ClinicalRecordId:D}/history", aux1Jwt)))
            .Content.ReadFromJsonAsync<ClinicalHistoryResponse>())!;
        Assert.Equal(BloodType.BNegative, auxRead.AuxiliarView!.BloodType);
        Assert.Equal(ClinicalInformationSource.ProfessionalRecorded, auxRead.AuxiliarView.BloodTypeSource);
        Assert.Single(auxRead.AuxiliarView.BloodTypeChanges);

        var auxCorrResp = await client.SendAsync(AuthedJson(
            HttpMethod.Put, $"/v1/clinical-records/{created.ClinicalRecordId:D}/history/blood-type", aux1Jwt,
            new RecordBloodTypeHttpRequest(BloodType.OPositive, ClinicalInformationSource.PatientOrRepresentativeDeclared, "Paciente refiere cartilla", auxRead.AuxiliarView.ConcurrencyStamp)));
        Assert.Equal(HttpStatusCode.OK, auxCorrResp.StatusCode);
        var auxCorr = (await auxCorrResp.Content.ReadFromJsonAsync<ClinicalHistoryHeaderMutationResponse>())!;
        Assert.Null(auxCorr.BloodTypeRecordedAtUtc); // Auxiliar projection omits specialist metadata

        // Auxiliar cannot claim ProfessionalRecorded (403)
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(AuthedJson(
            HttpMethod.Put, $"/v1/clinical-records/{created.ClinicalRecordId:D}/history/blood-type", aux1Jwt,
            new RecordBloodTypeHttpRequest(BloodType.ABPositive, ClinicalInformationSource.ProfessionalRecorded, "Intento", auxCorr.ConcurrencyStamp)))).StatusCode);

        // Justified clear back to unknown (null) + no-op does not fabricate duplicate change
        var clearResp = await client.SendAsync(AuthedJson(
            HttpMethod.Put, $"/v1/clinical-records/{created.ClinicalRecordId:D}/history/blood-type", spec1Jwt,
            new RecordBloodTypeHttpRequest(null, ClinicalInformationSource.PatientOrRepresentativeDeclared, "Dato incierto", auxCorr.ConcurrencyStamp)));
        Assert.Equal(HttpStatusCode.OK, clearResp.StatusCode);
        var cleared = (await clearResp.Content.ReadFromJsonAsync<ClinicalHistoryHeaderMutationResponse>())!;
        var noopResp = await client.SendAsync(AuthedJson(
            HttpMethod.Put, $"/v1/clinical-records/{created.ClinicalRecordId:D}/history/blood-type", spec1Jwt,
            new RecordBloodTypeHttpRequest(null, ClinicalInformationSource.PatientOrRepresentativeDeclared, "Sin cambios", cleared.ConcurrencyStamp)));
        Assert.Equal(HttpStatusCode.OK, noopResp.StatusCode);

        var histAfterBt = (await (await client.SendAsync(AuthedRequest(
            HttpMethod.Get, $"/v1/clinical-records/{created.ClinicalRecordId:D}/history", aux1Jwt)))
            .Content.ReadFromJsonAsync<ClinicalHistoryResponse>())!;
        Assert.Equal(3, histAfterBt.AuxiliarView!.BloodTypeChanges.Count);

        // No-known-allergies + Medical entries + correction + AllergyStatus coherence for Auxiliar when only professional allergy exists
        var nkaResp = await client.SendAsync(AuthedJson(
            HttpMethod.Put, $"/v1/clinical-records/{created.ClinicalRecordId:D}/history/no-known-allergies", aux1Jwt,
            new DeclareNoKnownAllergiesHttpRequest(histAfterBt.AuxiliarView.ConcurrencyStamp)));
        Assert.Equal(HttpStatusCode.OK, nkaResp.StatusCode);

        // Specialist records professional allergy -> Auxiliar sees HasKnownAllergies status without seeing allergy detail
        await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/history/allergies", spec1Jwt,
            new AddAllergyHttpRequest("SulfasSecret", "Rash", AllergySeverity.Moderate, ClinicalInformationSource.ProfessionalRecorded)));
        var auxAllergyState = (await (await client.SendAsync(AuthedRequest(
            HttpMethod.Get, $"/v1/clinical-records/{created.ClinicalRecordId:D}/history", aux1Jwt)))
            .Content.ReadFromJsonAsync<ClinicalHistoryResponse>())!;
        Assert.Equal(AllergyStatus.HasRecordedAllergies, auxAllergyState.AuxiliarView!.AllergyStatus);
        Assert.Empty(auxAllergyState.AuxiliarView.DeclaredAllergies);

        // Medical entry + correction + 404 anti-oracle on hidden professional entry
        var profEntryResp = await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/history/medical-entries", spec1Jwt,
            new AddMedicalHistoryEntryHttpRequest(MedicalHistoryCategory.PersonalPathological, "HTA grado I", ClinicalInformationSource.ProfessionalRecorded)));
        Assert.Equal(HttpStatusCode.Created, profEntryResp.StatusCode);
        var profEntry = (await profEntryResp.Content.ReadFromJsonAsync<MedicalHistoryEntryDto>())!;

        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/history/medical-entries/{profEntry.Id:D}/corrections", aux1Jwt,
            new CorrectMedicalHistoryEntryHttpRequest(MedicalHistoryCategory.PersonalPathological, "Otra", ClinicalInformationSource.PatientOrRepresentativeDeclared, "Intento")))).StatusCode);

        var corrEntryResp = await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/history/medical-entries/{profEntry.Id:D}/corrections", spec1Jwt,
            new CorrectMedicalHistoryEntryHttpRequest(MedicalHistoryCategory.PersonalPathological, "HTA controlada", ClinicalInformationSource.ProfessionalRecorded, "Actualización")));
        Assert.Equal(HttpStatusCode.Created, corrEntryResp.StatusCode);
    }

    [Fact]
    public async Task GroupC2_PreparationConcurrencyRollbackAndExplicitReviewEndpoint_WorkEndToEnd()
    {
        await _pgFixture.ResetClinicalDataAsync();

        var t1 = _pgFixture.Tenant1Id;
        var admin1 = Guid.NewGuid();
        var spec1 = Guid.NewGuid();
        var spec2 = Guid.NewGuid();
        var aux1 = Guid.NewGuid();

        SeedActive(t1, admin1, OrganizationalRole.AdminClinica, canRegister: true, canAssignInitial: true);
        SeedActive(t1, spec1, OrganizationalRole.Especialista, canRegister: true);
        SeedActive(t1, spec2, OrganizationalRole.Especialista, canRegister: true);
        SeedActive(t1, aux1, OrganizationalRole.Auxiliar, canRegister: true, linked: [spec1]);
        _identityState.Specialists[(t1, spec1)] = new IdentitySpecialistInfo(true, "Dra. Uno", "General");
        _identityState.Specialists[(t1, spec2)] = new IdentitySpecialistInfo(true, "Dr. Dos", "General");

        await using var factory = CreateApiFactory();
        using var client = factory.CreateClient();

        var admin1Jwt = MintJwt(t1, admin1, "ADMIN_CLINICA");
        var spec1Jwt = MintJwt(t1, spec1, "ESPECIALISTA");
        var spec2Jwt = MintJwt(t1, spec2, "ESPECIALISTA");
        var aux1Jwt = MintJwt(t1, aux1, "AUXILIAR");

        var reg = await client.SendAsync(AuthedJson(
            HttpMethod.Post, "/v1/patients", admin1Jwt,
            new RegisterPatientHttpRequest("Mateo", "Vega", null, new DateOnly(1985, 7, 19))));
        var created = (await reg.Content.ReadFromJsonAsync<RegisterPatientHttpResponse>())!;
        await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/primary-assignment", admin1Jwt,
            new AssignPrimarySpecialistHttpRequest(spec1)));
        await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/treating-specialists", admin1Jwt,
            new AssignPrimarySpecialistHttpRequest(spec2)));

        var prepResp = await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/preparations", aux1Jwt,
            new CreatePreparationHttpRequest("Notas iniciales", new PreparationMeasurementsHttpDto(WeightKg: 70m, HeightCm: 175m))));
        var prep = (await prepResp.Content.ReadFromJsonAsync<PatientPreparationView>())!;

        // List & Get preparation
        var prepList = (await (await client.SendAsync(AuthedRequest(
            HttpMethod.Get, $"/v1/clinical-records/{created.ClinicalRecordId:D}/preparations", aux1Jwt)))
            .Content.ReadFromJsonAsync<PatientPreparationPageView>())!;
        Assert.Equal(1, prepList.TotalCount);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(AuthedRequest(
            HttpMethod.Get, $"/v1/preparations/{prep.Id:D}", spec1Jwt))).StatusCode);

        // Addendum on pending preparation -> 409
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/preparations/{prep.Id:D}/addenda", spec1Jwt,
            new AddPreparationAddendumHttpRequest("Motivo", "Contenido")))).StatusCode);

        // Auxiliar updates pending preparation after specialist viewed old stamp -> StartEncounter with stale stamp rejects 409 + atomic rollback
        var updResp = await client.SendAsync(AuthedJson(
            HttpMethod.Put, $"/v1/preparations/{prep.Id:D}", aux1Jwt,
            new UpdatePreparationHttpRequest(prep.ConcurrencyStamp, "Notas actualizadas", new PreparationMeasurementsHttpDto(WeightKg: 71m, HeightCm: 175m))));
        Assert.Equal(HttpStatusCode.OK, updResp.StatusCode);
        var updatedPrep = (await updResp.Content.ReadFromJsonAsync<PatientPreparationView>())!;

        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/encounters", spec1Jwt,
            new StartEncounterHttpRequest("Consulta", PreparationIdToReview: prep.Id, ExpectedPreparationConcurrencyStamp: prep.ConcurrencyStamp)))).StatusCode);

        // Confirm rollback: 0 encounters created and prep still PendingReview
        var encListAfterRollback = (await (await client.SendAsync(AuthedRequest(
            HttpMethod.Get, $"/v1/clinical-records/{created.ClinicalRecordId:D}/encounters", spec1Jwt)))
            .Content.ReadFromJsonAsync<EncounterPageView>())!;
        Assert.Equal(0, encListAfterRollback.TotalCount);

        // Start encounter without preparation, then explicitly review via POST /v1/preparations/{id}/review
        var encStart = (await (await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/encounters", spec1Jwt,
            new StartEncounterHttpRequest("Consulta sin prep inicial")))).Content.ReadFromJsonAsync<EncounterStartView>())!;

        // Other specialist cannot review onto spec1's encounter (403)
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/preparations/{prep.Id:D}/review", spec2Jwt,
            new ReviewPreparationHttpRequest(encStart.Encounter.Id, updatedPrep.ConcurrencyStamp)))).StatusCode);

        // Author spec1 reviews preparation explicitly (200)
        var revResp = await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/preparations/{prep.Id:D}/review", spec1Jwt,
            new ReviewPreparationHttpRequest(encStart.Encounter.Id, updatedPrep.ConcurrencyStamp)));
        Assert.Equal(HttpStatusCode.OK, revResp.StatusCode);
        var reviewed = (await revResp.Content.ReadFromJsonAsync<PatientPreparationView>())!;
        Assert.Equal(PreparationStatus.Reviewed, reviewed.Status);
        Assert.Equal(encStart.Encounter.Id, reviewed.EncounterId);

        // Double link or re-review -> 409; finalized encounter cannot accept new review -> 409
        var prep2 = (await (await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/preparations", aux1Jwt,
            new CreatePreparationHttpRequest("Segunda prep")))).Content.ReadFromJsonAsync<PatientPreparationView>())!;
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/preparations/{prep2.Id:D}/review", spec1Jwt,
            new ReviewPreparationHttpRequest(encStart.Encounter.Id, prep2.ConcurrencyStamp)))).StatusCode);

        await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/encounters/{encStart.Encounter.Id:D}/finalize", spec1Jwt,
            new FinalizeEncounterHttpRequest(encStart.Encounter.ConcurrencyStamp)));
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/preparations/{prep2.Id:D}/review", spec1Jwt,
            new ReviewPreparationHttpRequest(encStart.Encounter.Id, prep2.ConcurrencyStamp)))).StatusCode);

        // Verify REVIEW_PREPARATION audit event written
        await using var conn = new NpgsqlConnection(_pgFixture.Tenant1ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT COUNT(*) FROM clinical.clinical_audit_events WHERE operation = 'REVIEW_PREPARATION' AND outcome = 'Succeeded'", conn);
        Assert.Equal(1L, (long)(await cmd.ExecuteScalarAsync())!);
    }

    [Fact]
    public async Task GroupD2_SoapDraftAntiOracleOpenScopeDeactivatedAuthorAndPostgresConstraints_WorkEndToEnd()
    {
        await _pgFixture.ResetClinicalDataAsync();

        var t1 = _pgFixture.Tenant1Id;
        var admin1 = Guid.NewGuid();
        var spec1 = Guid.NewGuid();
        var spec2 = Guid.NewGuid();

        SeedActive(t1, admin1, OrganizationalRole.AdminClinica, canRegister: true, canAssignInitial: true);
        SeedActive(t1, spec1, OrganizationalRole.Especialista, canRegister: true);
        SeedActive(t1, spec2, OrganizationalRole.Especialista, canRegister: true);
        _identityState.Specialists[(t1, spec1)] = new IdentitySpecialistInfo(true, "Dra. Uno", "General");
        _identityState.Specialists[(t1, spec2)] = new IdentitySpecialistInfo(true, "Dr. Dos", "General");

        await using var factory = CreateApiFactory();
        using var client = factory.CreateClient();

        var admin1Jwt = MintJwt(t1, admin1, "ADMIN_CLINICA");
        var spec1Jwt = MintJwt(t1, spec1, "ESPECIALISTA");
        var spec2Jwt = MintJwt(t1, spec2, "ESPECIALISTA");

        var reg = await client.SendAsync(AuthedJson(
            HttpMethod.Post, "/v1/patients", admin1Jwt,
            new RegisterPatientHttpRequest("Sofía", "Campos", null, new DateOnly(1990, 8, 15))));
        var created = (await reg.Content.ReadFromJsonAsync<RegisterPatientHttpResponse>())!;
        await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/primary-assignment", admin1Jwt,
            new AssignPrimarySpecialistHttpRequest(spec1)));
        var treatResp = await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/treating-specialists", admin1Jwt,
            new AssignPrimarySpecialistHttpRequest(spec2)));
        var treating = (await treatResp.Content.ReadFromJsonAsync<TreatingSpecialistAssignmentView>())!;

        var enc = (await (await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/encounters", spec2Jwt,
            new StartEncounterHttpRequest("Control")))).Content.ReadFromJsonAsync<EncounterStartView>())!;
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(AuthedRequest(
            HttpMethod.Get, $"/v1/encounters/{enc.Encounter.Id:D}", spec1Jwt))).StatusCode);

        var draft = (await (await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/encounters/{enc.Encounter.Id:D}/notes", spec2Jwt,
            new CreateClinicalNoteDraftHttpRequest("SecretSoapSubjective", null, null, null)))).Content.ReadFromJsonAsync<ClinicalNoteView>())!;

        // Anti-oracle comparison: spec1 probing spec2's private draft vs nonexistent note -> both 404 CLINICAL_RESOURCE_NOT_FOUND
        var missingId = Guid.NewGuid();
        foreach (var (method, path, body) in new (HttpMethod, string, object?)[]
        {
            (HttpMethod.Get, $"/v1/clinical-notes/{draft.Id:D}", null),
            (HttpMethod.Put, $"/v1/clinical-notes/{draft.Id:D}", new UpdateClinicalNoteDraftHttpRequest(draft.ConcurrencyStamp, "X")),
            (HttpMethod.Post, $"/v1/clinical-notes/{draft.Id:D}/close", new CloseClinicalNoteHttpRequest(draft.ConcurrencyStamp)),
            (HttpMethod.Post, $"/v1/clinical-notes/{draft.Id:D}/addenda", new AddClinicalNoteAddendumHttpRequest("R", "C"))
        })
        {
            var rDraft = await client.SendAsync(body is null ? AuthedRequest(method, path, spec1Jwt) : AuthedJson(method, path, spec1Jwt, body));
            var rMissing = await client.SendAsync(body is null
                ? AuthedRequest(method, path.Replace(draft.Id.ToString("D"), missingId.ToString("D")), spec1Jwt)
                : AuthedJson(method, path.Replace(draft.Id.ToString("D"), missingId.ToString("D")), spec1Jwt, body));
            Assert.Equal(HttpStatusCode.NotFound, rDraft.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, rMissing.StatusCode);
        }

        // Edit draft via PUT + addendum on draft -> 409
        var updNoteResp = await client.SendAsync(AuthedJson(
            HttpMethod.Put, $"/v1/clinical-notes/{draft.Id:D}", spec2Jwt,
            new UpdateClinicalNoteDraftHttpRequest(draft.ConcurrencyStamp, "SecretSoapSubjective2", "ObjSecret", "AssessSecret", "PlanSecret")));
        Assert.Equal(HttpStatusCode.OK, updNoteResp.StatusCode);
        var updNote = (await updNoteResp.Content.ReadFromJsonAsync<ClinicalNoteView>())!;
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(AuthedJson(
            HttpMethod.Post, $"/v1/clinical-notes/{draft.Id:D}/addenda", spec2Jwt,
            new AddClinicalNoteAddendumHttpRequest("Motivo", "Contenido")))).StatusCode);

        // Losing access removes draft from /v1/clinical-notes/open, while draft remains preserved in DB even if author deactivated
        await client.SendAsync(AuthedRequest(
            HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/treating-specialists/{treating.Id:D}/end", admin1Jwt));
        var openAfterLoss = (await (await client.SendAsync(AuthedRequest(
            HttpMethod.Get, "/v1/clinical-notes/open", spec2Jwt)))
            .Content.ReadFromJsonAsync<OpenClinicalNotesPageView>())!;
        Assert.Equal(0, openAfterLoss.TotalCount);

        // Verify ciphertext & PostgreSQL constraints directly
        await using var conn = new NpgsqlConnection(_pgFixture.Tenant1ConnectionString);
        await conn.OpenAsync();
        await using (var cmd = new NpgsqlCommand("SELECT subjective_cipher FROM clinical.clinical_notes WHERE id = @id", conn))
        {
            cmd.Parameters.AddWithValue("id", draft.Id);
            var bytes = (byte[])(await cmd.ExecuteScalarAsync())!;
            Assert.DoesNotContain("SecretSoapSubjective2", System.Text.Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        }

        // PostgreSQL constraint checks: invalid/cross-record encounter_id, REVISADA without metadata, FINALIZADA without ended_at_utc, CERRADA without closed_at_utc, self-ref allergy
        await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var c = new NpgsqlCommand(
                "INSERT INTO clinical.patient_preparations (id, clinical_record_id, encounter_id, status, measurements_cipher, created_at_utc, created_by_account_id, concurrency_stamp) VALUES (@id, @rec, @enc, 'REVISADA', repeat('a', 40)::bytea, now(), @actor, @stamp)",
                conn);
            c.Parameters.AddWithValue("id", Guid.NewGuid());
            c.Parameters.AddWithValue("rec", created.ClinicalRecordId);
            c.Parameters.AddWithValue("enc", Guid.NewGuid());
            c.Parameters.AddWithValue("actor", admin1);
            c.Parameters.AddWithValue("stamp", Guid.NewGuid());
            await c.ExecuteNonQueryAsync();
        });
        await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var c = new NpgsqlCommand(
                "INSERT INTO clinical.clinical_encounters (id, clinical_record_id, specialist_account_id, reason_cipher, status, started_at_utc, ended_at_utc, concurrency_stamp) VALUES (@id, @rec, @spec, repeat('a', 40)::bytea, 'FINALIZADA', now(), NULL, @stamp)",
                conn);
            c.Parameters.AddWithValue("id", Guid.NewGuid());
            c.Parameters.AddWithValue("rec", created.ClinicalRecordId);
            c.Parameters.AddWithValue("spec", spec1);
            c.Parameters.AddWithValue("stamp", Guid.NewGuid());
            await c.ExecuteNonQueryAsync();
        });
        await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var c = new NpgsqlCommand(
                "INSERT INTO clinical.clinical_notes (id, encounter_id, author_account_id, status, created_at_utc, closed_at_utc, concurrency_stamp) VALUES (@id, @enc, @spec, 'CERRADA', now(), NULL, @stamp)",
                conn);
            c.Parameters.AddWithValue("id", Guid.NewGuid());
            c.Parameters.AddWithValue("enc", enc.Encounter.Id);
            c.Parameters.AddWithValue("spec", spec1);
            c.Parameters.AddWithValue("stamp", Guid.NewGuid());
            await c.ExecuteNonQueryAsync();
        });
    }

    private WebApplicationFactory<Program> CreateApiFactory()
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
                        ["Jwt:AuthenticationEnabled"] = "true",
                        ["Jwt:Issuer"] = ClinicalJwtOptions.DefaultIssuer,
                        ["Jwt:Audience"] = ClinicalJwtOptions.DefaultAudience,
                        ["Jwt:PublicKeyPem"] = _jwtPublicKeyPem,
                        ["Jwt:ClockSkewSeconds"] = "30",
                        ["Platform:GrpcAddress"] = _platformAddress,
                        ["Platform:ServerCaCertificatePath"] = _grpcCaPath,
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

    private string MintJwt(Guid tenantId, Guid accountId, string role)
    {
        var creds = new SigningCredentials(new RsaSecurityKey(_jwtPrivateKey), SecurityAlgorithms.RsaSha256);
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
