using Clinical.Domain.Common;

namespace Clinical.Domain.Encounters;

public enum EncounterStatus
{
    InProgress = 1,
    Completed = 2
}

public sealed class ClinicalEncounter
{
    public const int ReasonMaxLength = 1000;

    private ClinicalEncounter(
        Guid id,
        Guid clinicalRecordId,
        Guid specialistAccountId,
        Guid? appointmentId,
        string reason,
        EncounterStatus status,
        DateTimeOffset startedAtUtc,
        DateTimeOffset? endedAtUtc,
        Guid concurrencyStamp)
    {
        Id = id;
        ClinicalRecordId = clinicalRecordId;
        SpecialistAccountId = specialistAccountId;
        AppointmentId = appointmentId;
        Reason = reason;
        Status = status;
        StartedAtUtc = startedAtUtc;
        EndedAtUtc = endedAtUtc;
        ConcurrencyStamp = concurrencyStamp;
    }

    public Guid Id { get; }
    public Guid ClinicalRecordId { get; }
    public Guid SpecialistAccountId { get; }
    public Guid? AppointmentId { get; }
    public string Reason { get; }
    public EncounterStatus Status { get; private set; }
    public DateTimeOffset StartedAtUtc { get; }
    public DateTimeOffset? EndedAtUtc { get; private set; }
    public Guid ConcurrencyStamp { get; private set; }

    public static ClinicalEncounter Start(
        Guid id,
        Guid clinicalRecordId,
        Guid specialistAccountId,
        Guid? appointmentId,
        string reason,
        DateTimeOffset utcNow,
        Guid concurrencyStamp)
    {
        DomainTextValidation.RequireNonEmptyGuid(id, "INVALID_ENCOUNTER_ID", "Encounter Id");
        DomainTextValidation.RequireNonEmptyGuid(clinicalRecordId, "INVALID_CLINICAL_RECORD_ID", "ClinicalRecordId");
        DomainTextValidation.RequireNonEmptyGuid(specialistAccountId, "INVALID_SPECIALIST_ID", "SpecialistAccountId");
        DomainTextValidation.RequireNonEmptyGuid(concurrencyStamp, "INVALID_CONCURRENCY_STAMP", "ConcurrencyStamp");

        if (appointmentId.HasValue)
        {
            throw new ClinicalDomainException(
                "AGENDA_INTEGRATION_NOT_ENABLED",
                "AppointmentId cannot be validated because Agenda integration is deferred to CLINICAL-07.");
        }

        var nReason = DomainTextValidation.RequireMultiLine(reason, ReasonMaxLength, "INVALID_ENCOUNTER_REASON", "Reason");

        return new ClinicalEncounter(
            id,
            clinicalRecordId,
            specialistAccountId,
            appointmentId: null,
            nReason,
            EncounterStatus.InProgress,
            ClinicalClock.NormalizeUtc(utcNow),
            endedAtUtc: null,
            concurrencyStamp);
    }

    public static ClinicalEncounter Rehydrate(
        Guid id,
        Guid clinicalRecordId,
        Guid specialistAccountId,
        Guid? appointmentId,
        string reason,
        EncounterStatus status,
        DateTimeOffset startedAtUtc,
        DateTimeOffset? endedAtUtc,
        Guid concurrencyStamp) =>
        new(
            id,
            clinicalRecordId,
            specialistAccountId,
            appointmentId,
            reason,
            status,
            ClinicalClock.NormalizeUtc(startedAtUtc),
            endedAtUtc.HasValue ? ClinicalClock.NormalizeUtc(endedAtUtc.Value) : null,
            concurrencyStamp);

    public void Finalize(DateTimeOffset endedAtUtc, Guid actorAccountId, Guid newConcurrencyStamp)
    {
        if (Status != EncounterStatus.InProgress)
        {
            throw new ClinicalDomainException(
                "ENCOUNTER_ALREADY_FINALIZED",
                "This clinical encounter has already been finalized.");
        }

        DomainTextValidation.RequireNonEmptyGuid(actorAccountId, "INVALID_ACTOR_ID", "ActorAccountId");
        if (actorAccountId != SpecialistAccountId)
        {
            throw new ClinicalDomainException(
                "ENCOUNTER_AUTHOR_MISMATCH",
                "Only the authoring specialist can finalize this clinical encounter.");
        }

        DomainTextValidation.RequireNonEmptyGuid(newConcurrencyStamp, "INVALID_CONCURRENCY_STAMP", "ConcurrencyStamp");

        var normalizedEnd = ClinicalClock.NormalizeUtc(endedAtUtc);
        if (normalizedEnd < StartedAtUtc)
        {
            throw new ClinicalDomainException(
                "INVALID_ENCOUNTER_END_TIME",
                "EndedAtUtc cannot precede StartedAtUtc.");
        }

        Status = EncounterStatus.Completed;
        EndedAtUtc = normalizedEnd;
        ConcurrencyStamp = newConcurrencyStamp;
    }
}
