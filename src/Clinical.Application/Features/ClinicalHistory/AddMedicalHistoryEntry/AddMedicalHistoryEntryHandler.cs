using Clinical.Application.Common;
using Clinical.Domain.ClinicalHistory;

namespace Clinical.Application.Features.ClinicalHistory.AddMedicalHistoryEntry;

public sealed record AddMedicalHistoryEntryCommand(
    Guid ClinicalRecordId,
    MedicalHistoryCategory Category,
    string Description,
    ClinicalInformationSource Source);

public sealed record AddMedicalHistoryEntryResult(
    Guid EntryId,
    Guid ClinicalRecordId,
    MedicalHistoryCategory Category,
    ClinicalInformationSource Source,
    DateTimeOffset RecordedAtUtc,
    Guid RecordedBy,
    Guid HistoryConcurrencyStamp);

public sealed class AddMedicalHistoryEntryHandler(
    IClinicalHistoryPersistence persistence,
    TimeProvider timeProvider)
{
    public async Task<AddMedicalHistoryEntryResult> HandleAsync(
        TenantExecutionContext context,
        AddMedicalHistoryEntryCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(command);

        if (command.ClinicalRecordId == Guid.Empty)
        {
            throw new ClinicalApplicationException(ClinicalErrorCode.ValidationFailed, "ClinicalRecordId cannot be empty.");
        }

        var nowUtc = timeProvider.GetUtcNow();
        var entryId = Guid.CreateVersion7();

        // Pre-validate domain invariants before opening database/key operations.
        _ = MedicalHistoryEntry.Create(
            entryId,
            command.ClinicalRecordId,
            command.Category,
            command.Description,
            command.Source,
            nowUtc,
            context.ActorAccountId);

        var (history, entry) = await persistence.AddMedicalHistoryEntryAsync(
            context,
            command.ClinicalRecordId,
            nowUtc,
            _ => MedicalHistoryEntry.Create(
                entryId,
                command.ClinicalRecordId,
                command.Category,
                command.Description,
                command.Source,
                nowUtc,
                context.ActorAccountId),
            cancellationToken);

        return new AddMedicalHistoryEntryResult(
            entry.Id,
            entry.ClinicalRecordId,
            entry.Category,
            entry.Source,
            entry.RecordedAt,
            entry.RecordedBy,
            history.ConcurrencyStamp);
    }
}
