using Clinical.Application.Common;
using Clinical.Domain.ClinicalHistory;

namespace Clinical.Application.Features.ClinicalHistory.RecordBloodType;

public sealed record RecordBloodTypeCommand(
    Guid ClinicalRecordId,
    BloodType? BloodType,
    Guid? ExpectedConcurrencyStamp = null);

public sealed record RecordBloodTypeResult(
    Guid ClinicalRecordId,
    BloodType? BloodType,
    DateTimeOffset RecordedAtUtc,
    Guid RecordedBy,
    Guid ConcurrencyStamp);

public sealed class RecordBloodTypeHandler(
    IClinicalHistoryPersistence persistence,
    TimeProvider timeProvider)
{
    public async Task<RecordBloodTypeResult> HandleAsync(
        TenantExecutionContext context,
        RecordBloodTypeCommand command,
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

        var history = await persistence.RecordBloodTypeAsync(
            context,
            command.ClinicalRecordId,
            command.ExpectedConcurrencyStamp,
            nowUtc,
            entity => entity.RecordBloodType(command.BloodType, nowUtc, context.ActorAccountId, newStamp),
            cancellationToken);

        return new RecordBloodTypeResult(
            history.ClinicalRecordId,
            history.BloodType,
            history.BloodTypeRecordedAt!.Value,
            history.BloodTypeRecordedBy!.Value,
            history.ConcurrencyStamp);
    }
}
