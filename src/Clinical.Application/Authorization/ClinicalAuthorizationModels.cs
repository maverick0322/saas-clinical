using Clinical.Application.Common;

namespace Clinical.Application.Authorization;

public enum ClinicalOrgRole
{
    AdminClinica = 1,
    Especialista = 2,
    Auxiliar = 3
}

public sealed record AuthenticatedClinicalIdentity(
    Guid TenantId,
    Guid AccountId,
    ClinicalOrgRole ClaimedRole,
    string CorrelationId);

public sealed record PlatformTenantAccessDecision(
    Guid TenantId,
    string State,
    bool MayAuthenticate);

public sealed record IdentityAccountContext(
    Guid TenantId,
    Guid AccountId,
    ClinicalOrgRole Role,
    bool Active,
    bool MustChangePassword,
    bool CanPrescribe,
    bool CanRegisterPatients,
    bool CanAssignInitialPrimary,
    bool CanUploadStudies,
    IReadOnlySet<Guid> LinkedSpecialistIds);

public sealed record IdentitySpecialistSummary(
    Guid TenantId,
    Guid SpecialistId,
    bool Active,
    string FullName,
    string Specialty);

public sealed record ClinicalAuthorizationContext(
    Guid TenantId,
    Guid AccountId,
    ClinicalOrgRole Role,
    bool CanPrescribe,
    bool CanRegisterPatients,
    bool CanAssignInitialPrimary,
    bool CanUploadStudies,
    IReadOnlySet<Guid> LinkedSpecialistIds,
    string CorrelationId)
{
    public TenantExecutionContext ToExecutionContext() => new(TenantId, AccountId);
}

public sealed record ClinicalPatientAccessScope(
    bool AllowAllTenantPatients,
    IReadOnlySet<Guid> AllowedSpecialistIds)
{
    private static readonly IReadOnlySet<Guid> EmptyIds = new HashSet<Guid>();

    public static ClinicalPatientAccessScope AllTenantPatients { get; } = new(true, EmptyIds);

    public static ClinicalPatientAccessScope ByActiveClinicalSpecialists(IReadOnlySet<Guid> specialistIds) =>
        new(false, specialistIds);
}

public interface IPlatformTenantAccessClient
{
    Task<PlatformTenantAccessDecision> GetTenantAccessStateAsync(
        Guid tenantId,
        CancellationToken cancellationToken);
}

public interface IIdentityDirectoryClient
{
    Task<IdentityAccountContext> GetAccountAuthorizationContextAsync(
        Guid tenantId,
        Guid accountId,
        CancellationToken cancellationToken);

    Task<IdentitySpecialistSummary?> GetSpecialistAsync(
        Guid tenantId,
        Guid specialistId,
        CancellationToken cancellationToken);
}
