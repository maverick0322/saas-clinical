using Clinical.Domain.Common;

namespace Clinical.Domain.Indications;

public enum IndicationCategory
{
    GeneralRecommendations = 1,
    Care = 2,
    FollowUp = 3,
    StudyRequest = 4
}

public sealed class ClinicalIndication
{
    public const int DescriptionMaxLength = 4000;

    private ClinicalIndication(
        Guid id,
        Guid encounterId,
        Guid authorAccountId,
        IndicationCategory category,
        string description,
        DateTimeOffset createdAtUtc)
    {
        Id = id;
        EncounterId = encounterId;
        AuthorAccountId = authorAccountId;
        Category = category;
        Description = description;
        CreatedAtUtc = createdAtUtc;
    }

    public Guid Id { get; }
    public Guid EncounterId { get; }
    public Guid AuthorAccountId { get; }
    public IndicationCategory Category { get; }
    public string Description { get; }
    public DateTimeOffset CreatedAtUtc { get; }

    public static ClinicalIndication Create(
        Guid id,
        Guid encounterId,
        Guid authorAccountId,
        IndicationCategory category,
        string description,
        DateTimeOffset utcNow)
    {
        DomainTextValidation.RequireNonEmptyGuid(id, "INVALID_INDICATION_ID", "Indication Id");
        DomainTextValidation.RequireNonEmptyGuid(encounterId, "INVALID_ENCOUNTER_ID", "EncounterId");
        DomainTextValidation.RequireNonEmptyGuid(authorAccountId, "INVALID_ACTOR_ID", "AuthorAccountId");

        if (!Enum.IsDefined(category))
        {
            throw new ClinicalDomainException("INVALID_INDICATION_CATEGORY", "Indication category is not supported.");
        }

        var nDescription = DomainTextValidation.RequireMultiLine(
            description,
            DescriptionMaxLength,
            "INVALID_INDICATION_DESCRIPTION",
            "Description");

        return new ClinicalIndication(
            id,
            encounterId,
            authorAccountId,
            category,
            nDescription,
            ClinicalClock.NormalizeUtc(utcNow));
    }

    public static ClinicalIndication Rehydrate(
        Guid id,
        Guid encounterId,
        Guid authorAccountId,
        IndicationCategory category,
        string description,
        DateTimeOffset createdAtUtc) =>
        new(
            id,
            encounterId,
            authorAccountId,
            category,
            description,
            ClinicalClock.NormalizeUtc(createdAtUtc));
}
