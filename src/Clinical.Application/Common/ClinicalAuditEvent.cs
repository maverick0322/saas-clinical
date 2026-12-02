namespace Clinical.Application.Common;

public enum ClinicalAuditOutcome
{
    Succeeded = 1,
    Denied = 2,
    Failed = 3
}

/// <summary>
/// Functional audit entry without patient PII, clinical content, credentials, or tokens.
/// </summary>
public sealed record ClinicalAuditEvent(
    Guid Id,
    DateTimeOffset OccurredAtUtc,
    Guid ActorAccountId,
    string ActorRole,
    string Operation,
    string ResourceType,
    Guid? ResourceId,
    ClinicalAuditOutcome Outcome,
    string? ReasonCode,
    string? CorrelationId);

public interface IClinicalAuditWriter
{
    Task WriteAsync(
        Guid tenantId,
        ClinicalAuditEvent auditEvent,
        CancellationToken cancellationToken);
}
