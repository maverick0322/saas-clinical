using Clinical.Application.Common;
using Clinical.Domain.ClinicalHistory;

namespace Clinical.Application.Features.ClinicalHistory.AddAllergy;

public sealed record AddAllergyCommand(
    Guid ClinicalRecordId,
    string Allergen,
    string? Reaction,
    AllergySeverity? Severity,
    ClinicalInformationSource Source,
    Guid? ExpectedHistoryConcurrencyStamp = null);

public sealed record AddAllergyResult(
    Guid AllergyId,
    Guid ClinicalRecordId,
    AllergyStatus AllergyStatus,
    DateTimeOffset RecordedAtUtc,
    Guid RecordedBy,
    Guid HistoryConcurrencyStamp);

public sealed class AddAllergyHandler(
    IClinicalHistoryPersistence persistence,
    TimeProvider timeProvider)
{
    public async Task<AddAllergyResult> HandleAsync(
        TenantExecutionContext context,
        AddAllergyCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(command);

        if (command.ClinicalRecordId == Guid.Empty)
        {
            throw new ClinicalApplicationException(ClinicalErrorCode.ValidationFailed, "ClinicalRecordId cannot be empty.");
        }

        var nowUtc = timeProvider.GetUtcNow();
        var allergyId = Guid.CreateVersion7();
        var newHistoryStamp = Guid.CreateVersion7();

        // Pre-validate domain invariants before opening database/key operations.
        _ = Allergy.Create(
            allergyId,
            command.ClinicalRecordId,
            command.Allergen,
            command.Reaction,
            command.Severity,
            command.Source,
            nowUtc,
            context.ActorAccountId);

        var (history, allergy, allergyCount) = await persistence.AddAllergyAsync(
            context,
            command.ClinicalRecordId,
            command.ExpectedHistoryConcurrencyStamp,
            nowUtc,
            clinicalHistory =>
            {
                var created = Allergy.Create(
                    allergyId,
                    command.ClinicalRecordId,
                    command.Allergen,
                    command.Reaction,
                    command.Severity,
                    command.Source,
                    nowUtc,
                    context.ActorAccountId);

                clinicalHistory.TouchForNewAllergy(nowUtc, context.ActorAccountId, newHistoryStamp);
                return created;
            },
            cancellationToken);

        return new AddAllergyResult(
            allergy.Id,
            allergy.ClinicalRecordId,
            history.ResolveAllergyStatus(allergyCount),
            allergy.RecordedAt,
            allergy.RecordedBy,
            history.ConcurrencyStamp);
    }
}
