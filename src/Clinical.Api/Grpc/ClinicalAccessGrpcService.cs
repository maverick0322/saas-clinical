using Clinical.Application.Common;
using Clinical.Application.Features.Interoperability;
using Grpc.Core;
using Saas.Contracts.ClinicalAccess.V1;

namespace Clinical.Api.Grpc;

internal sealed class ClinicalAccessGrpcService(
    InternalServiceKeyAuthenticator authenticator,
    EvaluateInternalAccessHandler handler,
    IPatientPersistence patients,
    ILogger<ClinicalAccessGrpcService> logger)
    : ClinicalAccessService.ClinicalAccessServiceBase
{
    public override async Task<EvaluatePrescriptionAccessResponse> EvaluatePrescriptionAccess(
        EvaluatePrescriptionAccessRequest request,
        ServerCallContext context)
    {
        EnsureHttps(context);
        authenticator.EnsureAuthenticatedConsumer(context.RequestHeaders, InternalGrpcConsumerNames.Prescription);
        var tenant = ParseRequiredUuid(request.TenantId, "tenant_id", "CLINICAL_INVALID_TENANT_ID");
        var actor = ParseRequiredUuid(request.SpecialistAccountId, "specialist_account_id", "CLINICAL_INVALID_ACTOR_ID");
        var patientId = ParseRequiredUuid(request.PatientId, "patient_id", "CLINICAL_INVALID_PATIENT_ID");
        var record = ParseRequiredUuid(request.RecordId, "record_id", "CLINICAL_INVALID_RECORD_ID");
        var encounter = ParseRequiredUuid(request.EncounterId, "encounter_id", "CLINICAL_INVALID_ENCOUNTER_ID");

        try
        {
            var patient = await handler.EvaluatePrescriptionAccessAsync(
                tenant, actor, patientId, record, encounter, ResolveCorrelationId(context), patients, context.CancellationToken);
            return patient is null
                ? new EvaluatePrescriptionAccessResponse { Outcome = AccessEvaluationOutcome.Denied }
                : new EvaluatePrescriptionAccessResponse
                {
                    Outcome = AccessEvaluationOutcome.Allowed,
                    TenantId = tenant.ToString("D"),
                    PatientId = patientId.ToString("D"),
                    RecordId = record.ToString("D"),
                    EncounterId = encounter.ToString("D"),
                    PatientDisplayName = patient.Patient.FullName,
                    PatientCode = patient.Patient.PatientCode
                };
        }
        catch (Exception ex) when (ex is not RpcException)
        {
            throw ClinicalGrpcStatusMapper.ToRpcException(ex, logger, context.CancellationToken);
        }
    }

    public override async Task<EvaluatePatientAccessResponse> EvaluatePatientAccess(
        EvaluatePatientAccessRequest request,
        ServerCallContext context)
    {
        EnsureHttps(context);
        var consumer = authenticator.EnsureAuthenticatedConsumer(
            context.RequestHeaders,
            InternalGrpcConsumerNames.Agenda,
            InternalGrpcConsumerNames.Billing,
            InternalGrpcConsumerNames.Documents);

        var tenantId = ParseRequiredUuid(request.TenantId, "tenant_id", "CLINICAL_INVALID_TENANT_ID");
        var actorId = ParseRequiredUuid(request.ActorAccountId, "actor_account_id", "CLINICAL_INVALID_ACTOR_ID");
        var patientId = ParseRequiredUuid(request.PatientId, "patient_id", "CLINICAL_INVALID_PATIENT_ID");
        var recordId = ParseOptionalUuid(request.RecordId, "record_id", "CLINICAL_INVALID_RECORD_ID");
        var encounterId = ParseOptionalUuid(request.EncounterId, "encounter_id", "CLINICAL_INVALID_ENCOUNTER_ID");
        var capability = MapAndAuthorizeCapability(consumer, request.Capability);
        var correlationId = ResolveCorrelationId(context);

        try
        {
            var result = await handler.EvaluatePatientAccessAsync(
                tenantId,
                actorId,
                request.ClaimedRole,
                patientId,
                recordId,
                encounterId,
                capability,
                correlationId,
                context.CancellationToken);

            return new EvaluatePatientAccessResponse
            {
                Outcome = result.Outcome switch
                {
                    InternalAccessOutcome.Allowed => AccessEvaluationOutcome.Allowed,
                    InternalAccessOutcome.Denied => AccessEvaluationOutcome.Denied,
                    InternalAccessOutcome.PatientNotFound => AccessEvaluationOutcome.PatientNotFound,
                    InternalAccessOutcome.EncounterNotFound => AccessEvaluationOutcome.EncounterNotFound,
                    _ => AccessEvaluationOutcome.Unspecified
                },
                ReasonCode = result.ReasonCode ?? string.Empty,
                ReasonMessage = result.ReasonMessage ?? string.Empty,
                ResolvedRecordId = result.ResolvedRecordId?.ToString("D") ?? string.Empty,
                AccessBasis = result.AccessBasis switch
                {
                    InternalAccessBasis.PrimarySpecialist => AccessBasis.PrimarySpecialist,
                    InternalAccessBasis.TreatingSpecialist => AccessBasis.TreatingSpecialist,
                    InternalAccessBasis.AuxiliarLinkedSpecialist => AccessBasis.AuxiliarLinkedSpecialist,
                    InternalAccessBasis.AdminClinicaAdministrative => AccessBasis.AdminClinicaAdministrative,
                    InternalAccessBasis.AdminUnassignedInitialAppointment => AccessBasis.AdminUnassignedInitialAppointment,
                    _ => AccessBasis.Unspecified
                }
            };
        }
        catch (Exception ex) when (ex is not RpcException)
        {
            throw ClinicalGrpcStatusMapper.ToRpcException(ex, logger, context.CancellationToken);
        }
    }

    public override async Task<GetAuthorizedPatientScopeResponse> GetAuthorizedPatientScope(
        GetAuthorizedPatientScopeRequest request,
        ServerCallContext context)
    {
        EnsureHttps(context);
        var consumer = authenticator.EnsureAuthenticatedConsumer(
            context.RequestHeaders,
            InternalGrpcConsumerNames.Agenda,
            InternalGrpcConsumerNames.Billing,
            InternalGrpcConsumerNames.Documents);

        var tenantId = ParseRequiredUuid(request.TenantId, "tenant_id", "CLINICAL_INVALID_TENANT_ID");
        var actorId = ParseRequiredUuid(request.ActorAccountId, "actor_account_id", "CLINICAL_INVALID_ACTOR_ID");
        var capability = MapAndAuthorizeCapability(consumer, request.Capability);
        var correlationId = ResolveCorrelationId(context);

        try
        {
            var scope = await handler.GetAuthorizedPatientScopeAsync(
                tenantId,
                actorId,
                request.ClaimedRole,
                capability,
                correlationId,
                context.CancellationToken);

            var response = new GetAuthorizedPatientScopeResponse
            {
                ScopeKind = scope.ScopeKind switch
                {
                    InternalScopeKind.AllTenantPatients => AuthorizedScopeKind.AllTenantPatients,
                    InternalScopeKind.RestrictedPatientSet => AuthorizedScopeKind.RestrictedPatientSet,
                    _ => AuthorizedScopeKind.Empty
                },
                MaxScopeLimit = scope.MaxScopeLimit
            };

            foreach (var patientId in scope.AllowedPatientIds)
            {
                response.AllowedPatientIds.Add(patientId.ToString("D"));
            }

            return response;
        }
        catch (Exception ex) when (ex is not RpcException)
        {
            throw ClinicalGrpcStatusMapper.ToRpcException(ex, logger, context.CancellationToken);
        }
    }

    private static void EnsureHttps(ServerCallContext context)
    {
        if (!context.GetHttpContext().Request.IsHttps)
        {
            throw new RpcException(new Status(
                StatusCode.PermissionDenied,
                "[CLINICAL_INSECURE_TRANSPORT] Internal gRPC service requires TLS transport."));
        }
    }

    private static InternalAccessCapability MapAndAuthorizeCapability(
        string consumer,
        ClinicalAccessCapability capability)
    {
        var (mapped, allowedConsumer) = capability switch
        {
            ClinicalAccessCapability.AgendaListAppointments => (InternalAccessCapability.AgendaListAppointments, InternalGrpcConsumerNames.Agenda),
            ClinicalAccessCapability.AgendaReadAppointment => (InternalAccessCapability.AgendaReadAppointment, InternalGrpcConsumerNames.Agenda),
            ClinicalAccessCapability.AgendaManageAppointment => (InternalAccessCapability.AgendaManageAppointment, InternalGrpcConsumerNames.Agenda),
            ClinicalAccessCapability.BillingReadPatientBilling => (InternalAccessCapability.BillingReadPatientBilling, InternalGrpcConsumerNames.Billing),
            ClinicalAccessCapability.BillingManageBilling => (InternalAccessCapability.BillingManageBilling, InternalGrpcConsumerNames.Billing),
            ClinicalAccessCapability.DocumentsReadStudy => (InternalAccessCapability.DocumentsReadStudy, InternalGrpcConsumerNames.Documents),
            ClinicalAccessCapability.DocumentsUploadStudy => (InternalAccessCapability.DocumentsUploadStudy, InternalGrpcConsumerNames.Documents),
            _ => throw new RpcException(new Status(
                StatusCode.InvalidArgument,
                "[CLINICAL_INVALID_CAPABILITY] ClinicalAccessCapability is required and must be valid."))
        };

        if (!string.Equals(consumer, allowedConsumer, StringComparison.OrdinalIgnoreCase))
        {
            throw new RpcException(new Status(
                StatusCode.PermissionDenied,
                $"[CLINICAL_CONSUMER_FORBIDDEN] Consumer '{consumer}' cannot request capability '{capability}'."));
        }

        return mapped;
    }

    private static Guid ParseRequiredUuid(string? raw, string fieldName, string code)
    {
        if (string.IsNullOrWhiteSpace(raw) ||
            raw != raw.Trim() ||
            !Guid.TryParseExact(raw, "D", out var parsed) ||
            parsed == Guid.Empty)
        {
            throw new RpcException(new Status(
                StatusCode.InvalidArgument,
                $"[{code}] Field '{fieldName}' must be a valid non-empty UUID."));
        }

        return parsed;
    }

    private static Guid? ParseOptionalUuid(string? raw, string fieldName, string code) =>
        string.IsNullOrEmpty(raw) ? null : ParseRequiredUuid(raw, fieldName, code);

    private static string ResolveCorrelationId(ServerCallContext context)
    {
        var header = context.RequestHeaders.GetValue("x-correlation-id");
        return string.IsNullOrWhiteSpace(header) ? context.GetHttpContext().TraceIdentifier : header.Trim();
    }
}
