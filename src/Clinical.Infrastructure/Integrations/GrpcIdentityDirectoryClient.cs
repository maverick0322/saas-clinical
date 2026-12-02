using System.Security.Cryptography.X509Certificates;
using Clinical.Application.Authorization;
using Clinical.Application.Common;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Saas.Contracts.IdentityDirectory.V1;

namespace Clinical.Infrastructure.Integrations;

internal sealed class GrpcIdentityDirectoryClient(
    IOptions<IdentityGrpcClientOptions> optionsAccessor,
    TimeProvider timeProvider,
    ILogger<GrpcIdentityDirectoryClient> logger)
    : IIdentityDirectoryClient, IDisposable
{
    private readonly Lock _sync = new();
    private GrpcChannel? _channel;
    private X509Certificate2Collection? _customRoots;
    private IdentityDirectoryService.IdentityDirectoryServiceClient? _client;
    private string? _serviceKey;

    public async Task<IdentityAccountContext> GetAccountAuthorizationContextAsync(
        Guid tenantId,
        Guid accountId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (client, serviceKey, timeoutSeconds) = GetOrInitializeClient();

        var request = new GetAccountAuthorizationContextRequest
        {
            TenantId = tenantId.ToString("D"),
            AccountId = accountId.ToString("D")
        };
        var headers = new Metadata { { "x-internal-service-key", serviceKey } };
        var deadline = timeProvider.GetUtcNow().UtcDateTime.AddSeconds(Math.Clamp(timeoutSeconds, 1, 30));

        try
        {
            var response = await client.GetAccountAuthorizationContextAsync(
                request,
                headers,
                deadline,
                cancellationToken);

            return MapAccountContext(response, tenantId);
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.Cancelled && cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException("Identity gRPC call was cancelled by caller.", ex, cancellationToken);
        }
        catch (RpcException ex)
        {
            throw TranslateAccountContextException(ex, tenantId, accountId);
        }
    }

    public async Task<IdentitySpecialistSummary?> GetSpecialistAsync(
        Guid tenantId,
        Guid specialistId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (client, serviceKey, timeoutSeconds) = GetOrInitializeClient();

        var request = new GetSpecialistRequest
        {
            TenantId = tenantId.ToString("D"),
            SpecialistId = specialistId.ToString("D")
        };
        var headers = new Metadata { { "x-internal-service-key", serviceKey } };
        var deadline = timeProvider.GetUtcNow().UtcDateTime.AddSeconds(Math.Clamp(timeoutSeconds, 1, 30));

        try
        {
            var response = await client.GetSpecialistAsync(
                request,
                headers,
                deadline,
                cancellationToken);

            if (!Guid.TryParse(response.TenantId, out var returnedTenantId) ||
                !Guid.TryParse(response.SpecialistId, out var returnedSpecialistId) ||
                returnedTenantId == Guid.Empty ||
                returnedSpecialistId == Guid.Empty)
            {
                logger.LogError("Identity GetSpecialist returned invalid identifiers for TenantId={TenantId}.", tenantId);
                throw new ClinicalApplicationException(
                    ClinicalErrorCode.TransientUnavailable,
                    "Identity directory returned an invalid specialist response.",
                    "CLINICAL_IDENTITY_INVALID_RESPONSE");
            }

            return new IdentitySpecialistSummary(
                returnedTenantId,
                returnedSpecialistId,
                response.Active,
                response.FullName ?? string.Empty,
                response.Specialty ?? string.Empty);
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.Cancelled && cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException("Identity GetSpecialist gRPC call was cancelled by caller.", ex, cancellationToken);
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.NotFound)
        {
            return null;
        }
        catch (RpcException ex)
        {
            throw TranslateSpecialistException(ex, tenantId, specialistId);
        }
    }

    private IdentityAccountContext MapAccountContext(GetAccountAuthorizationContextResponse response, Guid expectedTenantId)
    {
        if (!Guid.TryParse(response.TenantId, out var returnedTenantId) ||
            !Guid.TryParse(response.AccountId, out var returnedAccountId) ||
            returnedTenantId == Guid.Empty ||
            returnedAccountId == Guid.Empty)
        {
            logger.LogError("Identity returned invalid UUIDs for TenantId={TenantId}.", expectedTenantId);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TransientUnavailable,
                "Identity directory returned an invalid authorization context.",
                "CLINICAL_IDENTITY_INVALID_RESPONSE");
        }

        var role = MapRole(response.Role);
        if (role is null || response.Permissions is null)
        {
            logger.LogError("Identity returned unknown role or missing permissions for TenantId={TenantId}.", expectedTenantId);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TransientUnavailable,
                "Identity directory returned an incomplete authorization context.",
                "CLINICAL_IDENTITY_INVALID_RESPONSE");
        }

        var linked = new HashSet<Guid>();
        foreach (var rawId in response.LinkedSpecialistIds)
        {
            if (!Guid.TryParse(rawId, out var specId) || specId == Guid.Empty)
            {
                logger.LogError("Identity returned invalid linked_specialist_id for TenantId={TenantId}.", expectedTenantId);
                throw new ClinicalApplicationException(
                    ClinicalErrorCode.TransientUnavailable,
                    "Identity directory returned invalid specialist link identifiers.",
                    "CLINICAL_IDENTITY_INVALID_RESPONSE");
            }

            linked.Add(specId);
        }

        return new IdentityAccountContext(
            returnedTenantId,
            returnedAccountId,
            role.Value,
            response.Active,
            response.MustChangePassword,
            response.Permissions.CanPrescribe,
            response.Permissions.CanRegisterPatients,
            response.Permissions.CanAssignInitialPrimary,
            response.Permissions.CanUploadStudies,
            linked);
    }

    private (IdentityDirectoryService.IdentityDirectoryServiceClient Client, string ServiceKey, int TimeoutSeconds) GetOrInitializeClient()
    {
        lock (_sync)
        {
            var opts = optionsAccessor.Value;
            if (!opts.IsConfigured)
            {
                logger.LogError("Identity gRPC client is not configured.");
                throw new ClinicalApplicationException(
                    ClinicalErrorCode.TransientUnavailable,
                    "Identity directory dependency is not configured.",
                    "CLINICAL_IDENTITY_UNAVAILABLE");
            }

            if (_client is not null && _serviceKey is not null)
            {
                return (_client, _serviceKey, opts.TimeoutSeconds);
            }

            try
            {
                _serviceKey = GrpcTlsClientChannelFactory.LoadUtf8ServiceKey(
                    opts.InternalServiceKeyFilePath,
                    IdentityGrpcClientOptions.MinimumServiceKeyBytes,
                    "Identity:InternalServiceKeyFilePath",
                    logger);
                (_channel, _customRoots) = GrpcTlsClientChannelFactory.CreateChannel(
                    opts.GrpcAddress,
                    opts.ServerCaCertificatePath,
                    timeProvider,
                    IdentityGrpcClientOptions.SectionName,
                    logger);
                _client = new IdentityDirectoryService.IdentityDirectoryServiceClient(_channel);
                return (_client, _serviceKey, opts.TimeoutSeconds);
            }
            catch (InvalidOperationException ex)
            {
                logger.LogError("Identity gRPC client configuration is invalid ({ExceptionType}).", ex.GetType().Name);
                throw new ClinicalApplicationException(
                    ClinicalErrorCode.TransientUnavailable,
                    "Identity directory dependency is misconfigured.",
                    "CLINICAL_IDENTITY_UNAVAILABLE");
            }
        }
    }

    private ClinicalApplicationException TranslateAccountContextException(RpcException ex, Guid tenantId, Guid accountId)
    {
        if (ex.StatusCode == StatusCode.NotFound)
        {
            logger.LogWarning("Identity account not found for TenantId={TenantId}, AccountId={AccountId}.", tenantId, accountId);
            return new ClinicalApplicationException(
                ClinicalErrorCode.PermissionDenied,
                "Authenticated account does not exist in the clinic directory.",
                "CLINICAL_ACCOUNT_NOT_FOUND");
        }

        if (ex.StatusCode == StatusCode.PermissionDenied || ex.StatusCode == StatusCode.InvalidArgument)
        {
            logger.LogWarning(
                "Identity rejected account context (StatusCode={StatusCode}) for TenantId={TenantId}, AccountId={AccountId}.",
                ex.StatusCode,
                tenantId,
                accountId);
            return new ClinicalApplicationException(
                ClinicalErrorCode.PermissionDenied,
                "Authenticated account is not valid for this tenant.",
                "CLINICAL_ACCOUNT_TENANT_MISMATCH");
        }

        return TranslateTransportFailure(ex, "GetAccountAuthorizationContext", tenantId);
    }

    private ClinicalApplicationException TranslateSpecialistException(RpcException ex, Guid tenantId, Guid specialistId)
    {
        if (ex.StatusCode == StatusCode.FailedPrecondition)
        {
            return new ClinicalApplicationException(
                ClinicalErrorCode.BusinessRuleConflict,
                "Selected account does not hold the ESPECIALISTA role.",
                "CLINICAL_SPECIALIST_ROLE_INCOMPATIBLE");
        }

        if (ex.StatusCode == StatusCode.PermissionDenied)
        {
            return new ClinicalApplicationException(
                ClinicalErrorCode.BusinessRuleConflict,
                "Selected specialist does not belong to the active clinic tenant.",
                "CLINICAL_SPECIALIST_TENANT_MISMATCH");
        }

        if (ex.StatusCode == StatusCode.InvalidArgument)
        {
            return new ClinicalApplicationException(
                ClinicalErrorCode.ValidationFailed,
                "Specialist identifier is invalid.",
                "CLINICAL_INVALID_SPECIALIST_ID");
        }

        return TranslateTransportFailure(ex, $"GetSpecialist({specialistId})", tenantId);
    }

    private ClinicalApplicationException TranslateTransportFailure(RpcException ex, string operation, Guid tenantId)
    {
        if (ex.StatusCode == StatusCode.DeadlineExceeded)
        {
            logger.LogError("Identity {Operation} timed out for TenantId={TenantId}.", operation, tenantId);
            return new ClinicalApplicationException(
                ClinicalErrorCode.OperationTimeout,
                "Identity directory verification timed out.",
                "CLINICAL_IDENTITY_TIMEOUT");
        }

        logger.LogError(
            "Identity {Operation} failed (StatusCode={StatusCode}) for TenantId={TenantId}.",
            operation,
            ex.StatusCode,
            tenantId);
        return new ClinicalApplicationException(
            ClinicalErrorCode.TransientUnavailable,
            "Identity directory dependency is currently unavailable.",
            "CLINICAL_IDENTITY_UNAVAILABLE");
    }

    private static ClinicalOrgRole? MapRole(OrganizationalRole role) =>
        role switch
        {
            OrganizationalRole.AdminClinica => ClinicalOrgRole.AdminClinica,
            OrganizationalRole.Especialista => ClinicalOrgRole.Especialista,
            OrganizationalRole.Auxiliar => ClinicalOrgRole.Auxiliar,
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
