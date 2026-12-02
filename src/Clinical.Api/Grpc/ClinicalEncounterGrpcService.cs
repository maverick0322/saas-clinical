using Clinical.Application.Features.Interoperability;
using Clinical.Domain.Encounters;
using Grpc.Core;
using Saas.Contracts.ClinicalEncounter.V1;

namespace Clinical.Api.Grpc;

internal sealed class ClinicalEncounterGrpcService(
    InternalServiceKeyAuthenticator authenticator,
    GetEncounterSummaryHandler handler,
    ILogger<ClinicalEncounterGrpcService> logger)
    : ClinicalEncounterService.ClinicalEncounterServiceBase
{
    public override async Task<GetEncounterSummaryResponse> GetEncounterSummary(
        GetEncounterSummaryRequest request,
        ServerCallContext context)
    {
        if (!context.GetHttpContext().Request.IsHttps)
        {
            throw new RpcException(new Status(
                StatusCode.PermissionDenied,
                "[CLINICAL_INSECURE_TRANSPORT] Internal gRPC service requires TLS transport."));
        }

        authenticator.EnsureAuthenticatedConsumer(context.RequestHeaders, InternalGrpcConsumerNames.Billing);

        var tenantId = ParseRequiredUuid(request.TenantId, "tenant_id", "CLINICAL_INVALID_TENANT_ID");
        var encounterId = ParseRequiredUuid(request.EncounterId, "encounter_id", "CLINICAL_INVALID_ENCOUNTER_ID");

        try
        {
            var summary = await handler.HandleAsync(tenantId, encounterId, context.CancellationToken);
            if (summary is null)
            {
                throw new RpcException(new Status(
                    StatusCode.NotFound,
                    "[CLINICAL_RESOURCE_NOT_FOUND] Clinical encounter was not found."));
            }

            return new GetEncounterSummaryResponse
            {
                EncounterId = summary.EncounterId.ToString("D"),
                TenantId = summary.TenantId.ToString("D"),
                RecordId = summary.RecordId.ToString("D"),
                PatientId = summary.PatientId.ToString("D"),
                SpecialistId = summary.SpecialistId.ToString("D"),
                Status = summary.Status == EncounterStatus.Completed
                    ? EncounterSummaryStatus.Finalizada
                    : EncounterSummaryStatus.EnCurso,
                EndedAtUtc = summary.EndedAtUtc?.ToString("O") ?? string.Empty
            };
        }
        catch (Exception ex) when (ex is not RpcException)
        {
            throw ClinicalGrpcStatusMapper.ToRpcException(ex, logger, context.CancellationToken);
        }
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
}
