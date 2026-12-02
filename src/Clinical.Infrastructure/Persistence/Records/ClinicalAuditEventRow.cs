namespace Clinical.Infrastructure.Persistence.Records;

internal sealed class ClinicalAuditEventRow
{
    public Guid Id { get; set; }
    public DateTimeOffset OccurredAtUtc { get; set; }
    public Guid ActorAccountId { get; set; }
    public string ActorRole { get; set; } = string.Empty;
    public string Operation { get; set; } = string.Empty;
    public string ResourceType { get; set; } = string.Empty;
    public Guid? ResourceId { get; set; }
    public string Outcome { get; set; } = string.Empty;
    public string? ReasonCode { get; set; }
    public string? CorrelationId { get; set; }
}
