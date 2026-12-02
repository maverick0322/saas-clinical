using Clinical.Domain.Common;

namespace Clinical.Domain.Notes;

public enum ClinicalNoteStatus
{
    Draft = 1,
    Closed = 2
}

public sealed class ClinicalNote
{
    public const int SectionMaxLength = 8000;

    private ClinicalNote(
        Guid id,
        Guid encounterId,
        Guid authorAccountId,
        string? subjective,
        string? objective,
        string? assessment,
        string? plan,
        ClinicalNoteStatus status,
        DateTimeOffset createdAtUtc,
        DateTimeOffset? updatedAtUtc,
        DateTimeOffset? closedAtUtc,
        Guid concurrencyStamp)
    {
        Id = id;
        EncounterId = encounterId;
        AuthorAccountId = authorAccountId;
        Subjective = subjective;
        Objective = objective;
        Assessment = assessment;
        Plan = plan;
        Status = status;
        CreatedAtUtc = createdAtUtc;
        UpdatedAtUtc = updatedAtUtc;
        ClosedAtUtc = closedAtUtc;
        ConcurrencyStamp = concurrencyStamp;
    }

    public Guid Id { get; }
    public Guid EncounterId { get; }
    public Guid AuthorAccountId { get; }
    public string? Subjective { get; private set; }
    public string? Objective { get; private set; }
    public string? Assessment { get; private set; }
    public string? Plan { get; private set; }
    public ClinicalNoteStatus Status { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; }
    public DateTimeOffset? UpdatedAtUtc { get; private set; }
    public DateTimeOffset? ClosedAtUtc { get; private set; }
    public Guid ConcurrencyStamp { get; private set; }

    public static ClinicalNote CreateDraft(
        Guid id,
        Guid encounterId,
        Guid authorAccountId,
        string? subjective,
        string? objective,
        string? assessment,
        string? plan,
        DateTimeOffset utcNow,
        Guid concurrencyStamp)
    {
        DomainTextValidation.RequireNonEmptyGuid(id, "INVALID_NOTE_ID", "Note Id");
        DomainTextValidation.RequireNonEmptyGuid(encounterId, "INVALID_ENCOUNTER_ID", "EncounterId");
        DomainTextValidation.RequireNonEmptyGuid(authorAccountId, "INVALID_ACTOR_ID", "AuthorAccountId");
        DomainTextValidation.RequireNonEmptyGuid(concurrencyStamp, "INVALID_CONCURRENCY_STAMP", "ConcurrencyStamp");

        return new ClinicalNote(
            id,
            encounterId,
            authorAccountId,
            DomainTextValidation.OptionalMultiLine(subjective, SectionMaxLength, "INVALID_SOAP_SUBJECTIVE", "Subjective"),
            DomainTextValidation.OptionalMultiLine(objective, SectionMaxLength, "INVALID_SOAP_OBJECTIVE", "Objective"),
            DomainTextValidation.OptionalMultiLine(assessment, SectionMaxLength, "INVALID_SOAP_ASSESSMENT", "Assessment"),
            DomainTextValidation.OptionalMultiLine(plan, SectionMaxLength, "INVALID_SOAP_PLAN", "Plan"),
            ClinicalNoteStatus.Draft,
            ClinicalClock.NormalizeUtc(utcNow),
            updatedAtUtc: null,
            closedAtUtc: null,
            concurrencyStamp);
    }

    public static ClinicalNote Rehydrate(
        Guid id,
        Guid encounterId,
        Guid authorAccountId,
        string? subjective,
        string? objective,
        string? assessment,
        string? plan,
        ClinicalNoteStatus status,
        DateTimeOffset createdAtUtc,
        DateTimeOffset? updatedAtUtc,
        DateTimeOffset? closedAtUtc,
        Guid concurrencyStamp) =>
        new(
            id,
            encounterId,
            authorAccountId,
            subjective,
            objective,
            assessment,
            plan,
            status,
            ClinicalClock.NormalizeUtc(createdAtUtc),
            updatedAtUtc.HasValue ? ClinicalClock.NormalizeUtc(updatedAtUtc.Value) : null,
            closedAtUtc.HasValue ? ClinicalClock.NormalizeUtc(closedAtUtc.Value) : null,
            concurrencyStamp);

    public void UpdateDraft(
        string? subjective,
        string? objective,
        string? assessment,
        string? plan,
        DateTimeOffset utcNow,
        Guid actorAccountId,
        Guid newConcurrencyStamp)
    {
        EnsureEditableByAuthor(actorAccountId, newConcurrencyStamp);

        var normalizedNow = ClinicalClock.NormalizeUtc(utcNow);
        if (normalizedNow < CreatedAtUtc)
        {
            throw new ClinicalDomainException("INVALID_UPDATE_TIMESTAMP", "Updated timestamp cannot precede creation timestamp.");
        }

        Subjective = DomainTextValidation.OptionalMultiLine(subjective, SectionMaxLength, "INVALID_SOAP_SUBJECTIVE", "Subjective");
        Objective = DomainTextValidation.OptionalMultiLine(objective, SectionMaxLength, "INVALID_SOAP_OBJECTIVE", "Objective");
        Assessment = DomainTextValidation.OptionalMultiLine(assessment, SectionMaxLength, "INVALID_SOAP_ASSESSMENT", "Assessment");
        Plan = DomainTextValidation.OptionalMultiLine(plan, SectionMaxLength, "INVALID_SOAP_PLAN", "Plan");
        UpdatedAtUtc = normalizedNow;
        ConcurrencyStamp = newConcurrencyStamp;
    }

