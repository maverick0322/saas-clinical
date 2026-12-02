using Clinical.Application.Authorization;
using Clinical.Domain.Notes;

namespace Clinical.Application.Common;

public sealed record ClinicalNoteDetails(
    ClinicalNote Note,
    IReadOnlyList<ClinicalNoteAddendum> Addenda);

public sealed record OpenClinicalNotesPage(
    IReadOnlyList<ClinicalNote> Items,
    int TotalCount,
    int Page,
    int PageSize);

public interface IClinicalNotePersistence
{
    Task<ClinicalNote> CreateDraftAsync(
        Guid tenantId,
        Guid encounterId,
        Guid authorAccountId,
        ClinicalPatientAccessScope accessScope,
        ClinicalNote note,
        ClinicalAuditEvent auditEvent,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<ClinicalNote>?> ListByEncounterAsync(
        Guid tenantId,
        Guid encounterId,
        Guid actorAccountId,
        ClinicalPatientAccessScope accessScope,
        CancellationToken cancellationToken);

    Task<OpenClinicalNotesPage> ListOpenDraftsAsync(
        Guid tenantId,
        Guid authorAccountId,
        ClinicalPatientAccessScope accessScope,
        int page,
        int pageSize,
        CancellationToken cancellationToken);

    Task<ClinicalNoteDetails?> GetByIdAsync(
        Guid tenantId,
        Guid noteId,
        Guid actorAccountId,
        ClinicalPatientAccessScope accessScope,
        CancellationToken cancellationToken);

    Task<ClinicalNote> UpdateDraftAsync(
        Guid tenantId,
        Guid noteId,
        Guid expectedConcurrencyStamp,
        Guid actorAccountId,
        ClinicalPatientAccessScope accessScope,
        string? subjective,
        string? objective,
        string? assessment,
        string? plan,
        DateTimeOffset utcNow,
        ClinicalAuditEvent auditEvent,
        CancellationToken cancellationToken);

    Task<ClinicalNote> CloseAsync(
        Guid tenantId,
        Guid noteId,
        Guid expectedConcurrencyStamp,
        Guid actorAccountId,
        ClinicalPatientAccessScope accessScope,
        DateTimeOffset utcNow,
        ClinicalAuditEvent auditEvent,
        CancellationToken cancellationToken);

    Task<ClinicalNoteAddendum> AddAddendumAsync(
        Guid tenantId,
        Guid noteId,
        Guid authorAccountId,
        ClinicalPatientAccessScope accessScope,
        DateTimeOffset utcNow,
        string reason,
        string content,
        Func<ClinicalNoteAddendum, ClinicalAuditEvent> auditFactory,
        CancellationToken cancellationToken);
}
