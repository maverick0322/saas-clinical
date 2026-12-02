using Clinical.Domain.Common;

namespace Clinical.Application.Common;

/// <summary>
/// Explicit trusted execution context passed from a verified boundary into internal operations.
/// </summary>
public sealed record TenantExecutionContext
{
    public TenantExecutionContext(Guid tenantId, Guid actorAccountId)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ClinicalDomainException("INVALID_TENANT_ID", "TenantId cannot be empty.");
        }

        if (actorAccountId == Guid.Empty)
        {
            throw new ClinicalDomainException("INVALID_ACTOR_ID", "ActorAccountId cannot be empty.");
        }

        TenantId = tenantId;
        ActorAccountId = actorAccountId;
    }

    public Guid TenantId { get; }
    public Guid ActorAccountId { get; }
}
