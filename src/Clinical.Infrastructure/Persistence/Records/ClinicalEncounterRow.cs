namespace Clinical.Infrastructure.Persistence.Records;

internal sealed class ClinicalEncounterRow
{
    public Guid Id { get; set; }
    public Guid ClinicalRecordId { get; set; }
    public Guid SpecialistAccountId { get; set; }
    public Guid? AppointmentId { get; set; }
    public byte[] ReasonCipher { get; set; } = [];
    public string Status { get; set; } = string.Empty;
    public DateTimeOffset StartedAtUtc { get; set; }
    public DateTimeOffset? EndedAtUtc { get; set; }
    public Guid ConcurrencyStamp { get; set; }
}
