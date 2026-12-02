using Clinical.Application.Common;
using Clinical.Infrastructure.Persistence.Records;
using Microsoft.Extensions.Logging;

namespace Clinical.Infrastructure.Persistence;

internal sealed class EfClinicalAuditWriter(
    TenantDatabaseSessionFactory sessionFactory,
    ILogger<EfClinicalAuditWriter> logger) : IClinicalAuditWriter
{
    public async Task WriteAsync(
        Guid tenantId,
        ClinicalAuditEvent auditEvent,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(auditEvent);

        try
        {
            await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, cancellationToken);
            session.DbContext.ClinicalAuditEvents.Add(ToRow(auditEvent));
            await session.DbContext.SaveChangesAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (ClinicalApplicationException ex)
        {
            logger.LogWarning(
                "Could not persist audit event {Operation} for TenantId={TenantId} (ErrorCode={ErrorCode}).",
                auditEvent.Operation,
                tenantId,
                ex.StableErrorCode ?? ex.ErrorCode.ToString());
        }
        catch (Exception ex)
        {
            logger.LogError(
                "Unexpected failure persisting audit event {Operation} for TenantId={TenantId} (ExceptionType={ExceptionType}).",
                auditEvent.Operation,
                tenantId,
                ex.GetType().Name);
        }
    }

    internal static ClinicalAuditEventRow ToRow(ClinicalAuditEvent auditEvent) =>
        new()
        {
            Id = auditEvent.Id,
            OccurredAtUtc = auditEvent.OccurredAtUtc.ToUniversalTime(),
            ActorAccountId = auditEvent.ActorAccountId,
            ActorRole = auditEvent.ActorRole,
            Operation = auditEvent.Operation,
            ResourceType = auditEvent.ResourceType,
            ResourceId = auditEvent.ResourceId,
            Outcome = auditEvent.Outcome.ToString(),
            ReasonCode = auditEvent.ReasonCode,
            CorrelationId = auditEvent.CorrelationId
        };
}
