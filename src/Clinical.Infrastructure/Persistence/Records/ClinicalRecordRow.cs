namespace Clinical.Infrastructure.Persistence.Records;

internal sealed class ClinicalRecordRow
{
    public Guid Id { get; set; }
    public Guid PatientId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public Guid CreatedBy { get; set; }
}
