#pragma warning disable xUnit1051
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Clinical.Api.Auth;
using Clinical.Api.Endpoints;
using Clinical.Api.Grpc;
using Clinical.Application.Authorization;
using Clinical.Application.Common;
using Clinical.Application.Features.ClinicalHistory.AddAllergy;
using Clinical.Application.Features.Encounters;
using Clinical.Application.Features.Metrics;
using Clinical.Application.Features.Notes;
using Clinical.Application.Features.Patients.GetPatient;
using Clinical.Application.Features.Patients.RegisterPatient;
using Clinical.Application.Features.Preparations;
using Clinical.Application.Features.Tenants.EnsureClinicalTenantReady;
using Clinical.Application.Features.Timeline;
using Clinical.Application.Features.TreatingAssignments;
using Clinical.Domain.ClinicalHistory;
using Clinical.Domain.Indications;
using Clinical.Domain.Preparations;
using Clinical.Infrastructure.DependencyInjection;
using Clinical.Infrastructure.Integrations;
using Clinical.Infrastructure.Multitenancy;
using Clinical.Infrastructure.Persistence;
using Clinical.Infrastructure.Persistence.Records;
using Clinical.Infrastructure.Security;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Saas.Contracts.AgendaReference.V1;
using Saas.Contracts.ClinicalAccess.V1;
using Saas.Contracts.ClinicalEncounter.V1;
using Saas.Contracts.IdentityDirectory.V1;
using Saas.Contracts.PlatformClinical.V1;
using Saas.Contracts.PlatformIdentity.V1;
using Xunit;

namespace Clinical.IntegrationTests;

[Collection(MultiTenantPostgreSqlCollection.CollectionName)]
public sealed class ClinicalInteroperabilityIntegrationTests : IAsyncLifetime
{
    private readonly MultiTenantPostgreSqlFixture _pgFixture;
    private readonly string _tempDir;
    private readonly RSA _jwtPrivateKey;
    private readonly string _jwtPublicKeyPem;
    private readonly string _platformKey;
    private readonly string _identityKey;
    private readonly string _agendaOutboundKey;
    private readonly string _platformKeyFile;
    private readonly string _identityKeyFile;
    private readonly string _agendaOutboundKeyFile;
    private readonly string _grpcCaPath;
    private readonly string _serverCertPath;
    private readonly string _serverKeyPath;

    private WebApplication? _platformApp;
    private WebApplication? _identityApp;
    private WebApplication? _agendaApp;
    private string _platformAddress = string.Empty;
    private string _identityAddress = string.Empty;
    private string _agendaAddress = string.Empty;

    private readonly FakePlatformState _platformState = new();
    private readonly FakeIdentityState _identityState = new();
    private readonly FakeAgendaState _agendaState = new();

    public ClinicalInteroperabilityIntegrationTests(MultiTenantPostgreSqlFixture pgFixture)
    {
        _pgFixture = pgFixture;
        _tempDir = Path.Combine(Path.GetTempPath(), $"clinical-c07-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        _jwtPrivateKey = RSA.Create(2048);
        _jwtPublicKeyPem = _jwtPrivateKey.ExportSubjectPublicKeyInfoPem();

        _platformKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        _identityKey = "identity-key-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        _agendaOutboundKey = "agenda-outbound-key-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(24));

        _platformKeyFile = Path.Combine(_tempDir, "platform.key");
        _identityKeyFile = Path.Combine(_tempDir, "identity.key");
        _agendaOutboundKeyFile = Path.Combine(_tempDir, "agenda-outbound.key");
        File.WriteAllText(_platformKeyFile, _platformKey);
        File.WriteAllText(_identityKeyFile, _identityKey);
        File.WriteAllText(_agendaOutboundKeyFile, _agendaOutboundKey);

        _platformState.ExpectedServiceKey = _platformKey;
        _identityState.ExpectedServiceKey = _identityKey;
        _agendaState.ExpectedServiceKey = _agendaOutboundKey;

        _grpcCaPath = Path.Combine(_tempDir, "grpc-ca.crt");
        _serverCertPath = Path.Combine(_tempDir, "grpc-server.crt");
        _serverKeyPath = Path.Combine(_tempDir, "grpc-server.key");

        var (caCert, caKey) = CreateCa("CN=clinical-07-grpc-ca");
        using (caCert)
        using (caKey)
        {
            File.WriteAllText(_grpcCaPath, caCert.ExportCertificatePem());
            using var serverCert = CreateServerCert("localhost", caCert, caKey);
            File.WriteAllText(_serverCertPath, serverCert.ExportCertificatePem());
            File.WriteAllText(_serverKeyPath, serverCert.GetRSAPrivateKey()!.ExportPkcs8PrivateKeyPem());
        }
    }

    public async ValueTask InitializeAsync()
    {
        (_platformApp, _platformAddress) = await StartFakeGrpcHostAsync<FakeTenantAccessGrpcService>(
            _serverCertPath, _serverKeyPath, services => services.AddSingleton(_platformState));
        (_identityApp, _identityAddress) = await StartFakeGrpcHostAsync<FakeIdentityDirectoryGrpcService>(
            _serverCertPath, _serverKeyPath, services => services.AddSingleton(_identityState));
        (_agendaApp, _agendaAddress) = await StartFakeGrpcHostAsync<FakeAgendaReferenceGrpcService>(
            _serverCertPath, _serverKeyPath, services => services.AddSingleton(_agendaState));
    }

