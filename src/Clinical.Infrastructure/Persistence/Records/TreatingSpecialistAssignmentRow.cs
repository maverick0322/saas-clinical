namespace Clinical.Infrastructure.Persistence.Records;

internal sealed class TreatingSpecialistAssignmentRow
{
    public Guid Id { get; set; }
    public Guid ClinicalRecordId { get; set; }
    public Guid SpecialistAccountId { get; set; }
    public DateTimeOffset AssignedAtUtc { get; set; }
    public Guid AssignedByAccountId { get; set; }
    public DateTimeOffset? EndedAtUtc { get; set; }
    public Guid? EndedByAccountId { get; set; }
}