    public void Close(DateTimeOffset utcNow, Guid actorAccountId, Guid newConcurrencyStamp)
    {
        EnsureEditableByAuthor(actorAccountId, newConcurrencyStamp);

        if (string.IsNullOrWhiteSpace(Subjective)
            && string.IsNullOrWhiteSpace(Objective)
            && string.IsNullOrWhiteSpace(Assessment)
            && string.IsNullOrWhiteSpace(Plan))
        {
            throw new ClinicalDomainException(
                "EMPTY_CLINICAL_NOTE",
                "At least one SOAP section must contain meaningful content before closing the note.");
        }

        var normalizedNow = ClinicalClock.NormalizeUtc(utcNow);
        if (normalizedNow < CreatedAtUtc)
        {
            throw new ClinicalDomainException("INVALID_CLOSE_TIMESTAMP", "Closed timestamp cannot precede creation timestamp.");
        }

        Status = ClinicalNoteStatus.Closed;
        ClosedAtUtc = normalizedNow;
        UpdatedAtUtc = normalizedNow;
        ConcurrencyStamp = newConcurrencyStamp;
    }

    private void EnsureEditableByAuthor(Guid actorAccountId, Guid newConcurrencyStamp)
    {
        if (Status != ClinicalNoteStatus.Draft)
        {
            throw new ClinicalDomainException(
                "CLINICAL_NOTE_ALREADY_CLOSED",
                "A closed clinical note is immutable; record an addendum instead.");
        }

        DomainTextValidation.RequireNonEmptyGuid(actorAccountId, "INVALID_ACTOR_ID", "ActorAccountId");
        if (actorAccountId != AuthorAccountId)
        {
            throw new ClinicalDomainException(
                "CLINICAL_NOTE_AUTHOR_MISMATCH",
                "Only the authoring specialist can modify or close this draft clinical note.");
        }

        DomainTextValidation.RequireNonEmptyGuid(newConcurrencyStamp, "INVALID_CONCURRENCY_STAMP", "ConcurrencyStamp");
    }
}

public sealed class ClinicalNoteAddendum
{
    public const int ReasonMaxLength = 1000;
    public const int ContentMaxLength = 8000;

    private ClinicalNoteAddendum(
        Guid id,
        Guid clinicalNoteId,
        Guid authorAccountId,
        DateTimeOffset createdAtUtc,
        string reason,
        string content)
    {
        Id = id;
        ClinicalNoteId = clinicalNoteId;
        AuthorAccountId = authorAccountId;
        CreatedAtUtc = createdAtUtc;
        Reason = reason;
        Content = content;
    }

    public Guid Id { get; }
    public Guid ClinicalNoteId { get; }
    public Guid AuthorAccountId { get; }
    public DateTimeOffset CreatedAtUtc { get; }
    public string Reason { get; }
    public string Content { get; }

    public static ClinicalNoteAddendum Create(
        Guid id,
        Guid clinicalNoteId,
        Guid authorAccountId,
        DateTimeOffset utcNow,
        string reason,
        string content)
    {
        DomainTextValidation.RequireNonEmptyGuid(id, "INVALID_ADDENDUM_ID", "Addendum Id");
        DomainTextValidation.RequireNonEmptyGuid(clinicalNoteId, "INVALID_NOTE_ID", "ClinicalNoteId");
        DomainTextValidation.RequireNonEmptyGuid(authorAccountId, "INVALID_ACTOR_ID", "AuthorAccountId");

        var nReason = DomainTextValidation.RequireMultiLine(reason, ReasonMaxLength, "INVALID_ADDENDUM_REASON", "Reason");
        var nContent = DomainTextValidation.RequireMultiLine(content, ContentMaxLength, "INVALID_ADDENDUM_CONTENT", "Content");

        return new ClinicalNoteAddendum(
            id,
            clinicalNoteId,
            authorAccountId,
            ClinicalClock.NormalizeUtc(utcNow),
            nReason,
            nContent);
    }

    public static ClinicalNoteAddendum Rehydrate(
        Guid id,
        Guid clinicalNoteId,
        Guid authorAccountId,
        DateTimeOffset createdAtUtc,
        string reason,
        string content) =>
        new(
            id,
            clinicalNoteId,
            authorAccountId,
            ClinicalClock.NormalizeUtc(createdAtUtc),
            reason,
            content);
}
