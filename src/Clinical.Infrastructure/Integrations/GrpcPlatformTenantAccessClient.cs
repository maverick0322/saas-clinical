using System.Security.Cryptography.X509Certificates;
using Clinical.Application.Authorization;
using Clinical.Application.Common;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Saas.Contracts.PlatformIdentity.V1;
using ProtoState = Saas.Contracts.PlatformIdentity.V1.TenantOperationalState;

namespace Clinical.Infrastructure.Integrations;

internal sealed class GrpcPlatformTenantAccessClient(
    IOptions<PlatformGrpcClientOptions> optionsAccessor,
    TimeProvider timeProvider,
    ILogger<GrpcPlatformTenantAccessClient> logger)
    : IPlatformTenantAccessClient, IDisposable
{
    private readonly Lock _sync = new();
    private GrpcChannel? _channel;
    private X509Certificate2Collection? _customRoots;
    private TenantAccessService.TenantAccessServiceClient? _client;
    private string? _serviceKey;

    public async Task<PlatformTenantAccessDecision> GetTenantAccessStateAsync(
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (client, serviceKey, timeoutSeconds) = GetOrInitializeClient();

        var request = new GetTenantAccessStateRequest { TenantId = tenantId.ToString("D") };
        var headers = new Metadata { { "x-internal-service-key", serviceKey } };
        var deadline = timeProvider.GetUtcNow().UtcDateTime.AddSeconds(Math.Clamp(timeoutSeconds, 1, 30));

        try
        {
            var response = await client.GetTenantAccessStateAsync(
                request,
                headers,
                deadline,
                cancellationToken);

            if (!Guid.TryParse(response.TenantId, out var returnedTenantId) || returnedTenantId == Guid.Empty)
            {
                logger.LogError("Platform returned invalid tenant_id for TenantId={TenantId}.", tenantId);
                throw new ClinicalApplicationException(
                    ClinicalErrorCode.TransientUnavailable,
                    "Platform returned an invalid tenant access response.",
                    "CLINICAL_PLATFORM_INVALID_RESPONSE");
            }

            var mappedState = MapState(response.State);
            if (mappedState is null)
            {
                logger.LogError(
                    "Platform returned unknown operational state {State} for TenantId={TenantId}.",
                    response.State,
                    tenantId);
                throw new ClinicalApplicationException(
                    ClinicalErrorCode.TransientUnavailable,
                    "Platform returned an unknown tenant operational state.",
                    "CLINICAL_PLATFORM_INVALID_RESPONSE");
            }

            return new PlatformTenantAccessDecision(returnedTenantId, mappedState, response.MayAuthenticate);
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.Cancelled && cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException("Platform gRPC call was cancelled by caller.", ex, cancellationToken);
        }
        catch (RpcException ex)
        {
            throw TranslateRpcException(ex, tenantId);
        }
    }

    private (TenantAccessService.TenantAccessServiceClient Client, string ServiceKey, int TimeoutSeconds) GetOrInitializeClient()
    {
        lock (_sync)
        {
            var opts = optionsAccessor.Value;
            if (!opts.IsConfigured)
            {
                logger.LogError("Platform gRPC client is not configured.");
                throw new ClinicalApplicationException(
                    ClinicalErrorCode.TransientUnavailable,
                    "Platform access verification dependency is not configured.",
                    "CLINICAL_PLATFORM_UNAVAILABLE");
            }

            if (_client is not null && _serviceKey is not null)
            {
                return (_client, _serviceKey, opts.TimeoutSeconds);
            }

            try
            {
                _serviceKey = GrpcTlsClientChannelFactory.LoadPlatformCanonicalServiceKey(
                    opts.InternalServiceKeyFilePath,
                    logger);
                (_channel, _customRoots) = GrpcTlsClientChannelFactory.CreateChannel(
                    opts.GrpcAddress,
                    opts.ServerCaCertificatePath,
                    timeProvider,
                    PlatformGrpcClientOptions.SectionName,
                    logger);
                _client = new TenantAccessService.TenantAccessServiceClient(_channel);
                return (_client, _serviceKey, opts.TimeoutSeconds);
            }
            catch (InvalidOperationException ex)
            {
                logger.LogError("Platform gRPC client configuration is invalid ({ExceptionType}).", ex.GetType().Name);
                throw new ClinicalApplicationException(
                    ClinicalErrorCode.TransientUnavailable,
                    "Platform access verification dependency is misconfigured.",
                    "CLINICAL_PLATFORM_UNAVAILABLE");
            }
        }
    }

    private ClinicalApplicationException TranslateRpcException(RpcException ex, Guid tenantId)
    {
        if (ex.StatusCode == StatusCode.NotFound)
        {
            logger.LogWarning("Platform reported tenant not found for TenantId={TenantId}.", tenantId);
            return new ClinicalApplicationException(
                ClinicalErrorCode.PermissionDenied,
                "Clinic tenant was not found in Platform.",
                "CLINICAL_TENANT_NOT_FOUND");
        }

        if (ex.StatusCode == StatusCode.DeadlineExceeded)
        {
            logger.LogError("Platform GetTenantAccessState timed out for TenantId={TenantId}.", tenantId);
            return new ClinicalApplicationException(
                ClinicalErrorCode.OperationTimeout,
                "Platform access verification timed out.",
                "CLINICAL_PLATFORM_TIMEOUT");
        }

        logger.LogError(
            "Platform GetTenantAccessState failed (StatusCode={StatusCode}) for TenantId={TenantId}.",
            ex.StatusCode,
            tenantId);
        return new ClinicalApplicationException(
            ClinicalErrorCode.TransientUnavailable,
            "Platform access verification dependency is currently unavailable.",
            "CLINICAL_PLATFORM_UNAVAILABLE");
    }

    private static string? MapState(ProtoState state) =>
        state switch
        {
            ProtoState.PendienteAdmin => "PENDIENTE_ADMIN",
            ProtoState.Activa => "ACTIVA",
            ProtoState.Suspendida => "SUSPENDIDA",
            _ => null
        };

    public void Dispose()
    {
        lock (_sync)
        {
            _client = null;
            _serviceKey = null;
            _channel?.Dispose();
            _channel = null;
            GrpcTlsClientChannelFactory.DisposeCertificateCollection(_customRoots);
            _customRoots = null;
        }
    }
}
