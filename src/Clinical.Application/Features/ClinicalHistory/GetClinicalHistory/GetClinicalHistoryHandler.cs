using Clinical.Application.Common;
using Clinical.Domain.ClinicalHistory;

namespace Clinical.Application.Features.ClinicalHistory.GetClinicalHistory;

public sealed record GetClinicalHistoryQuery(Guid ClinicalRecordId);

public sealed record AllergyView(
    Guid Id,
    string Allergen,
    string? Reaction,
    AllergySeverity? Severity,
    ClinicalInformationSource Source,
    DateTimeOffset RecordedAtUtc,
    Guid RecordedBy);

public sealed record MedicalHistoryEntryView(
    Guid Id,
    MedicalHistoryCategory Category,
    string Description,
    ClinicalInformationSource Source,
    DateTimeOffset RecordedAtUtc,
    Guid RecordedBy);

public sealed record ClinicalHistoryView(
    Guid ClinicalRecordId,
    bool Exists,
    BloodType? BloodType,
    DateTimeOffset? BloodTypeRecordedAtUtc,
    Guid? BloodTypeRecordedBy,
    AllergyStatus AllergyStatus,
    bool? NoKnownAllergies,
    DateTimeOffset? NoKnownAllergiesRecordedAtUtc,
    Guid? NoKnownAllergiesRecordedBy,
    IReadOnlyList<AllergyView> Allergies,
    IReadOnlyList<MedicalHistoryEntryView> MedicalHistoryEntries,
    DateTimeOffset? CreatedAtUtc,
    Guid? CreatedBy,
    DateTimeOffset? UpdatedAtUtc,
    Guid? UpdatedBy,
    Guid? ConcurrencyStamp);

public sealed class GetClinicalHistoryHandler(IClinicalHistoryPersistence persistence)
{
    public async Task<ClinicalHistoryView> HandleAsync(
        TenantExecutionContext context,
        GetClinicalHistoryQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(query);

        if (query.ClinicalRecordId == Guid.Empty)
        {
            throw new ClinicalApplicationException(ClinicalErrorCode.ValidationFailed, "ClinicalRecordId cannot be empty.");
        }

        var details = await persistence.GetByClinicalRecordIdAsync(context, query.ClinicalRecordId, cancellationToken);
        if (details is null)
        {
            var exists = await persistence.ClinicalRecordExistsAsync(context, query.ClinicalRecordId, cancellationToken);
            if (!exists)
            {
                throw new ClinicalApplicationException(ClinicalErrorCode.NotFound, "Clinical record was not found.");
            }

            return new ClinicalHistoryView(
                query.ClinicalRecordId,
                Exists: false,
                BloodType: null,
                BloodTypeRecordedAtUtc: null,
                BloodTypeRecordedBy: null,
                AllergyStatus: AllergyStatus.Unknown,
                NoKnownAllergies: null,
                NoKnownAllergiesRecordedAtUtc: null,
                NoKnownAllergiesRecordedBy: null,
                Allergies: [],
                MedicalHistoryEntries: [],
                CreatedAtUtc: null,
                CreatedBy: null,
                UpdatedAtUtc: null,
                UpdatedBy: null,
                ConcurrencyStamp: null);
        }

        var history = details.History;
        var allergyViews = details.Allergies
            .Select(a => new AllergyView(
                a.Id,
                a.Allergen,
                a.Reaction,
                a.Severity,
                a.Source,
                a.RecordedAt,
                a.RecordedBy))
            .ToArray();

        var entryViews = details.MedicalHistoryEntries
            .Select(e => new MedicalHistoryEntryView(
                e.Id,
                e.Category,
                e.Description,
                e.Source,
                e.RecordedAt,
                e.RecordedBy))
            .ToArray();

        return new ClinicalHistoryView(
            history.ClinicalRecordId,
            Exists: true,
            history.BloodType,
            history.BloodTypeRecordedAt,
            history.BloodTypeRecordedBy,
            history.ResolveAllergyStatus(allergyViews.Length),
            history.NoKnownAllergies,
            history.NoKnownAllergiesRecordedAt,
            history.NoKnownAllergiesRecordedBy,
            allergyViews,
            entryViews,
            history.CreatedAt,
            history.CreatedBy,
            history.UpdatedAt,
            history.UpdatedBy,
            history.ConcurrencyStamp);
    }
}