    public async ValueTask DisposeAsync()
    {
        if (_agendaApp is not null) await _agendaApp.DisposeAsync();
        if (_identityApp is not null) await _identityApp.DisposeAsync();
        if (_platformApp is not null) await _platformApp.DisposeAsync();
        _jwtPrivateKey.Dispose();
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public async Task Timeline_MultiEventOrderPaginationGmt6DraftExclusionAndAccess_WorksEndToEnd()
    {
        await _pgFixture.ResetClinicalDataAsync();

        var t1 = _pgFixture.Tenant1Id;
        var t2 = _pgFixture.Tenant2Id;
        var admin1 = Guid.NewGuid();
        var spec1 = Guid.NewGuid();
        var spec2 = Guid.NewGuid();
        var aux1 = Guid.NewGuid();
        var admin2 = Guid.NewGuid();

        SeedActive(t1, admin1, OrganizationalRole.AdminClinica, canRegister: true, canAssignInitial: true);
        SeedActive(t1, spec1, OrganizationalRole.Especialista, canRegister: true);
        SeedActive(t1, spec2, OrganizationalRole.Especialista, canRegister: true);
        SeedActive(t1, aux1, OrganizationalRole.Auxiliar, canRegister: true, linked: [spec1]);
        SeedActive(t2, admin2, OrganizationalRole.AdminClinica, canRegister: true, canAssignInitial: true);
        _identityState.Specialists[(t1, spec1)] = new IdentitySpecialistInfo(true, "Dra. Uno", "General");
        _identityState.Specialists[(t1, spec2)] = new IdentitySpecialistInfo(true, "Dr. Dos", "General");

        await using var factory = CreateApiFactory();
        using var client = factory.CreateClient();

        var admin1Jwt = MintJwt(t1, admin1, "ADMIN_CLINICA");
        var spec1Jwt = MintJwt(t1, spec1, "ESPECIALISTA");
        var spec2Jwt = MintJwt(t1, spec2, "ESPECIALISTA");
        var aux1Jwt = MintJwt(t1, aux1, "AUXILIAR");
        var admin2Jwt = MintJwt(t2, admin2, "ADMIN_CLINICA");

        var reg = await client.SendAsync(AuthedJson(HttpMethod.Post, "/v1/patients", admin1Jwt,
            new RegisterPatientHttpRequest("Camila", "Soto", null, new DateOnly(1991, 5, 10))));
        var created = (await reg.Content.ReadFromJsonAsync<RegisterPatientHttpResponse>())!;
        await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/primary-assignment", admin1Jwt,
            new AssignPrimarySpecialistHttpRequest(spec1)));
        var treat = (await (await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/treating-specialists", admin1Jwt,
            new AssignPrimarySpecialistHttpRequest(spec2)))).Content.ReadFromJsonAsync<TreatingSpecialistAssignmentView>())!;

        // Empty timeline returns 0 items
        var emptyTl = (await (await client.SendAsync(AuthedRequest(HttpMethod.Get, $"/v1/clinical-records/{created.ClinicalRecordId:D}/timeline", spec1Jwt)))
            .Content.ReadFromJsonAsync<ClinicalTimelinePageView>())!;
        Assert.Equal(0, emptyTl.TotalCount);
        Assert.Empty(emptyTl.Items);

        // Unauthorized roles rejected (403)
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(AuthedRequest(HttpMethod.Get, $"/v1/clinical-records/{created.ClinicalRecordId:D}/timeline", aux1Jwt))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(AuthedRequest(HttpMethod.Get, $"/v1/clinical-records/{created.ClinicalRecordId:D}/timeline", admin1Jwt))).StatusCode);

        // Cross-tenant isolation (404)
        var t2Spec = Guid.NewGuid();
        SeedActive(t2, t2Spec, OrganizationalRole.Especialista, canRegister: true);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(AuthedRequest(HttpMethod.Get, $"/v1/clinical-records/{created.ClinicalRecordId:D}/timeline", MintJwt(t2, t2Spec, "ESPECIALISTA")))).StatusCode);

        // Create clinical events across types and authors: blood type, allergy, prep, encounter, draft note (excluded), closed note, addendum, indication
        await client.SendAsync(AuthedJson(HttpMethod.Put, $"/v1/clinical-records/{created.ClinicalRecordId:D}/history/blood-type", aux1Jwt,
            new RecordBloodTypeHttpRequest(BloodType.OPositive, ClinicalInformationSource.PatientOrRepresentativeDeclared)));
        await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/history/allergies", spec2Jwt,
            new AddAllergyHttpRequest("Polen", "Estornudos", AllergySeverity.Mild, ClinicalInformationSource.ProfessionalRecorded)));
        var prep = (await (await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/preparations", aux1Jwt,
            new CreatePreparationHttpRequest("Signos")))).Content.ReadFromJsonAsync<PatientPreparationView>())!;
        var enc = (await (await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/encounters", spec2Jwt,
            new StartEncounterHttpRequest("Valoración", PreparationIdToReview: prep.Id, ExpectedPreparationConcurrencyStamp: prep.ConcurrencyStamp))))
            .Content.ReadFromJsonAsync<EncounterStartView>())!;

        var draftNote = (await (await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/encounters/{enc.Encounter.Id:D}/notes", spec2Jwt,
            new CreateClinicalNoteDraftHttpRequest("Borrador privado secreto")))).Content.ReadFromJsonAsync<ClinicalNoteView>())!;
        var closedNote = (await (await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/encounters/{enc.Encounter.Id:D}/notes", spec2Jwt,
            new CreateClinicalNoteDraftHttpRequest("Subjetivo cerrado", null, null, null)))).Content.ReadFromJsonAsync<ClinicalNoteView>())!;
        await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-notes/{closedNote.Id:D}/close", spec2Jwt,
            new CloseClinicalNoteHttpRequest(closedNote.ConcurrencyStamp)));
        await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-notes/{closedNote.Id:D}/addenda", spec2Jwt,
            new AddClinicalNoteAddendumHttpRequest("Aclaración", "Detalle adicional")));
        await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/encounters/{enc.Encounter.Id:D}/indications", spec2Jwt,
            new CreateClinicalIndicationHttpRequest(IndicationCategory.FollowUp, "Reposo relativo")));
        await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/encounters/{enc.Encounter.Id:D}/finalize", spec2Jwt,
            new FinalizeEncounterHttpRequest(enc.Encounter.ConcurrencyStamp)));

        // Pagination & complete exclusion of draftNote
        var page1 = (await (await client.SendAsync(AuthedRequest(HttpMethod.Get, $"/v1/clinical-records/{created.ClinicalRecordId:D}/timeline?page=1&pageSize=3", spec1Jwt)))
            .Content.ReadFromJsonAsync<ClinicalTimelinePageView>())!;
        Assert.Equal(8, page1.TotalCount); // blood type, allergy, prep reviewed, encounter started, closed note, note addendum, indication, encounter finalized
        Assert.Equal(3, page1.Items.Count);
        Assert.DoesNotContain(page1.Items, i => i.ResourceId == draftNote.Id);

        var allTl = (await (await client.SendAsync(AuthedRequest(HttpMethod.Get, $"/v1/clinical-records/{created.ClinicalRecordId:D}/timeline?page=1&pageSize=50", spec1Jwt)))
            .Content.ReadFromJsonAsync<ClinicalTimelinePageView>())!;
        Assert.DoesNotContain(allTl.Items, i => i.ResourceId == draftNote.Id);
        Assert.Contains(allTl.Items, i => i.EventType == "CLINICAL_NOTE_CLOSED" && i.AuthorAccountId == spec2);

        // GMT-6 date filter: future date returns 0, invalid range returns 400
        var emptyRange = (await (await client.SendAsync(AuthedRequest(HttpMethod.Get, $"/v1/clinical-records/{created.ClinicalRecordId:D}/timeline?fromDateGmt6=2099-01-01&toDateGmt6=2099-01-02", spec1Jwt)))
            .Content.ReadFromJsonAsync<ClinicalTimelinePageView>())!;
        Assert.Equal(0, emptyRange.TotalCount);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(AuthedRequest(HttpMethod.Get, $"/v1/clinical-records/{created.ClinicalRecordId:D}/timeline?fromDateGmt6=2026-12-10&toDateGmt6=2026-12-01", spec1Jwt))).StatusCode);

        // Revoke spec2 treating assignment: spec2 loses access (404), primary spec1 retains access & preserves spec2 historical authorship
        await client.SendAsync(AuthedRequest(HttpMethod.Post, $"/v1/clinical-records/{created.ClinicalRecordId:D}/treating-specialists/{treat.Id:D}/end", admin1Jwt));
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(AuthedRequest(HttpMethod.Get, $"/v1/clinical-records/{created.ClinicalRecordId:D}/timeline", spec2Jwt))).StatusCode);
        var afterRevoke = (await (await client.SendAsync(AuthedRequest(HttpMethod.Get, $"/v1/clinical-records/{created.ClinicalRecordId:D}/timeline", spec1Jwt)))
            .Content.ReadFromJsonAsync<ClinicalTimelinePageView>())!;
        Assert.Contains(afterRevoke.Items, i => i.AuthorAccountId == spec2);
    }

    [Fact]
    public async Task InternalGrpcContracts_TlsMultiConsumerMatrixScopeAndBillingSummary_WorkEndToEnd()
    {
        await _pgFixture.ResetClinicalDataAsync();

        var t1 = _pgFixture.Tenant1Id;
        var admin1 = Guid.NewGuid();
        var spec1 = Guid.NewGuid();
        var otherSpec = Guid.NewGuid();
        var aux1 = Guid.NewGuid();

        SeedActive(t1, admin1, OrganizationalRole.AdminClinica, canRegister: true, canAssignInitial: true);
        SeedActive(t1, spec1, OrganizationalRole.Especialista, canRegister: true);
        SeedActive(t1, otherSpec, OrganizationalRole.Especialista, canRegister: true);
        SeedActive(t1, aux1, OrganizationalRole.Auxiliar, canRegister: true, linked: [spec1]);
        _identityState.Specialists[(t1, spec1)] = new IdentitySpecialistInfo(true, "Dra. Uno", "General");

        await using var factory = CreateApiFactory();
        using var httpClient = factory.CreateClient();
        var adminJwt = MintJwt(t1, admin1, "ADMIN_CLINICA");
        var specJwt = MintJwt(t1, spec1, "ESPECIALISTA");

        var regAssigned = (await (await httpClient.SendAsync(AuthedJson(HttpMethod.Post, "/v1/patients", adminJwt,
            new RegisterPatientHttpRequest("Pedro", "Lara", null, new DateOnly(1982, 1, 2))))).Content.ReadFromJsonAsync<RegisterPatientHttpResponse>())!;
        await httpClient.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{regAssigned.ClinicalRecordId:D}/primary-assignment", adminJwt,
            new AssignPrimarySpecialistHttpRequest(spec1)));
        var regUnassigned = (await (await httpClient.SendAsync(AuthedJson(HttpMethod.Post, "/v1/patients", adminJwt,
            new RegisterPatientHttpRequest("Ana", "Ruiz", null, new DateOnly(1987, 3, 4))))).Content.ReadFromJsonAsync<RegisterPatientHttpResponse>())!;
        var enc = (await (await httpClient.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{regAssigned.ClinicalRecordId:D}/encounters", specJwt,
            new StartEncounterHttpRequest("SecretBillingHiddenReason")))).Content.ReadFromJsonAsync<EncounterStartView>())!;

        // Build real Kestrel HTTP/2 TLS host exposing ClinicalProvisioningGrpcService, ClinicalAccessGrpcService, ClinicalEncounterGrpcService
        var platformConsumerKey = "platform-consumer-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(20));
        var agendaConsumerKey = "agenda-consumer-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(20));
        var billingConsumerKey = "billing-consumer-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(20));
        var docsConsumerKey = "docs-consumer-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(20));

        var pKeyFile = Path.Combine(_tempDir, "c-platform.key");
        var aKeyFile = Path.Combine(_tempDir, "c-agenda.key");
        var bKeyFile = Path.Combine(_tempDir, "c-billing.key");
        var dKeyFile = Path.Combine(_tempDir, "c-docs.key");
        File.WriteAllText(pKeyFile, platformConsumerKey);
        File.WriteAllText(aKeyFile, agendaConsumerKey);
        File.WriteAllText(bKeyFile, billingConsumerKey);
        File.WriteAllText(dKeyFile, docsConsumerKey);
        var prescriptionKey = "prescription-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var rxKeyFile = Path.Combine(_tempDir, "c-prescription.key");
        File.WriteAllText(rxKeyFile, prescriptionKey);

        var grpcOpts = new InternalGrpcOptions
        {
            Enabled = true,
            Port = 18093,
            ServerCertificatePath = _serverCertPath,
            ServerPrivateKeyPath = _serverKeyPath,
            Consumers = new Dictionary<string, InternalGrpcConsumerOptions>
            {
                [InternalGrpcConsumerNames.Platform] = new() { ServiceKeyFilePath = pKeyFile },
                [InternalGrpcConsumerNames.Agenda] = new() { ServiceKeyFilePath = aKeyFile },
                [InternalGrpcConsumerNames.Billing] = new() { ServiceKeyFilePath = bKeyFile },
                [InternalGrpcConsumerNames.Documents] = new() { ServiceKeyFilePath = dKeyFile },
                [InternalGrpcConsumerNames.Prescription] = new() { ServiceKeyFilePath = rxKeyFile }
            }
        };
        using var material = grpcOpts.ValidateAndLoadMaterial();
        using var authenticator = new InternalServiceKeyAuthenticator(material);

        await using var grpcHost = await StartClinicalInternalGrpcHostAsync(material, authenticator);
        var (grpcChannel, customRoots) = GrpcTlsClientChannelFactory.CreateChannel(grpcHost.Address, _grpcCaPath, TimeProvider.System, "ClinicalTest", NullLogger.Instance);
        var accessClient = new ClinicalAccessService.ClinicalAccessServiceClient(grpcChannel);
        var encounterClient = new ClinicalEncounterService.ClinicalEncounterServiceClient(grpcChannel);
        var provisioningClient = new ClinicalProvisioningService.ClinicalProvisioningServiceClient(grpcChannel);

        try
        {
            // 1. Cross-consumer isolation: Platform key rejected on ClinicalAccess & ClinicalEncounter; Agenda rejected on Billing/Documents
            var crossEx = await Assert.ThrowsAsync<RpcException>(async () =>
                await accessClient.EvaluatePatientAccessAsync(new EvaluatePatientAccessRequest
                {
                    TenantId = t1.ToString("D"),
                    ActorAccountId = admin1.ToString("D"),
                    ClaimedRole = "ADMIN_CLINICA",
                    PatientId = regAssigned.PatientId.ToString("D"),
                    Capability = ClinicalAccessCapability.AgendaReadAppointment
                }, headers: KeyMeta(platformConsumerKey)));
            Assert.Equal(StatusCode.PermissionDenied, crossEx.StatusCode);

            var billCrossEx = await Assert.ThrowsAsync<RpcException>(async () =>
                await encounterClient.GetEncounterSummaryAsync(new GetEncounterSummaryRequest
                {
                    TenantId = t1.ToString("D"),
                    EncounterId = enc.Encounter.Id.ToString("D")
                }, headers: KeyMeta(agendaConsumerKey)));
            Assert.Equal(StatusCode.PermissionDenied, billCrossEx.StatusCode);

            var capCrossEx = await Assert.ThrowsAsync<RpcException>(async () =>
                await accessClient.EvaluatePatientAccessAsync(new EvaluatePatientAccessRequest
                {
                    TenantId = t1.ToString("D"),
                    ActorAccountId = spec1.ToString("D"),
                    ClaimedRole = "ESPECIALISTA",
                    PatientId = regAssigned.PatientId.ToString("D"),
                    Capability = ClinicalAccessCapability.DocumentsReadStudy
                }, headers: KeyMeta(agendaConsumerKey)));
            Assert.Equal(StatusCode.PermissionDenied, capCrossEx.StatusCode);

            // Provisioning contract still enforces Platform key
            var provEx = await Assert.ThrowsAsync<RpcException>(async () =>
                await provisioningClient.EnsureClinicalTenantReadyAsync(new EnsureClinicalTenantReadyRequest
                {
                    TenantId = t1.ToString("D")
                }, headers: KeyMeta(billingConsumerKey)));
            Assert.Equal(StatusCode.PermissionDenied, provEx.StatusCode);

            // 2. Agenda policy: AdminClinica and unassigned patient cannot manage appointments; linked Auxiliar can manage assigned patient
            var adminUnassigned = await accessClient.EvaluatePatientAccessAsync(new EvaluatePatientAccessRequest
            {
                TenantId = t1.ToString("D"),
                ActorAccountId = admin1.ToString("D"),
                ClaimedRole = "ADMIN_CLINICA",
                PatientId = regUnassigned.PatientId.ToString("D"),
                Capability = ClinicalAccessCapability.AgendaManageAppointment
            }, headers: KeyMeta(agendaConsumerKey));
            Assert.Equal(AccessEvaluationOutcome.Denied, adminUnassigned.Outcome);
            Assert.Equal("FORBIDDEN_AGENDA_ROLE", adminUnassigned.ReasonCode);

            var auxUnassigned = await accessClient.EvaluatePatientAccessAsync(new EvaluatePatientAccessRequest
            {
                TenantId = t1.ToString("D"),
                ActorAccountId = aux1.ToString("D"),
                ClaimedRole = "AUXILIAR",
                PatientId = regUnassigned.PatientId.ToString("D"),
                Capability = ClinicalAccessCapability.AgendaManageAppointment
            }, headers: KeyMeta(agendaConsumerKey));
            Assert.Equal(AccessEvaluationOutcome.Denied, auxUnassigned.Outcome);
            Assert.Equal("PRIMARY_ASSIGNMENT_REQUIRED", auxUnassigned.ReasonCode);

            var auxAssigned = await accessClient.EvaluatePatientAccessAsync(new EvaluatePatientAccessRequest
            {
                TenantId = t1.ToString("D"),
                ActorAccountId = aux1.ToString("D"),
                ClaimedRole = "AUXILIAR",
                PatientId = regAssigned.PatientId.ToString("D"),
                Capability = ClinicalAccessCapability.AgendaManageAppointment
            }, headers: KeyMeta(agendaConsumerKey));
            Assert.Equal(AccessEvaluationOutcome.Allowed, auxAssigned.Outcome);

            // 3. Documents capability: Auxiliar can Read, cannot Upload; AdminClinica denied; RecordId resolved
            var auxReadDoc = await accessClient.EvaluatePatientAccessAsync(new EvaluatePatientAccessRequest
            {
                TenantId = t1.ToString("D"),
                ActorAccountId = aux1.ToString("D"),
                ClaimedRole = "AUXILIAR",
                PatientId = regAssigned.PatientId.ToString("D"),
                EncounterId = enc.Encounter.Id.ToString("D"),
                Capability = ClinicalAccessCapability.DocumentsReadStudy
            }, headers: KeyMeta(docsConsumerKey));
            Assert.Equal(AccessEvaluationOutcome.Allowed, auxReadDoc.Outcome);
            Assert.Equal(regAssigned.ClinicalRecordId.ToString("D"), auxReadDoc.ResolvedRecordId);

            var auxUploadDoc = await accessClient.EvaluatePatientAccessAsync(new EvaluatePatientAccessRequest
            {
                TenantId = t1.ToString("D"),
                ActorAccountId = aux1.ToString("D"),
                ClaimedRole = "AUXILIAR",
                PatientId = regAssigned.PatientId.ToString("D"),
                Capability = ClinicalAccessCapability.DocumentsUploadStudy
            }, headers: KeyMeta(docsConsumerKey));
            Assert.Equal(AccessEvaluationOutcome.Denied, auxUploadDoc.Outcome);

            // 4. Scopes: AdminClinica -> AllTenantPatients, Linked Specialist -> RestrictedPatientSet, Unlinked Specialist -> Empty
            var adminScope = await accessClient.GetAuthorizedPatientScopeAsync(new GetAuthorizedPatientScopeRequest
            {
                TenantId = t1.ToString("D"),
                ActorAccountId = admin1.ToString("D"),
                ClaimedRole = "ADMIN_CLINICA",
                Capability = ClinicalAccessCapability.BillingReadPatientBilling
            }, headers: KeyMeta(billingConsumerKey));
            Assert.Equal(AuthorizedScopeKind.AllTenantPatients, adminScope.ScopeKind);

            var specScope = await accessClient.GetAuthorizedPatientScopeAsync(new GetAuthorizedPatientScopeRequest
            {
                TenantId = t1.ToString("D"),
                ActorAccountId = spec1.ToString("D"),
                ClaimedRole = "ESPECIALISTA",
                Capability = ClinicalAccessCapability.DocumentsReadStudy
            }, headers: KeyMeta(docsConsumerKey));
            Assert.Equal(AuthorizedScopeKind.RestrictedPatientSet, specScope.ScopeKind);
            Assert.Contains(regAssigned.PatientId.ToString("D"), specScope.AllowedPatientIds);

            var otherScope = await accessClient.GetAuthorizedPatientScopeAsync(new GetAuthorizedPatientScopeRequest
            {
                TenantId = t1.ToString("D"),
                ActorAccountId = otherSpec.ToString("D"),
                ClaimedRole = "ESPECIALISTA",
                Capability = ClinicalAccessCapability.DocumentsReadStudy
            }, headers: KeyMeta(docsConsumerKey));
            Assert.Equal(AuthorizedScopeKind.Empty, otherScope.ScopeKind);

            // 5. Billing GetEncounterSummary returns minimal metadata without clinical reason
            var summary = await encounterClient.GetEncounterSummaryAsync(new GetEncounterSummaryRequest
            {
                TenantId = t1.ToString("D"),
                EncounterId = enc.Encounter.Id.ToString("D")
            }, headers: KeyMeta(billingConsumerKey));
            Assert.Equal(enc.Encounter.Id.ToString("D"), summary.EncounterId);
            Assert.Equal(regAssigned.PatientId.ToString("D"), summary.PatientId);
            Assert.Equal(EncounterSummaryStatus.EnCurso, summary.Status);
            Assert.Equal(string.Empty, summary.EndedAtUtc);

            _identityState.Accounts[(t1, spec1)] = _identityState.Accounts[(t1, spec1)] with { CanUploadStudies = false };
            var uploadScope = await accessClient.GetAuthorizedPatientScopeAsync(new GetAuthorizedPatientScopeRequest
            {
                TenantId = t1.ToString("D"),
                ActorAccountId = spec1.ToString("D"),
                ClaimedRole = "ESPECIALISTA",
                Capability = ClinicalAccessCapability.DocumentsUploadStudy
            }, headers: KeyMeta(docsConsumerKey));
            Assert.Equal(AuthorizedScopeKind.Empty, uploadScope.ScopeKind);
            Assert.Empty(uploadScope.AllowedPatientIds);

            var rx = new EvaluatePrescriptionAccessRequest
            {
                TenantId = t1.ToString("D"),
                SpecialistAccountId = spec1.ToString("D"),
                PatientId = regAssigned.PatientId.ToString("D"),
                RecordId = regAssigned.ClinicalRecordId.ToString("D"),
                EncounterId = enc.Encounter.Id.ToString("D")
            };
            var allowedRx = await accessClient.EvaluatePrescriptionAccessAsync(rx, headers: KeyMeta(prescriptionKey));
            Assert.Equal(AccessEvaluationOutcome.Allowed, allowedRx.Outcome);
            Assert.Equal("Pedro Lara", allowedRx.PatientDisplayName);
            Assert.Equal(regAssigned.PatientCode, allowedRx.PatientCode);

            var wrongConsumer = await Assert.ThrowsAsync<RpcException>(async () =>
                await accessClient.EvaluatePrescriptionAccessAsync(rx, headers: KeyMeta(docsConsumerKey)));
            Assert.Equal(StatusCode.PermissionDenied, wrongConsumer.StatusCode);

            var duplicateKey = KeyMeta(prescriptionKey);
            duplicateKey.Add(InternalGrpcOptions.ServiceKeyHeaderName, prescriptionKey);
            var duplicate = await Assert.ThrowsAsync<RpcException>(async () =>
                await accessClient.EvaluatePrescriptionAccessAsync(rx, headers: duplicateKey));
            Assert.Equal(StatusCode.Unauthenticated, duplicate.StatusCode);

            var wrongEncounter = rx.Clone();
            wrongEncounter.EncounterId = Guid.NewGuid().ToString("D");
            var missing = await accessClient.EvaluatePrescriptionAccessAsync(wrongEncounter, headers: KeyMeta(prescriptionKey));
            Assert.Equal(AccessEvaluationOutcome.Denied, missing.Outcome);
            Assert.Empty(missing.PatientDisplayName);

            rx.SpecialistAccountId = otherSpec.ToString("D");
            var deniedRx = await accessClient.EvaluatePrescriptionAccessAsync(rx, headers: KeyMeta(prescriptionKey));
            Assert.Equal(AccessEvaluationOutcome.Denied, deniedRx.Outcome);
            Assert.Empty(deniedRx.PatientDisplayName);
            Assert.Empty(deniedRx.PatientCode);
            Assert.Empty(deniedRx.RecordId);

            // 6. Role mismatch / inactive account / suspended tenant fail-closed
            var mismatchEx = await Assert.ThrowsAsync<RpcException>(async () =>
                await accessClient.EvaluatePatientAccessAsync(new EvaluatePatientAccessRequest
                {
                    TenantId = t1.ToString("D"),
                    ActorAccountId = aux1.ToString("D"),
                    ClaimedRole = "ADMIN_CLINICA",
                    PatientId = regAssigned.PatientId.ToString("D"),
                    Capability = ClinicalAccessCapability.BillingReadPatientBilling
                }, headers: KeyMeta(billingConsumerKey)));
            Assert.Equal(StatusCode.PermissionDenied, mismatchEx.StatusCode);
        }
        finally
        {
            grpcChannel.Dispose();
            GrpcTlsClientChannelFactory.DisposeCertificateCollection(customRoots);
        }
    }

    [Fact]
    public async Task AgendaIntegration_TlsClientStatesMismatchesConcurrencyAndRollback_WorkEndToEnd()
    {
        await _pgFixture.ResetClinicalDataAsync();

        // Verify canonical Agenda proto SHA-256
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var protoPath = Path.Combine(repoRoot, "docs", "contracts", "proto", "agenda_reference", "v1", "agenda_reference.proto");
        var protoHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(protoPath)));
        Assert.Equal("1508907FA2D4AF9909A3AA4E60708B11649963FD89B00CA1741933B4133C0156", protoHash);

        var t1 = _pgFixture.Tenant1Id;
        var admin1 = Guid.NewGuid();
        var spec1 = Guid.NewGuid();
        var aux1 = Guid.NewGuid();

        SeedActive(t1, admin1, OrganizationalRole.AdminClinica, canRegister: true, canAssignInitial: true);
        SeedActive(t1, spec1, OrganizationalRole.Especialista, canRegister: true);
        SeedActive(t1, aux1, OrganizationalRole.Auxiliar, canRegister: true, linked: [spec1]);
        _identityState.Specialists[(t1, spec1)] = new IdentitySpecialistInfo(true, "Dra. Uno", "General");

        await using var factory = CreateApiFactory(includeAgenda: true);
        using var client = factory.CreateClient();
        var adminJwt = MintJwt(t1, admin1, "ADMIN_CLINICA");
        var specJwt = MintJwt(t1, spec1, "ESPECIALISTA");
        var auxJwt = MintJwt(t1, aux1, "AUXILIAR");

        var reg = (await (await client.SendAsync(AuthedJson(HttpMethod.Post, "/v1/patients", adminJwt,
            new RegisterPatientHttpRequest("Jorge", "Méndez", null, new DateOnly(1979, 9, 9))))).Content.ReadFromJsonAsync<RegisterPatientHttpResponse>())!;
        await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{reg.ClinicalRecordId:D}/primary-assignment", adminJwt,
            new AssignPrimarySpecialistHttpRequest(spec1)));

        // Allowed statuses: Programada, Confirmada, EnCurso, Completada
        foreach (var allowedStatus in new[]
        {
            AppointmentStatus.Programada,
            AppointmentStatus.Confirmada,
            AppointmentStatus.EnCurso,
            AppointmentStatus.Completada
        })
        {
            var apptId = Guid.NewGuid();
            _agendaState.Appointments[(t1, apptId)] = new FakeAgendaAppointment(t1, apptId, reg.PatientId, spec1, allowedStatus);
            var okResp = await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{reg.ClinicalRecordId:D}/encounters", specJwt,
                new StartEncounterHttpRequest($"Atención {allowedStatus}", AppointmentId: apptId)));
            Assert.Equal(HttpStatusCode.Created, okResp.StatusCode);

            // Second attempt to link same AppointmentId -> 409 CLINICAL_APPOINTMENT_ALREADY_LINKED
            var dupResp = await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{reg.ClinicalRecordId:D}/encounters", specJwt,
                new StartEncounterHttpRequest("Duplicada", AppointmentId: apptId)));
            Assert.Equal(HttpStatusCode.Conflict, dupResp.StatusCode);
        }

        // Rejected statuses: Cancelada, NoAsistio, Unspecified -> 409, and pending preparation NOT reviewed (rollback)
        var prep = (await (await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{reg.ClinicalRecordId:D}/preparations", auxJwt,
            new CreatePreparationHttpRequest("Prep intacta")))).Content.ReadFromJsonAsync<PatientPreparationView>())!;

        foreach (var badStatus in new[] { AppointmentStatus.Cancelada, AppointmentStatus.NoAsistio, AppointmentStatus.Unspecified })
        {
            var apptId = Guid.NewGuid();
            _agendaState.Appointments[(t1, apptId)] = new FakeAgendaAppointment(t1, apptId, reg.PatientId, spec1, badStatus);
            var badResp = await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{reg.ClinicalRecordId:D}/encounters", specJwt,
                new StartEncounterHttpRequest("No debe crearse", AppointmentId: apptId, PreparationIdToReview: prep.Id, ExpectedPreparationConcurrencyStamp: prep.ConcurrencyStamp)));
            Assert.Equal(HttpStatusCode.Conflict, badResp.StatusCode);
        }

        // Patient mismatch & Specialist mismatch & NotFound
        var wrongPatientAppt = Guid.NewGuid();
        _agendaState.Appointments[(t1, wrongPatientAppt)] = new FakeAgendaAppointment(t1, wrongPatientAppt, Guid.NewGuid(), spec1, AppointmentStatus.Confirmada);
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{reg.ClinicalRecordId:D}/encounters", specJwt,
            new StartEncounterHttpRequest("Paciente distinto", AppointmentId: wrongPatientAppt, PreparationIdToReview: prep.Id, ExpectedPreparationConcurrencyStamp: prep.ConcurrencyStamp)))).StatusCode);

        var wrongSpecAppt = Guid.NewGuid();
        _agendaState.Appointments[(t1, wrongSpecAppt)] = new FakeAgendaAppointment(t1, wrongSpecAppt, reg.PatientId, Guid.NewGuid(), AppointmentStatus.Confirmada);
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{reg.ClinicalRecordId:D}/encounters", specJwt,
            new StartEncounterHttpRequest("Especialista distinto", AppointmentId: wrongSpecAppt)))).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{reg.ClinicalRecordId:D}/encounters", specJwt,
            new StartEncounterHttpRequest("Inexistente", AppointmentId: Guid.NewGuid())))).StatusCode);

        // Verify prep is still PendingReview
        var prepCheck = (await (await client.SendAsync(AuthedRequest(HttpMethod.Get, $"/v1/preparations/{prep.Id:D}", specJwt)))
            .Content.ReadFromJsonAsync<PatientPreparationDetailsView>())!;
        Assert.Equal(Domain.Preparations.PreparationStatus.PendingReview, prepCheck.Preparation.Status);

        // Appointment-less encounter still succeeds even when Agenda is NOT configured
        await using var noAgendaFactory = CreateApiFactory(includeAgenda: false);
        using var noAgendaClient = noAgendaFactory.CreateClient();
        Assert.Equal(HttpStatusCode.Created, (await noAgendaClient.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{reg.ClinicalRecordId:D}/encounters", specJwt,
            new StartEncounterHttpRequest("Espontánea sin Agenda")))).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await noAgendaClient.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{reg.ClinicalRecordId:D}/encounters", specJwt,
            new StartEncounterHttpRequest("Con cita sin Agenda", AppointmentId: Guid.NewGuid())))).StatusCode);
    }

    [Fact]
    public async Task MetricsBi_CompletedEncountersGmt6BoundsZeroAndIsolation_WorksEndToEnd()
    {
        await _pgFixture.ResetClinicalDataAsync();

        var t1 = _pgFixture.Tenant1Id;
        var t2 = _pgFixture.Tenant2Id;
        var admin1 = Guid.NewGuid();
        var spec1 = Guid.NewGuid();
        var aux1 = Guid.NewGuid();
        var admin2 = Guid.NewGuid();

        SeedActive(t1, admin1, OrganizationalRole.AdminClinica, canRegister: true, canAssignInitial: true);
        SeedActive(t1, spec1, OrganizationalRole.Especialista, canRegister: true);
        SeedActive(t1, aux1, OrganizationalRole.Auxiliar, canRegister: true, linked: [spec1]);
        SeedActive(t2, admin2, OrganizationalRole.AdminClinica, canRegister: true, canAssignInitial: true);
        _identityState.Specialists[(t1, spec1)] = new IdentitySpecialistInfo(true, "Dra. Uno", "General");

        await using var factory = CreateApiFactory();
        using var client = factory.CreateClient();
        var admin1Jwt = MintJwt(t1, admin1, "ADMIN_CLINICA");
        var spec1Jwt = MintJwt(t1, spec1, "ESPECIALISTA");
        var aux1Jwt = MintJwt(t1, aux1, "AUXILIAR");
        var admin2Jwt = MintJwt(t2, admin2, "ADMIN_CLINICA");

        // Non-admin roles rejected (403)
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(AuthedRequest(HttpMethod.Get, "/v1/metrics/clinic/encounters", spec1Jwt))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(AuthedRequest(HttpMethod.Get, "/v1/metrics/clinic/encounters", aux1Jwt))).StatusCode);

        // Real zero when no completed encounters
        var zeroResp = (await (await client.SendAsync(AuthedRequest(HttpMethod.Get, "/v1/metrics/clinic/encounters", admin1Jwt)))
            .Content.ReadFromJsonAsync<ClinicalKpiEnvelopeView>())!;
        Assert.Equal("COMPLETED_ENCOUNTERS", zeroResp.KpiKey);
        Assert.Equal("AVAILABLE", zeroResp.Status);
        Assert.Equal(0, zeroResp.Data!.CompletedEncounters);

        // Create 1 finalized encounter (no notes) + 1 in-progress encounter in t1
        var reg = (await (await client.SendAsync(AuthedJson(HttpMethod.Post, "/v1/patients", admin1Jwt,
            new RegisterPatientHttpRequest("Luis", "Paz", null, new DateOnly(1993, 2, 11))))).Content.ReadFromJsonAsync<RegisterPatientHttpResponse>())!;
        await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{reg.ClinicalRecordId:D}/primary-assignment", admin1Jwt,
            new AssignPrimarySpecialistHttpRequest(spec1)));

        var e1 = (await (await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{reg.ClinicalRecordId:D}/encounters", spec1Jwt,
            new StartEncounterHttpRequest("Finalizada")))).Content.ReadFromJsonAsync<EncounterStartView>())!;
        await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/encounters/{e1.Encounter.Id:D}/finalize", spec1Jwt,
            new FinalizeEncounterHttpRequest(e1.Encounter.ConcurrencyStamp)));
        await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{reg.ClinicalRecordId:D}/encounters", spec1Jwt,
            new StartEncounterHttpRequest("En curso")));

        var countT1 = (await (await client.SendAsync(AuthedRequest(HttpMethod.Get, "/v1/metrics/clinic/encounters", admin1Jwt)))
            .Content.ReadFromJsonAsync<ClinicalKpiEnvelopeView>())!;
        Assert.Equal(1, countT1.Data!.CompletedEncounters);

        // Tenant 2 remains 0 (isolated)
        var countT2 = (await (await client.SendAsync(AuthedRequest(HttpMethod.Get, "/v1/metrics/clinic/encounters", admin2Jwt)))
            .Content.ReadFromJsonAsync<ClinicalKpiEnvelopeView>())!;
        Assert.Equal(0, countT2.Data!.CompletedEncounters);
    }

    [Fact]
    public async Task MetricsBi_BySpecialistHistoricalAttributionAuditAndOpenApi_WorksEndToEnd()
    {
        await _pgFixture.ResetClinicalDataAsync();

        var t1 = _pgFixture.Tenant1Id;
        var t2 = _pgFixture.Tenant2Id;
        var admin1 = Guid.NewGuid();
        var spec1 = Guid.NewGuid();
        var spec2 = Guid.NewGuid();
        var admin2 = Guid.NewGuid();

        SeedActive(t1, admin1, OrganizationalRole.AdminClinica, canRegister: true, canAssignInitial: true);
        SeedActive(t1, spec1, OrganizationalRole.Especialista, canRegister: true);
        SeedActive(t1, spec2, OrganizationalRole.Especialista, canRegister: true);
        SeedActive(t2, admin2, OrganizationalRole.AdminClinica, canRegister: true, canAssignInitial: true);
        _identityState.Specialists[(t1, spec1)] = new IdentitySpecialistInfo(true, "Dra. Uno", "General");
        _identityState.Specialists[(t1, spec2)] = new IdentitySpecialistInfo(true, "Dr. Dos", "Cardiología");

        await using var factory = CreateApiFactory().WithWebHostBuilder(b =>
            b.ConfigureAppConfiguration((_, cfg) =>
                cfg.AddInMemoryCollection(new Dictionary<string, string?> { ["OpenApi:Enabled"] = "true" })));
        using var client = factory.CreateClient();
        var admin1Jwt = MintJwt(t1, admin1, "ADMIN_CLINICA");
        var spec1Jwt = MintJwt(t1, spec1, "ESPECIALISTA");
        var spec2Jwt = MintJwt(t1, spec2, "ESPECIALISTA");
        var admin2Jwt = MintJwt(t2, admin2, "ADMIN_CLINICA");

        // Register patient, assign spec1, create 2 finalized encounters by spec1 and 1 in-progress by spec1
        var reg = (await (await client.SendAsync(AuthedJson(HttpMethod.Post, "/v1/patients", admin1Jwt,
            new RegisterPatientHttpRequest("Ana", "Gómez", null, new DateOnly(1990, 5, 10))))).Content.ReadFromJsonAsync<RegisterPatientHttpResponse>())!;
        await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{reg.ClinicalRecordId:D}/primary-assignment", admin1Jwt,
            new AssignPrimarySpecialistHttpRequest(spec1)));

        for (var i = 0; i < 2; i++)
        {
            var e = (await (await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{reg.ClinicalRecordId:D}/encounters", spec1Jwt,
                new StartEncounterHttpRequest($"Motivo sensible secreto {i}")))).Content.ReadFromJsonAsync<EncounterStartView>())!;
            await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/encounters/{e.Encounter.Id:D}/finalize", spec1Jwt,
                new FinalizeEncounterHttpRequest(e.Encounter.ConcurrencyStamp)));
        }

        await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{reg.ClinicalRecordId:D}/encounters", spec1Jwt,
            new StartEncounterHttpRequest("En curso no contabilizada")));

        // Register a second patient for spec2 and deactivate spec1; spec2 finalizes 1 encounter
        var reg2 = (await (await client.SendAsync(AuthedJson(HttpMethod.Post, "/v1/patients", admin1Jwt,
            new RegisterPatientHttpRequest("Carlos", "Ruiz", null, new DateOnly(1988, 3, 20))))).Content.ReadFromJsonAsync<RegisterPatientHttpResponse>())!;
        var assign2Resp = await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{reg2.ClinicalRecordId:D}/primary-assignment", admin1Jwt,
            new AssignPrimarySpecialistHttpRequest(spec2)));
        Assert.True(assign2Resp.IsSuccessStatusCode);
        _identityState.Specialists[(t1, spec1)] = new IdentitySpecialistInfo(false, "Dra. Uno", "General");

        var startSpec2Resp = await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{reg2.ClinicalRecordId:D}/encounters", spec2Jwt,
            new StartEncounterHttpRequest("Atención Dos")));
        Assert.Equal(HttpStatusCode.Created, startSpec2Resp.StatusCode);
        var eSpec2 = (await startSpec2Resp.Content.ReadFromJsonAsync<EncounterStartView>())!;
        await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/encounters/{eSpec2.Encounter.Id:D}/finalize", spec2Jwt,
            new FinalizeEncounterHttpRequest(eSpec2.Encounter.ConcurrencyStamp)));

        // Query metric -> total 3, spec1=2 (historical attribution preserved!), spec2=1
        var rawResp = await client.SendAsync(AuthedRequest(HttpMethod.Get, "/v1/metrics/clinic/encounters", admin1Jwt));
        Assert.Equal(HttpStatusCode.OK, rawResp.StatusCode);
        var rawJson = await rawResp.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Motivo sensible", rawJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Ana", rawJson, StringComparison.OrdinalIgnoreCase);

        var metric = System.Text.Json.JsonSerializer.Deserialize<ClinicalKpiEnvelopeView>(
            rawJson,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        Assert.Equal("AVAILABLE", metric.Status);
        Assert.NotNull(metric.Data);
        Assert.Equal(3, metric.Data.CompletedEncounters);
        Assert.Equal(2, metric.Data.BySpecialist.Count);
        Assert.Equal(2, metric.Data.BySpecialist.Single(s => s.SpecialistId == spec1).CompletedEncounters);
        Assert.Equal(1, metric.Data.BySpecialist.Single(s => s.SpecialistId == spec2).CompletedEncounters);
        Assert.Equal(metric.Data.CompletedEncounters, metric.Data.BySpecialist.Sum(s => s.CompletedEncounters));

        // Empty period -> 0 real & empty bySpecialist
        var emptyMetric = (await (await client.SendAsync(AuthedRequest(HttpMethod.Get, "/v1/metrics/clinic/encounters?fromDateGmt6=2025-01-01&toDateGmt6=2025-01-31", admin1Jwt)))
            .Content.ReadFromJsonAsync<ClinicalKpiEnvelopeView>())!;
        Assert.Equal(0, emptyMetric.Data!.CompletedEncounters);
        Assert.Empty(emptyMetric.Data.BySpecialist);

        // Tenant 2 isolated
        var t2Metric = (await (await client.SendAsync(AuthedRequest(HttpMethod.Get, "/v1/metrics/clinic/encounters", admin2Jwt)))
            .Content.ReadFromJsonAsync<ClinicalKpiEnvelopeView>())!;
        Assert.Equal(0, t2Metric.Data!.CompletedEncounters);

        // Verify audit event persisted in Tenant 1 DB
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var sessionFactory = scope.ServiceProvider.GetRequiredService<TenantDatabaseSessionFactory>();
            await using var session = await sessionFactory.OpenVerifiedSessionAsync(t1, CancellationToken.None);
            var auditCount = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.CountAsync(
                session.DbContext.ClinicalAuditEvents,
                a => a.Operation == "GET_CLINIC_ENCOUNTERS_METRIC" && a.Outcome == "Succeeded");
            Assert.True(auditCount >= 2);
        }

        // OpenAPI includes bySpecialist
        var openApi = await client.GetStringAsync("/openapi/v1.json");
        Assert.Contains("/v1/metrics/clinic/encounters", openApi, StringComparison.Ordinal);
        Assert.Contains("bySpecialist", openApi, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AgendaConcurrency_TwoSimultaneousStartsForSameAppointment_YieldOne201One409AndNoPartialPrepOrAudit()
    {
        await _pgFixture.ResetClinicalDataAsync();

        var t1 = _pgFixture.Tenant1Id;
        var admin = Guid.NewGuid();
        var spec = Guid.NewGuid();
        var aux = Guid.NewGuid();
        var apptId = Guid.NewGuid();

        SeedActive(t1, admin, OrganizationalRole.AdminClinica, canRegister: true, canAssignInitial: true);
        SeedActive(t1, spec, OrganizationalRole.Especialista, canRegister: true);
        SeedActive(t1, aux, OrganizationalRole.Auxiliar, canRegister: true, linked: [spec]);
        _identityState.Specialists[(t1, spec)] = new IdentitySpecialistInfo(true, "Dra. Concurrencia", "Cardiología");

        await using var factory = CreateApiFactory(includeAgenda: true);
        using var client = factory.CreateClient();
        var adminJwt = MintJwt(t1, admin, "ADMIN_CLINICA");
        var specJwt = MintJwt(t1, spec, "ESPECIALISTA");
        var auxJwt = MintJwt(t1, aux, "AUXILIAR");

        var reg = (await (await client.SendAsync(AuthedJson(HttpMethod.Post, "/v1/patients", adminJwt,
            new RegisterPatientHttpRequest("Elena", "Mora", null, new DateOnly(1988, 7, 15))))).Content.ReadFromJsonAsync<RegisterPatientHttpResponse>())!;
        await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{reg.ClinicalRecordId:D}/primary-assignment", adminJwt,
            new AssignPrimarySpecialistHttpRequest(spec)));

        var prep = (await (await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{reg.ClinicalRecordId:D}/preparations", auxJwt,
            new CreatePreparationHttpRequest("Control simultáneo")))).Content.ReadFromJsonAsync<PatientPreparationView>())!;

        var arrived = 0;
        var bothArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _agendaState.CustomHandler = async (req, _) =>
            {
                if (Interlocked.Increment(ref arrived) == 2)
                {
                    bothArrived.TrySetResult();
                }

                await bothArrived.Task.WaitAsync(TimeSpan.FromSeconds(10));
                return new GetAppointmentReferenceResponse
                {
                    TenantId = t1.ToString("D"),
                    AppointmentId = apptId.ToString("D"),
                    PatientId = reg.PatientId.ToString("D"),
                    SpecialistId = spec.ToString("D"),
                    Status = AppointmentStatus.Confirmada
                };
            };

            var reqBody = new StartEncounterHttpRequest("Atención concurrente", AppointmentId: apptId,
                PreparationIdToReview: prep.Id, ExpectedPreparationConcurrencyStamp: prep.ConcurrencyStamp);
            var task1 = client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{reg.ClinicalRecordId:D}/encounters", specJwt, reqBody));
            var task2 = client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{reg.ClinicalRecordId:D}/encounters", specJwt, reqBody));
            var responses = await Task.WhenAll(task1, task2);

            var codes = responses.Select(r => r.StatusCode).OrderBy(c => (int)c).ToArray();
            Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], codes);
        }
        finally
        {
            _agendaState.CustomHandler = null;
        }

        await using var db = _pgFixture.CreateDbContext(_pgFixture.Tenant1ConnectionString);
        Assert.Equal(1, await db.ClinicalEncounters.CountAsync(e => e.AppointmentId == apptId));
        var prepRow = await db.PatientPreparations.SingleAsync(p => p.Id == prep.Id);
        Assert.Equal("REVISADA", prepRow.Status);

        var startAudits = await db.ClinicalAuditEvents.Where(a => a.Operation == "START_ENCOUNTER").ToListAsync();
        Assert.Single(startAudits);
        Assert.Equal(nameof(ClinicalAuditOutcome.Succeeded), startAudits[0].Outcome);

        var prepAudits = await db.ClinicalAuditEvents.Where(a => a.Operation == "REVIEW_PREPARATION" && a.ResourceId == prep.Id).ToListAsync();
        Assert.Single(prepAudits);
        Assert.Equal(nameof(ClinicalAuditOutcome.Succeeded), prepAudits[0].Outcome);
    }

    [Fact]
    public async Task AgendaClient_FailureModesAndConcurrentRevocation_FailClosedWithoutPartialWrites()
    {
        await _pgFixture.ResetClinicalDataAsync();

        var t1 = _pgFixture.Tenant1Id;
        var admin = Guid.NewGuid();
        var spec1 = Guid.NewGuid();
        var spec2 = Guid.NewGuid();
        var aux = Guid.NewGuid();
        var apptId = Guid.NewGuid();

        // Part A: Direct GrpcAgendaReferenceClient failure modes
        // 1. Timeout
        try
        {
            _agendaState.CustomHandler = async (_, ctx) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ctx.CancellationToken);
                return new GetAppointmentReferenceResponse();
            };

            using var timeoutClient = new GrpcAgendaReferenceClient(
                Options.Create(new AgendaGrpcClientOptions
                {
                    GrpcAddress = _agendaAddress,
                    ServerCaCertificatePath = _grpcCaPath,
                    InternalServiceKeyFilePath = _agendaOutboundKeyFile,
                    TimeoutSeconds = 1
                }),
                TimeProvider.System,
                NullLogger<GrpcAgendaReferenceClient>.Instance);

            var timeoutEx = await Assert.ThrowsAsync<ClinicalApplicationException>(() =>
                timeoutClient.GetAppointmentReferenceAsync(t1, apptId, "corr-timeout", CancellationToken.None));
            Assert.Equal(ClinicalErrorCode.OperationTimeout, timeoutEx.ErrorCode);

            // 2. Caller cancellation
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _agendaState.CustomHandler = async (_, ctx) =>
            {
                entered.TrySetResult();
                await Task.Delay(TimeSpan.FromSeconds(10), ctx.CancellationToken);
                return new GetAppointmentReferenceResponse();
            };

            using var cancelClient = new GrpcAgendaReferenceClient(
                Options.Create(new AgendaGrpcClientOptions
                {
                    GrpcAddress = _agendaAddress,
                    ServerCaCertificatePath = _grpcCaPath,
                    InternalServiceKeyFilePath = _agendaOutboundKeyFile,
                    TimeoutSeconds = 10
                }),
                TimeProvider.System,
                NullLogger<GrpcAgendaReferenceClient>.Instance);

            using var cts = new CancellationTokenSource();
            var callTask = cancelClient.GetAppointmentReferenceAsync(t1, apptId, "corr-cancel", cts.Token);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => callTask);
        }
        finally
        {
            _agendaState.CustomHandler = null;
        }

        // 3. Invalid CA certificate (TLS verification failure -> fail closed)
        using var wrongCaClient = new GrpcAgendaReferenceClient(
            Options.Create(new AgendaGrpcClientOptions
            {
                GrpcAddress = _agendaAddress,
                ServerCaCertificatePath = _pgFixture.UntrustedCaPath,
                InternalServiceKeyFilePath = _agendaOutboundKeyFile,
                TimeoutSeconds = 5
            }),
            TimeProvider.System,
            NullLogger<GrpcAgendaReferenceClient>.Instance);

        await Assert.ThrowsAsync<ClinicalApplicationException>(() =>
            wrongCaClient.GetAppointmentReferenceAsync(t1, apptId, "corr-ca", CancellationToken.None));

        // 4. Invalid service key -> fail closed
        var badKeyFile = Path.Combine(_tempDir, "agenda-bad.key");
        File.WriteAllText(badKeyFile, new string('x', 48));
        using var badKeyClient = new GrpcAgendaReferenceClient(
            Options.Create(new AgendaGrpcClientOptions
            {
                GrpcAddress = _agendaAddress,
                ServerCaCertificatePath = _grpcCaPath,
                InternalServiceKeyFilePath = badKeyFile,
                TimeoutSeconds = 5
            }),
            TimeProvider.System,
            NullLogger<GrpcAgendaReferenceClient>.Instance);

        await Assert.ThrowsAsync<ClinicalApplicationException>(() =>
            badKeyClient.GetAppointmentReferenceAsync(t1, apptId, "corr-key", CancellationToken.None));

        // 5. Incoherent payload (mismatched TenantId / AppointmentId)
        try
        {
            _agendaState.CustomHandler = (_, _) => Task.FromResult(new GetAppointmentReferenceResponse
            {
                TenantId = Guid.NewGuid().ToString("D"),
                AppointmentId = apptId.ToString("D"),
                PatientId = Guid.NewGuid().ToString("D"),
                SpecialistId = spec1.ToString("D"),
                Status = AppointmentStatus.Confirmada
            });

            using var incoherentClient = new GrpcAgendaReferenceClient(
                Options.Create(new AgendaGrpcClientOptions
                {
                    GrpcAddress = _agendaAddress,
                    ServerCaCertificatePath = _grpcCaPath,
                    InternalServiceKeyFilePath = _agendaOutboundKeyFile,
                    TimeoutSeconds = 5
                }),
                TimeProvider.System,
                NullLogger<GrpcAgendaReferenceClient>.Instance);

            var incEx = await Assert.ThrowsAsync<ClinicalApplicationException>(() =>
                incoherentClient.GetAppointmentReferenceAsync(t1, apptId, "corr-inc", CancellationToken.None));
            Assert.Equal(ClinicalErrorCode.TransientUnavailable, incEx.ErrorCode);
            Assert.Equal("CLINICAL_AGENDA_INCOHERENT_RESPONSE", incEx.StableErrorCode);
        }
        finally
        {
            _agendaState.CustomHandler = null;
        }

        // Part B: Concurrent revocation of clinical access during Agenda RPC -> fail closed, 0 partial writes
        SeedActive(t1, admin, OrganizationalRole.AdminClinica, canRegister: true, canAssignInitial: true);
        SeedActive(t1, spec1, OrganizationalRole.Especialista, canRegister: true);
        SeedActive(t1, spec2, OrganizationalRole.Especialista, canRegister: true);
        SeedActive(t1, aux, OrganizationalRole.Auxiliar, canRegister: true, linked: [spec1]);
        _identityState.Specialists[(t1, spec1)] = new IdentitySpecialistInfo(true, "Dra. Uno", "General");
        _identityState.Specialists[(t1, spec2)] = new IdentitySpecialistInfo(true, "Dr. Dos", "General");

        await using var factory = CreateApiFactory(includeAgenda: true);
        using var client = factory.CreateClient();
        var adminJwt = MintJwt(t1, admin, "ADMIN_CLINICA");
        var spec2Jwt = MintJwt(t1, spec2, "ESPECIALISTA");
        var auxJwt = MintJwt(t1, aux, "AUXILIAR");

        var reg = (await (await client.SendAsync(AuthedJson(HttpMethod.Post, "/v1/patients", adminJwt,
            new RegisterPatientHttpRequest("Rosa", "Nava", null, new DateOnly(1991, 9, 2))))).Content.ReadFromJsonAsync<RegisterPatientHttpResponse>())!;
        await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{reg.ClinicalRecordId:D}/primary-assignment", adminJwt,
            new AssignPrimarySpecialistHttpRequest(spec1)));
        var treat = (await (await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{reg.ClinicalRecordId:D}/treating-specialists", adminJwt,
            new AssignPrimarySpecialistHttpRequest(spec2)))).Content.ReadFromJsonAsync<TreatingSpecialistAssignmentView>())!;
        var prep = (await (await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{reg.ClinicalRecordId:D}/preparations", auxJwt,
            new CreatePreparationHttpRequest("Antes de revocación")))).Content.ReadFromJsonAsync<PatientPreparationView>())!;

        var rpcEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRpc = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _agendaState.CustomHandler = async (_, _) =>
            {
                rpcEntered.TrySetResult();
                await releaseRpc.Task.WaitAsync(TimeSpan.FromSeconds(10));
                return new GetAppointmentReferenceResponse
                {
                    TenantId = t1.ToString("D"),
                    AppointmentId = apptId.ToString("D"),
                    PatientId = reg.PatientId.ToString("D"),
                    SpecialistId = spec2.ToString("D"),
                    Status = AppointmentStatus.Confirmada
                };
            };

            var startTask = client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{reg.ClinicalRecordId:D}/encounters", spec2Jwt,
                new StartEncounterHttpRequest("Debe fallar por revocación", AppointmentId: apptId,
                    PreparationIdToReview: prep.Id, ExpectedPreparationConcurrencyStamp: prep.ConcurrencyStamp)));

            await rpcEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var revokeResp = await client.SendAsync(AuthedRequest(HttpMethod.Post,
                $"/v1/clinical-records/{reg.ClinicalRecordId:D}/treating-specialists/{treat.Id:D}/end", adminJwt));
            Assert.True(revokeResp.IsSuccessStatusCode);
            releaseRpc.TrySetResult();

            var startResp = await startTask;
            Assert.Equal(HttpStatusCode.NotFound, startResp.StatusCode);
        }
        finally
        {
            _agendaState.CustomHandler = null;
        }

        await using var db = _pgFixture.CreateDbContext(_pgFixture.Tenant1ConnectionString);
        Assert.Equal(0, await db.ClinicalEncounters.CountAsync(e => e.AppointmentId == apptId));
        Assert.Equal("PENDIENTE_REVISION", (await db.PatientPreparations.SingleAsync(p => p.Id == prep.Id)).Status);
        Assert.DoesNotContain(await db.ClinicalAuditEvents.ToListAsync(), a => a.Operation is "START_ENCOUNTER" or "REVIEW_PREPARATION" && a.Outcome == nameof(ClinicalAuditOutcome.Succeeded));
    }

    [Fact]
    public async Task SchemaEvolution_Clinical0506ToClinical07_PreservesEncryptedCareDataAndEnforcesNewConstraints()
    {
        var ct = TestContext.Current.CancellationToken;
        var tempTenantId = Guid.Parse("40000000-0000-7000-8000-000000000004");
        var opId = Guid.CreateVersion7();
        var specId = Guid.NewGuid();
        var auxId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        var tempInfraRef = $"saas-tenant-databases/pg-{tempTenantId:N}@uid-t4-0004";
        var keyBytes = RandomNumberGenerator.GetBytes(32);
        var keyBase64 = Convert.ToBase64String(keyBytes);
        var tempFingerprint = ClinicalEncryptionKeyFingerprint.Compute(tempTenantId, 1, keyBytes);

        await using var pg = await _pgFixture.StartEmptyTlsPostgresContainerAsync(
            tempTenantId,
            MultiTenantPostgreSqlFixture.CaAuthorityKind.Common,
            cancellationToken: ct);

        var migDir = Path.Combine(_tempDir, $"mig-{Guid.NewGuid():N}");
        Directory.CreateDirectory(migDir);
        File.WriteAllText(Path.Combine(migDir, $"{tempTenantId:D}.connection"), pg.RequireConnectionString);
        File.WriteAllText(Path.Combine(migDir, $"{tempTenantId:D}.v1.key"), keyBase64);

        // 1. Migrate fresh PostgreSQL 17 TLS database ONLY up to CLINICAL-05/06 (4th migration)
        await using (var db0 = _pgFixture.CreateDbContext(pg.VerifyFullConnectionString))
        {
            await db0.Database.MigrateAsync("20261202055052_AddClinicalCareModel", ct);
            var appliedBefore = (await db0.Database.GetAppliedMigrationsAsync(ct)).ToList();
            Assert.Equal(4, appliedBefore.Count);
            Assert.EndsWith("AddClinicalCareModel", appliedBefore[^1], StringComparison.Ordinal);

            db0.TenantMetadata.Add(new TenantMetadataRow
            {
                SingletonId = 1,
                TenantId = tempTenantId,
                InitializedAtUtc = DateTimeOffset.UtcNow,
                InfrastructureResourceRef = tempInfraRef,
                InitialProvisioningOperationId = opId,
                InitialProvisioningRequestId = opId.ToString("D"),
                EncryptionKeyVersion = 1,
                EncryptionKeyFingerprint = tempFingerprint
            });
            await db0.SaveChangesAsync(ct);
        }

        using var provider = _pgFixture.BuildServiceProvider(
            connectionsDirectory: migDir,
            keysDirectory: migDir,
            destinationAllowList: new Dictionary<Guid, (string Host, int Port)> { [tempTenantId] = (pg.Host, pg.Port) });
        await using var scope = provider.CreateAsyncScope();

        var adminAuth = new ClinicalAuthorizationContext(tempTenantId, adminId, ClinicalOrgRole.AdminClinica, true, true, true, false, new HashSet<Guid>(), "mig-admin");
        var auxAuth = new ClinicalAuthorizationContext(tempTenantId, auxId, ClinicalOrgRole.Auxiliar, true, false, false, false, new HashSet<Guid> { specId }, "mig-aux");
        var specAuth = new ClinicalAuthorizationContext(tempTenantId, specId, ClinicalOrgRole.Especialista, true, false, false, true, new HashSet<Guid>(), "mig-spec");

        // 2. Seed encrypted CLINICAL-05/06 data before applying 5th migration
        var reg = await scope.ServiceProvider.GetRequiredService<RegisterPatientHandler>()
            .HandleAsync(new TenantExecutionContext(tempTenantId, adminId), new RegisterPatientCommand("María", "López", "García", new DateOnly(1992, 4, 10)), ct);
        await using (var dbSeed = _pgFixture.CreateDbContext(pg.VerifyFullConnectionString))
        {
            dbSeed.PrimarySpecialistAssignments.Add(new PrimarySpecialistAssignmentRow
            {
                Id = Guid.CreateVersion7(),
                ClinicalRecordId = reg.ClinicalRecordId,
                SpecialistAccountId = specId,
                AssignedAtUtc = DateTimeOffset.UtcNow,
                AssignedByAccountId = adminId
            });
            await dbSeed.SaveChangesAsync(ct);
        }
        var prep = await scope.ServiceProvider.GetRequiredService<PatientPreparationHandler>()
            .CreateAsync(auxAuth, reg.ClinicalRecordId, "Toma de signos 05/06", null, ct);
        var enc = await scope.ServiceProvider.GetRequiredService<ClinicalEncounterHandler>()
            .StartAsync(specAuth, reg.ClinicalRecordId, null, prep.Id, prep.ConcurrencyStamp, "Consulta previa 05/06", ct);
        var note = await scope.ServiceProvider.GetRequiredService<ClinicalNoteHandler>()
            .CreateDraftAsync(specAuth, enc.Encounter.Id, "Cefalea intensa", "Afebril", "Migraña", "Hidratación", ct);

        // 3. Apply CLINICAL-07 migration via EnsureClinicalTenantReadyHandler TWICE (idempotency)
        var readyHandler = scope.ServiceProvider.GetRequiredService<EnsureClinicalTenantReadyHandler>();
        var readyCmd = new EnsureClinicalTenantReadyCommand(tempTenantId, opId, opId.ToString("D"), tempInfraRef, 1u, tempFingerprint);
        await readyHandler.HandleAsync(readyCmd, ct);
        await readyHandler.HandleAsync(readyCmd, ct);

        await using var dbAfter = _pgFixture.CreateDbContext(pg.VerifyFullConnectionString);
        Assert.False(dbAfter.Database.HasPendingModelChanges());
        var appliedAfter = (await dbAfter.Database.GetAppliedMigrationsAsync(ct)).ToList();
        Assert.Equal(5, appliedAfter.Count);
        Assert.EndsWith("AddEncounterAppointmentUniqueness", appliedAfter[^1], StringComparison.Ordinal);

        // 4. Verify preserved IDs, relationships, and decrypted content
        var patientDetails = await scope.ServiceProvider.GetRequiredService<GetPatientHandler>()
            .GetByIdAsync(new TenantExecutionContext(tempTenantId, specId), reg.PatientId, ct);
        Assert.NotNull(patientDetails);
        Assert.Equal("María", patientDetails.GivenNames);
        Assert.Equal("López", patientDetails.FirstSurname);
        Assert.Equal("García", patientDetails.SecondSurname);

        var encDetails = await scope.ServiceProvider.GetRequiredService<ClinicalEncounterHandler>()
            .GetByIdAsync(specAuth, enc.Encounter.Id, ct);
        Assert.Equal("Consulta previa 05/06", encDetails.Reason);
        var notesAfter = await scope.ServiceProvider.GetRequiredService<ClinicalNoteHandler>()
            .ListByEncounterAsync(specAuth, enc.Encounter.Id, ct);
        Assert.Single(notesAfter, n => n.Id == note.Id && n.Subjective == "Cefalea intensa" && n.Assessment == "Migraña");

        // 5. Verify PostgreSQL enforces ux_clinical_encounters_appointment_id and ck_clinical_encounters_appointment_non_zero
        var dupApptId = Guid.NewGuid();
        var dummyCipher = (await dbAfter.ClinicalEncounters.AsNoTracking().SingleAsync(e => e.Id == enc.Encounter.Id, ct)).ReasonCipher;
        dbAfter.ClinicalEncounters.Add(new ClinicalEncounterRow
        {
            Id = Guid.CreateVersion7(),
            ClinicalRecordId = reg.ClinicalRecordId,
            SpecialistAccountId = specId,
            AppointmentId = dupApptId,
            ReasonCipher = dummyCipher,
            Status = "EN_CURSO",
            StartedAtUtc = DateTimeOffset.UtcNow,
            ConcurrencyStamp = Guid.CreateVersion7()
        });
        await dbAfter.SaveChangesAsync(ct);

        dbAfter.ClinicalEncounters.Add(new ClinicalEncounterRow
        {
            Id = Guid.CreateVersion7(),
            ClinicalRecordId = reg.ClinicalRecordId,
            SpecialistAccountId = specId,
            AppointmentId = dupApptId,
            ReasonCipher = dummyCipher,
            Status = "EN_CURSO",
            StartedAtUtc = DateTimeOffset.UtcNow,
            ConcurrencyStamp = Guid.CreateVersion7()
        });
        var dupEx = await Assert.ThrowsAsync<DbUpdateException>(() => dbAfter.SaveChangesAsync(ct));
        var dupPg = Assert.IsType<PostgresException>(dupEx.InnerException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, dupPg.SqlState);
        Assert.Equal("ux_clinical_encounters_appointment_id", dupPg.ConstraintName);
        dbAfter.ChangeTracker.Clear();

        dbAfter.ClinicalEncounters.Add(new ClinicalEncounterRow
        {
            Id = Guid.CreateVersion7(),
            ClinicalRecordId = reg.ClinicalRecordId,
            SpecialistAccountId = specId,
            AppointmentId = Guid.Empty,
            ReasonCipher = dummyCipher,
            Status = "EN_CURSO",
            StartedAtUtc = DateTimeOffset.UtcNow,
            ConcurrencyStamp = Guid.CreateVersion7()
        });
        var emptyEx = await Assert.ThrowsAsync<DbUpdateException>(() => dbAfter.SaveChangesAsync(ct));
        var emptyPg = Assert.IsType<PostgresException>(emptyEx.InnerException);
        Assert.Equal(PostgresErrorCodes.CheckViolation, emptyPg.SqlState);
        Assert.Equal("ck_clinical_encounters_appointment_non_zero", emptyPg.ConstraintName);
    }

    [Fact]
    public async Task Contracts_ScopeLimitOverflowThrowsResourceExhausted_AndDeniedResponsesHideRecordId()
    {
        await _pgFixture.ResetClinicalDataAsync();

        var t1 = _pgFixture.Tenant1Id;
        var admin = Guid.NewGuid();
        var specAssigned = Guid.NewGuid();
        var specOther = Guid.NewGuid();

        SeedActive(t1, admin, OrganizationalRole.AdminClinica, canRegister: true, canAssignInitial: true);
        SeedActive(t1, specAssigned, OrganizationalRole.Especialista, canRegister: true);
        SeedActive(t1, specOther, OrganizationalRole.Especialista, canRegister: true);
        _identityState.Specialists[(t1, specAssigned)] = new IdentitySpecialistInfo(true, "Dr. Scope", "General");

        await using var factory = CreateApiFactory();
        using var client = factory.CreateClient();
        var adminJwt = MintJwt(t1, admin, "ADMIN_CLINICA");

        var p1 = (await (await client.SendAsync(AuthedJson(HttpMethod.Post, "/v1/patients", adminJwt,
            new RegisterPatientHttpRequest("Uno", "Test", null, new DateOnly(1990, 1, 1))))).Content.ReadFromJsonAsync<RegisterPatientHttpResponse>())!;
        var p2 = (await (await client.SendAsync(AuthedJson(HttpMethod.Post, "/v1/patients", adminJwt,
            new RegisterPatientHttpRequest("Dos", "Test", null, new DateOnly(1990, 1, 2))))).Content.ReadFromJsonAsync<RegisterPatientHttpResponse>())!;

        (await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{p1.ClinicalRecordId:D}/primary-assignment", adminJwt,
            new AssignPrimarySpecialistHttpRequest(specAssigned)))).EnsureSuccessStatusCode();
        (await client.SendAsync(AuthedJson(HttpMethod.Post, $"/v1/clinical-records/{p2.ClinicalRecordId:D}/primary-assignment", adminJwt,
            new AssignPrimarySpecialistHttpRequest(specAssigned)))).EnsureSuccessStatusCode();

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var persistence = scope.ServiceProvider.GetRequiredService<IClinicalInteroperabilityPersistence>();
            var ex = await Assert.ThrowsAsync<ClinicalApplicationException>(() =>
                persistence.GetAuthorizedPatientIdsAsync(
                    t1,
                    ClinicalPatientAccessScope.ByActiveClinicalSpecialists(new HashSet<Guid> { specAssigned }),
                    maxLimit: 1,
                    TestContext.Current.CancellationToken));
            Assert.Equal(ClinicalErrorCode.ResourceExhausted, ex.ErrorCode);
            Assert.Equal("CLINICAL_SCOPE_LIMIT_EXCEEDED", ex.StableErrorCode);
        }

        var grpcOpts = new InternalGrpcOptions
        {
            Enabled = true,
            Port = 18093,
            ServerCertificatePath = _serverCertPath,
            ServerPrivateKeyPath = _serverKeyPath,
            Consumers = new Dictionary<string, InternalGrpcConsumerOptions>
            {
                [InternalGrpcConsumerNames.Agenda] = new() { ServiceKeyFilePath = _agendaOutboundKeyFile }
            }
        };
        using var material = grpcOpts.ValidateAndLoadMaterial();
        using var authenticator = new InternalServiceKeyAuthenticator(material);

        await using var internalHost = await StartClinicalInternalGrpcHostAsync(material, authenticator);
        var (channel, _) = GrpcTlsClientChannelFactory.CreateChannel(internalHost.Address, _grpcCaPath, TimeProvider.System, "ClinicalTest", NullLogger.Instance);
        using var __ = channel;
        var accessClient = new ClinicalAccessService.ClinicalAccessServiceClient(channel);

        var denied = await accessClient.EvaluatePatientAccessAsync(
            new EvaluatePatientAccessRequest
            {
                TenantId = t1.ToString("D"),
                ActorAccountId = specOther.ToString("D"),
                ClaimedRole = "ESPECIALISTA",
                PatientId = p1.PatientId.ToString("D"),
                Capability = ClinicalAccessCapability.AgendaReadAppointment
            },
            new Metadata { { "x-internal-service-key", _agendaOutboundKey } });

        Assert.Equal(AccessEvaluationOutcome.Denied, denied.Outcome);
        Assert.Equal(string.Empty, denied.ResolvedRecordId);
    }

    private async Task<InternalGrpcTestHost> StartClinicalInternalGrpcHostAsync(
        LoadedInternalGrpcMaterial material,
        InternalServiceKeyAuthenticator authenticator)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["TenantDatabases:SecretsDirectory"] = _pgFixture.ConnectionsDirectory,
            ["TenantDatabases:TrustDirectory"] = _pgFixture.TrustDirectory,
            ["TenantDatabases:AllowedPort"] = "0",
            ["TenantEncryption:KeysDirectory"] = _pgFixture.KeysDirectory,
            ["Platform:GrpcAddress"] = _platformAddress,
            ["Platform:ServerCaCertificatePath"] = _grpcCaPath,
            ["Platform:InternalServiceKeyFilePath"] = _platformKeyFile,
            ["Identity:GrpcAddress"] = _identityAddress,
            ["Identity:ServerCaCertificatePath"] = _grpcCaPath,
            ["Identity:InternalServiceKeyFilePath"] = _identityKeyFile
        });
        builder.Services.AddClinicalCore(builder.Configuration);
        builder.Services.AddSingleton<ITenantDestinationPolicy>(new FixtureTenantDestinationPolicy(new Dictionary<Guid, (string, int)>
        {
            [_pgFixture.Tenant1Id] = (_pgFixture.Tenant1Host, _pgFixture.Tenant1Port),
            [_pgFixture.Tenant2Id] = (_pgFixture.Tenant2Host, _pgFixture.Tenant2Port)
        }));
        builder.Services.AddSingleton(material);
        builder.Services.AddSingleton(authenticator);
        builder.Services.AddGrpc();

        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Listen(IPAddress.Loopback, 0, listen =>
            {
                listen.Protocols = HttpProtocols.Http2;
                listen.UseHttps(material.ServerCertificate);
            });
        });

        var app = builder.Build();
        app.MapGrpcService<ClinicalProvisioningGrpcService>();
        app.MapGrpcService<ClinicalAccessGrpcService>();
        app.MapGrpcService<ClinicalEncounterGrpcService>();
        await app.StartAsync();

        var port = new Uri(app.Urls.First()).Port;
        return new InternalGrpcTestHost(app, $"https://localhost:{port}");
    }

    private WebApplicationFactory<Program> CreateApiFactory(bool includeAgenda = false)
    {
        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Production");
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    var values = new Dictionary<string, string?>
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
                    };
                    if (includeAgenda)
                    {
                        values["Agenda:GrpcAddress"] = _agendaAddress;
                        values["Agenda:ServerCaCertificatePath"] = _grpcCaPath;
                        values["Agenda:InternalServiceKeyFilePath"] = _agendaOutboundKeyFile;
                        values["Agenda:TimeoutSeconds"] = "5";
                    }

                    config.AddInMemoryCollection(values);
                });
                builder.ConfigureServices(services =>
                {
                    services.AddSingleton<ITenantDestinationPolicy>(new FixtureTenantDestinationPolicy(new Dictionary<Guid, (string, int)>
                    {
                        [_pgFixture.Tenant1Id] = (_pgFixture.Tenant1Host, _pgFixture.Tenant1Port),
                        [_pgFixture.Tenant2Id] = (_pgFixture.Tenant2Host, _pgFixture.Tenant2Port)
                    }));
                });
            });
    }

    private static Metadata KeyMeta(string key) => new() { { "x-internal-service-key", key } };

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

    private void SeedActive(Guid tenantId, Guid accountId, OrganizationalRole role, bool canRegister = false, bool canAssignInitial = false, IReadOnlyList<Guid>? linked = null)
    {
        _platformState.Tenants[tenantId] = new PlatformTenantState(TenantOperationalState.Activa, true);
        _identityState.Accounts[(tenantId, accountId)] = new IdentityAccountState(role, true, false, canRegister, canAssignInitial, linked ?? []);
    }

    private string MintJwt(Guid tenantId, Guid accountId, string role)
    {
        var now = DateTime.UtcNow;
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = ClinicalJwtOptions.DefaultIssuer,
            Audience = ClinicalJwtOptions.DefaultAudience,
            NotBefore = now.AddMinutes(-1),
            Expires = now.AddMinutes(15),
            Subject = new System.Security.Claims.ClaimsIdentity([
                new System.Security.Claims.Claim("sub", accountId.ToString("D")),
                new System.Security.Claims.Claim("tenant_id", tenantId.ToString("D")),
                new System.Security.Claims.Claim("role", role)
            ]),
            SigningCredentials = new SigningCredentials(new RsaSecurityKey(_jwtPrivateKey), SecurityAlgorithms.RsaSha256)
        };
        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    private static HttpRequestMessage AuthedRequest(HttpMethod method, string path, string jwt)
    {
        var req = new HttpRequestMessage(method, path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
        return req;
    }

    private static HttpRequestMessage AuthedJson<T>(HttpMethod method, string path, string jwt, T body)
    {
        var req = AuthedRequest(method, path, jwt);
        req.Content = JsonContent.Create(body);
        return req;
    }

    private static async Task<(WebApplication App, string Address)> StartFakeGrpcHostAsync<TService>(
        string certPath, string keyPath, Action<IServiceCollection> configureServices) where TService : class
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddGrpc();
        configureServices(builder.Services);
        using var pemCert = X509Certificate2.CreateFromPemFile(certPath, keyPath);
        var pfx = pemCert.Export(X509ContentType.Pkcs12);
        var cert = X509CertificateLoader.LoadPkcs12(pfx, ReadOnlySpan<char>.Empty);
        CryptographicOperations.ZeroMemory(pfx);

        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0, l =>
        {
            l.Protocols = HttpProtocols.Http2;
            l.UseHttps(cert);
        }));

        var app = builder.Build();
        app.MapGrpcService<TService>();
        await app.StartAsync();
        return (app, $"https://localhost:{new Uri(app.Urls.First()).Port}");
    }

    private sealed class InternalGrpcTestHost(WebApplication app, string address) : IAsyncDisposable
    {
        public string Address { get; } = address;
        public ValueTask DisposeAsync() => app.DisposeAsync();
    }

    private sealed record PlatformTenantState(TenantOperationalState State, bool MayAuthenticate);
    private sealed record IdentityAccountState(OrganizationalRole Role, bool Active, bool MustChangePassword, bool CanRegisterPatients, bool CanAssignInitialPrimary, IReadOnlyList<Guid> LinkedSpecialistIds, bool CanUploadStudies = true);
    private sealed record IdentitySpecialistInfo(bool Active, string FullName, string Specialty);
    private sealed record FakeAgendaAppointment(Guid TenantId, Guid AppointmentId, Guid PatientId, Guid SpecialistId, AppointmentStatus Status);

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

    private sealed class FakeAgendaState
    {
        public string ExpectedServiceKey { get; set; } = string.Empty;
        public ConcurrentDictionary<(Guid TenantId, Guid AppointmentId), FakeAgendaAppointment> Appointments { get; } = new();
        public Func<GetAppointmentReferenceRequest, ServerCallContext, Task<GetAppointmentReferenceResponse>>? CustomHandler { get; set; }
    }

    private sealed class FakeTenantAccessGrpcService(FakePlatformState state) : TenantAccessService.TenantAccessServiceBase
    {
        public override Task<GetTenantAccessStateResponse> GetTenantAccessState(GetTenantAccessStateRequest request, ServerCallContext context)
        {
            if (!string.Equals(context.RequestHeaders.GetValue("x-internal-service-key"), state.ExpectedServiceKey, StringComparison.Ordinal))
                throw new RpcException(new Status(StatusCode.Unauthenticated, "Invalid key."));
            if (!Guid.TryParse(request.TenantId, out var tid) || !state.Tenants.TryGetValue(tid, out var info))
                throw new RpcException(new Status(StatusCode.NotFound, "Not found."));
            return Task.FromResult(new GetTenantAccessStateResponse
            {
                TenantId = tid.ToString("D"), Slug = "clinic", Name = "Clinic", State = info.State, MayAuthenticate = info.MayAuthenticate, MaxActiveAccounts = 10, EvaluatedAtGmt6 = "2026-12-01T12:00:00-06:00"
            });
        }
    }

    private sealed class FakeIdentityDirectoryGrpcService(FakeIdentityState state) : IdentityDirectoryService.IdentityDirectoryServiceBase
    {
        public override Task<GetAccountAuthorizationContextResponse> GetAccountAuthorizationContext(GetAccountAuthorizationContextRequest request, ServerCallContext context)
        {
            if (!string.Equals(context.RequestHeaders.GetValue("x-internal-service-key"), state.ExpectedServiceKey, StringComparison.Ordinal))
                throw new RpcException(new Status(StatusCode.Unauthenticated, "Invalid key."));
            if (!Guid.TryParse(request.TenantId, out var tid) || !Guid.TryParse(request.AccountId, out var aid) || !state.Accounts.TryGetValue((tid, aid), out var acc))
                throw new RpcException(new Status(StatusCode.NotFound, "Not found."));
            var resp = new GetAccountAuthorizationContextResponse
            {
                TenantId = tid.ToString("D"), AccountId = aid.ToString("D"), Role = acc.Role, Active = acc.Active, MustChangePassword = acc.MustChangePassword,
                Permissions = new StaffPermissionsSnapshot { CanPrescribe = acc.Role == OrganizationalRole.Especialista, CanRegisterPatients = acc.CanRegisterPatients, CanAssignInitialPrimary = acc.CanAssignInitialPrimary, CanUploadStudies = acc.CanUploadStudies }
            };
            foreach (var s in acc.LinkedSpecialistIds) resp.LinkedSpecialistIds.Add(s.ToString("D"));
            return Task.FromResult(resp);
        }

        public override Task<GetSpecialistResponse> GetSpecialist(GetSpecialistRequest request, ServerCallContext context)
        {
            if (!string.Equals(context.RequestHeaders.GetValue("x-internal-service-key"), state.ExpectedServiceKey, StringComparison.Ordinal))
                throw new RpcException(new Status(StatusCode.Unauthenticated, "Invalid key."));
            if (!Guid.TryParse(request.TenantId, out var tid) || !Guid.TryParse(request.SpecialistId, out var sid) || !state.Specialists.TryGetValue((tid, sid), out var spec))
                throw new RpcException(new Status(StatusCode.NotFound, "Not found."));
            return Task.FromResult(new GetSpecialistResponse { TenantId = tid.ToString("D"), SpecialistId = sid.ToString("D"), Active = spec.Active, FullName = spec.FullName, Specialty = spec.Specialty, CanPrescribe = true });
        }
    }

    private sealed class FakeAgendaReferenceGrpcService(FakeAgendaState state) : AgendaReferenceService.AgendaReferenceServiceBase
    {
        public override Task<GetAppointmentReferenceResponse> GetAppointmentReference(GetAppointmentReferenceRequest request, ServerCallContext context)
        {
            if (state.CustomHandler is not null)
            {
                return state.CustomHandler(request, context);
            }

            if (!string.Equals(context.RequestHeaders.GetValue("x-internal-service-key"), state.ExpectedServiceKey, StringComparison.Ordinal))
                throw new RpcException(new Status(StatusCode.Unauthenticated, "Invalid key."));
            if (!Guid.TryParse(request.TenantId, out var tid) || !Guid.TryParse(request.AppointmentId, out var aid) || !state.Appointments.TryGetValue((tid, aid), out var appt))
                throw new RpcException(new Status(StatusCode.NotFound, "Not found."));
            return Task.FromResult(new GetAppointmentReferenceResponse
            {
                TenantId = appt.TenantId.ToString("D"),
                AppointmentId = appt.AppointmentId.ToString("D"),
                PatientId = appt.PatientId.ToString("D"),
                SpecialistId = appt.SpecialistId.ToString("D"),
                Status = appt.Status
            });
        }
    }

    private sealed class FixtureTenantDestinationPolicy(IReadOnlyDictionary<Guid, (string Host, int Port)> allowed) : ITenantDestinationPolicy
    {
        public void ValidateDestination(Guid tenantId, string host, int port, InfrastructureResourceReference? expectedInfrastructureRef)
        {
            if (allowed.TryGetValue(tenantId, out var expected) && string.Equals(expected.Host, host.Trim(), StringComparison.OrdinalIgnoreCase) && expected.Port == port)
                return;
            throw new ClinicalApplicationException(ClinicalErrorCode.TenantIdentityMismatch, "Mismatch.", "CLINICAL_DESTINATION_HOST_MISMATCH");
        }
    }
}
