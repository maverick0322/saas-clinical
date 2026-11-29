using Clinical.Application.Features.Tenants.EnsureClinicalTenantReady;
using Google.Protobuf;
using Grpc.Core;
using Saas.Contracts.PlatformClinical.V1;

namespace Clinical.Api.Grpc;

internal sealed class ClinicalProvisioningGrpcService(
    EnsureClinicalTenantReadyHandler handler,
    InternalServiceKeyAuthenticator authenticator,
    ILogger<ClinicalProvisioningGrpcService> logger)
    : ClinicalProvisioningService.ClinicalProvisioningServiceBase
{
    public override async Task<EnsureClinicalTenantReadyResponse> EnsureClinicalTenantReady(
        EnsureClinicalTenantReadyRequest request,
        ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);

        var httpContext = context.GetHttpContext();
        if (!httpContext.Request.IsHttps)
        {
            logger.LogWarning("Rejected plaintext non-TLS internal gRPC request.");
            throw new RpcException(new Status(
                StatusCode.PermissionDenied,
                "[CLINICAL_INSECURE_TRANSPORT] Clinical internal gRPC requires HTTPS/TLS transport."));
        }

        authenticator.EnsureAuthenticated(context.RequestHeaders);

        var tenantId = ParseRequiredUuid(request.TenantId, "tenant_id", "CLINICAL_INVALID_TENANT_ID");
        var operationId = ParseRequiredUuid(request.OperationId, "operation_id", "CLINICAL_INVALID_OPERATION_ID");

        var command = new EnsureClinicalTenantReadyCommand(
            tenantId,
            operationId,
            request.ProvisioningRequestId,
            request.InfrastructureResourceRef,
            request.EncryptionKeyVersion,
            request.EncryptionKeyFingerprint.ToByteArray());

        try
        {
            var result = await handler.HandleAsync(command, context.CancellationToken);
            return new EnsureClinicalTenantReadyResponse
            {
                TenantId = result.TenantId.ToString("D"),
                OperationId = result.OperationId.ToString("D"),
                ProvisioningRequestId = result.ProvisioningRequestId,
                InfrastructureResourceRef = result.InfrastructureResourceRef,
                Status = ClinicalProvisioningStatus.Ready,
                MigrationVersion = result.MigrationVersion,
                EncryptionKeyVersion = result.EncryptionKeyVersion,
                EncryptionKeyFingerprint = ByteString.CopyFrom(result.EncryptionKeyFingerprint)
            };
        }
        catch (Exception ex)
        {
            throw ClinicalGrpcStatusMapper.ToRpcException(ex, logger, context.CancellationToken);
        }
    }

    private static Guid ParseRequiredUuid(string? raw, string fieldName, string stableErrorCode)
    {
        if (string.IsNullOrWhiteSpace(raw)
            || !string.Equals(raw, raw.Trim(), StringComparison.Ordinal)
            || !Guid.TryParse(raw, out var parsed)
            || parsed == Guid.Empty)
        {
            throw new RpcException(new Status(
                StatusCode.InvalidArgument,
                $"[{stableErrorCode}] Field '{fieldName}' must be a valid non-empty UUID."));
        }

        return parsed;
    }
}
