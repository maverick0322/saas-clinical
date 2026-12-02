using Clinical.Application.Common;

namespace Clinical.Application.Authorization;

/// <summary>
/// Resolves effective per-request tenant and organizational authorization context from Platform and Identity.
/// </summary>
public sealed class EffectiveAuthorizationResolver(
    IPlatformTenantAccessClient platformClient,
    IIdentityDirectoryClient identityClient)
{
    public async Task<ClinicalAuthorizationContext> ResolveAsync(
        AuthenticatedClinicalIdentity identity,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(identity);
        cancellationToken.ThrowIfCancellationRequested();

        if (identity.TenantId == Guid.Empty || identity.AccountId == Guid.Empty)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.PermissionDenied,
                "Authenticated identity lacks valid tenant or account context.",
                "CLINICAL_INVALID_AUTH_CONTEXT");
        }

        var platformTask = platformClient.GetTenantAccessStateAsync(identity.TenantId, cancellationToken);
        var identityTask = identityClient.GetAccountAuthorizationContextAsync(
            identity.TenantId,
            identity.AccountId,
            cancellationToken);

        await Task.WhenAll(platformTask, identityTask);

        var platform = await platformTask;
        var account = await identityTask;

        ValidatePlatformDecision(identity.TenantId, platform);
        ValidateIdentityContext(identity, account);

        return new ClinicalAuthorizationContext(
            identity.TenantId,
            identity.AccountId,
            account.Role,
            account.CanPrescribe,
            account.CanRegisterPatients,
            account.CanAssignInitialPrimary,
            account.CanUploadStudies,
            account.LinkedSpecialistIds,
            identity.CorrelationId);
    }

    private static void ValidatePlatformDecision(Guid expectedTenantId, PlatformTenantAccessDecision platform)
    {
        if (platform is null || platform.TenantId != expectedTenantId)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TransientUnavailable,
                "Platform returned an incoherent tenant access decision.",
                "CLINICAL_PLATFORM_INCOHERENT_RESPONSE");
        }

        if (string.Equals(platform.State, "SUSPENDIDA", StringComparison.OrdinalIgnoreCase))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.PermissionDenied,
                "Clinic tenant is suspended.",
                "CLINICAL_TENANT_SUSPENDED");
        }

        if (string.Equals(platform.State, "PENDIENTE_ADMIN", StringComparison.OrdinalIgnoreCase))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.PermissionDenied,
                "Clinic tenant is pending initial administrator activation.",
                "CLINICAL_TENANT_PENDING_ADMIN");
        }

        if (!string.Equals(platform.State, "ACTIVA", StringComparison.OrdinalIgnoreCase) || !platform.MayAuthenticate)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.PermissionDenied,
                "Clinic tenant does not have effective commercial authorization to operate.",
                "CLINICAL_TENANT_ACCESS_DENIED");
        }
    }

    private static void ValidateIdentityContext(
        AuthenticatedClinicalIdentity identity,
        IdentityAccountContext account)
    {
        if (account is null || account.TenantId != identity.TenantId || account.AccountId != identity.AccountId)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TransientUnavailable,
                "Identity returned an incoherent account authorization context.",
                "CLINICAL_IDENTITY_INCOHERENT_RESPONSE");
        }

        if (!account.Active)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.PermissionDenied,
                "Authenticated account is inactive.",
                "CLINICAL_ACCOUNT_DISABLED");
        }

        if (account.MustChangePassword)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.PermissionDenied,
                "Authenticated account must complete mandatory password change before clinical operations.",
                "CLINICAL_PASSWORD_CHANGE_REQUIRED");
        }

        if (account.Role != identity.ClaimedRole)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.PermissionDenied,
                "Token role no longer matches the active organizational role in Identity.",
                "CLINICAL_ROLE_MISMATCH");
        }
    }
}
