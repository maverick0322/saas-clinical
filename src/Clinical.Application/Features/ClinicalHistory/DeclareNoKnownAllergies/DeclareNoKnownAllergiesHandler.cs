using Clinical.Application.Common;
using Clinical.Domain.ClinicalHistory;

namespace Clinical.Application.Features.ClinicalHistory.DeclareNoKnownAllergies;

public sealed record DeclareNoKnownAllergiesCommand(
    Guid ClinicalRecordId,
    Guid? ExpectedConcurrencyStamp = null);

public sealed record DeclareNoKnownAllergiesResult(
    Guid ClinicalRecordId,
    AllergyStatus AllergyStatus,
    DateTimeOffset DeclaredAtUtc,
    Guid DeclaredBy,
    Guid ConcurrencyStamp);

public sealed class DeclareNoKnownAllergiesHandler(
    IClinicalHistoryPersistence persistence,
    TimeProvider timeProvider)
{
    public async Task<DeclareNoKnownAllergiesResult> HandleAsync(
        TenantExecutionContext context,
        DeclareNoKnownAllergiesCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(command);

        if (command.ClinicalRecordId == Guid.Empty)
        {
            throw new ClinicalApplicationException(ClinicalErrorCode.ValidationFailed, "ClinicalRecordId cannot be empty.");
        }

        var nowUtc = timeProvider.GetUtcNow();
        var newStamp = Guid.CreateVersion7();

        var history = await persistence.DeclareNoKnownAllergiesAsync(
            context,
            command.ClinicalRecordId,
            command.ExpectedConcurrencyStamp,
            nowUtc,
            (entity, existingAllergyCount) =>
                entity.DeclareNoKnownAllergies(existingAllergyCount, nowUtc, context.ActorAccountId, newStamp),
            cancellationToken);

        return new DeclareNoKnownAllergiesResult(
            history.ClinicalRecordId,
            AllergyStatus.NoKnownAllergies,
            history.NoKnownAllergiesRecordedAt!.Value,
            history.NoKnownAllergiesRecordedBy!.Value,
            history.ConcurrencyStamp);
    }
}
