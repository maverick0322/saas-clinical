using Clinical.Application.Authorization;
using Clinical.Application.Common;
using Clinical.Domain.Notes;

namespace Clinical.Application.Features.Notes;

public sealed record ClinicalNoteView(
    Guid Id,
    Guid EncounterId,
    Guid AuthorAccountId,
    string? Subjective,
    string? Objective,
    string? Assessment,
    string? Plan,
    ClinicalNoteStatus Status,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? UpdatedAtUtc,
    DateTimeOffset? ClosedAtUtc,
    Guid ConcurrencyStamp)
{
    internal static ClinicalNoteView FromDomain(ClinicalNote n) =>
        new(n.Id, n.EncounterId, n.AuthorAccountId, n.Subjective, n.Objective, n.Assessment, n.Plan, n.Status, n.CreatedAtUtc, n.UpdatedAtUtc, n.ClosedAtUtc, n.ConcurrencyStamp);
}

public sealed record ClinicalNoteAddendumView(
    Guid Id,
    Guid ClinicalNoteId,
    Guid AuthorAccountId,
    DateTimeOffset CreatedAtUtc,
    string Reason,
    string Content)
{
    internal static ClinicalNoteAddendumView FromDomain(ClinicalNoteAddendum a) =>
        new(a.Id, a.ClinicalNoteId, a.AuthorAccountId, a.CreatedAtUtc, a.Reason, a.Content);
}

public sealed record ClinicalNoteDetailsView(
    ClinicalNoteView Note,
    IReadOnlyList<ClinicalNoteAddendumView> Addenda);

public sealed record OpenClinicalNotesPageView(
    IReadOnlyList<ClinicalNoteView> Items,
    int TotalCount,
    int Page,
    int PageSize);

public sealed class ClinicalNoteHandler(
    IClinicalNotePersistence persistence,
    IClinicalAuditWriter auditWriter,
    TimeProvider timeProvider)
{
    public async Task<ClinicalNoteView> CreateDraftAsync(
        ClinicalAuthorizationContext auth,
        Guid encounterId,
        string? subjective,
        string? objective,
        string? assessment,
        string? plan,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(auth);
        ValidateGuid(encounterId, "CLINICAL_INVALID_ENCOUNTER_ID", "EncounterId");
        await EnsureSpecialistRoleAsync(auth, "CREATE_CLINICAL_NOTE", "ClinicalEncounter", encounterId, ct);

        var now = timeProvider.GetUtcNow();
        var note = ClinicalNote.CreateDraft(
            Guid.CreateVersion7(),
            encounterId,
            auth.AccountId,
            subjective,
            objective,
            assessment,
            plan,
            now,
            Guid.CreateVersion7());

        var scope = ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(auth);
        var audit = new ClinicalAuditEvent(
            Guid.CreateVersion7(),
            now,
            auth.AccountId,
            auth.Role.ToString(),
            "CREATE_CLINICAL_NOTE",
            "ClinicalNote",
            note.Id,
            ClinicalAuditOutcome.Succeeded,
            null,
            auth.CorrelationId);

        var created = await ExecuteWithDeniedAuditAsync(
            auth,
            "CREATE_CLINICAL_NOTE",
            "ClinicalEncounter",
            encounterId,
            () => persistence.CreateDraftAsync(auth.TenantId, encounterId, auth.AccountId, scope, note, audit, ct),
            ct);
        return ClinicalNoteView.FromDomain(created);
    }

    public async Task<IReadOnlyList<ClinicalNoteView>> ListByEncounterAsync(
        ClinicalAuthorizationContext auth,
        Guid encounterId,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(auth);
        ValidateGuid(encounterId, "CLINICAL_INVALID_ENCOUNTER_ID", "EncounterId");
        await EnsureSpecialistRoleAsync(auth, "LIST_CLINICAL_NOTES", "ClinicalEncounter", encounterId, ct);

        var scope = ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(auth);
        var notes = await persistence.ListByEncounterAsync(auth.TenantId, encounterId, auth.AccountId, scope, ct);
        if (notes is null)
        {
            await WriteDeniedAuditAsync(auth, "LIST_CLINICAL_NOTES", "ClinicalEncounter", encounterId, "CLINICAL_RESOURCE_NOT_FOUND", ct);
            throw ClinicalAuthorizationPolicy.ResourceNotAccessible();
        }

        await WriteSucceededAuditAsync(auth, "LIST_CLINICAL_NOTES", "ClinicalEncounter", encounterId, ct);
        return notes.Select(ClinicalNoteView.FromDomain).ToArray();
    }

    public async Task<OpenClinicalNotesPageView> ListOpenDraftsAsync(
        ClinicalAuthorizationContext auth,
        int page,
        int pageSize,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(auth);
        await EnsureSpecialistRoleAsync(auth, "LIST_OPEN_CLINICAL_NOTES", "ClinicalNote", null, ct);

        var normalizedPage = page < 1 ? 1 : page;
        var normalizedSize = Math.Clamp(pageSize, 1, 50);
        var scope = ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(auth);

        var result = await persistence.ListOpenDraftsAsync(auth.TenantId, auth.AccountId, scope, normalizedPage, normalizedSize, ct);
        await WriteSucceededAuditAsync(auth, "LIST_OPEN_CLINICAL_NOTES", "ClinicalNote", null, ct);

        return new OpenClinicalNotesPageView(
            result.Items.Select(ClinicalNoteView.FromDomain).ToArray(),
            result.TotalCount,
            result.Page,
            result.PageSize);
    }

    public async Task<ClinicalNoteDetailsView> GetByIdAsync(
        ClinicalAuthorizationContext auth,
        Guid noteId,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(auth);
        ValidateGuid(noteId, "CLINICAL_INVALID_NOTE_ID", "NoteId");
        await EnsureSpecialistRoleAsync(auth, "GET_CLINICAL_NOTE", "ClinicalNote", noteId, ct);

        var scope = ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(auth);
        var details = await persistence.GetByIdAsync(auth.TenantId, noteId, auth.AccountId, scope, ct);
        if (details is null)
        {
            await WriteDeniedAuditAsync(auth, "GET_CLINICAL_NOTE", "ClinicalNote", noteId, "CLINICAL_RESOURCE_NOT_FOUND", ct);
            throw ClinicalAuthorizationPolicy.ResourceNotAccessible();
        }

        await WriteSucceededAuditAsync(auth, "GET_CLINICAL_NOTE", "ClinicalNote", noteId, ct);
        return new ClinicalNoteDetailsView(
            ClinicalNoteView.FromDomain(details.Note),
            details.Addenda.Select(ClinicalNoteAddendumView.FromDomain).ToArray());
    }

    public async Task<ClinicalNoteView> UpdateDraftAsync(
        ClinicalAuthorizationContext auth,
        Guid noteId,
        Guid expectedConcurrencyStamp,
        string? subjective,
        string? objective,
        string? assessment,
        string? plan,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(auth);
        ValidateGuid(noteId, "CLINICAL_INVALID_NOTE_ID", "NoteId");
        ValidateGuid(expectedConcurrencyStamp, "CLINICAL_INVALID_CONCURRENCY_STAMP", "ExpectedConcurrencyStamp");
        await EnsureSpecialistRoleAsync(auth, "UPDATE_CLINICAL_NOTE", "ClinicalNote", noteId, ct);

        var now = timeProvider.GetUtcNow();
        var scope = ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(auth);
        var audit = new ClinicalAuditEvent(
            Guid.CreateVersion7(),
            now,
            auth.AccountId,
            auth.Role.ToString(),
            "UPDATE_CLINICAL_NOTE",
            "ClinicalNote",
            noteId,
            ClinicalAuditOutcome.Succeeded,
            null,
            auth.CorrelationId);

        var updated = await ExecuteWithDeniedAuditAsync(
            auth,
            "UPDATE_CLINICAL_NOTE",
            "ClinicalNote",
            noteId,
            () => persistence.UpdateDraftAsync(
                auth.TenantId,
                noteId,
                expectedConcurrencyStamp,
                auth.AccountId,
                scope,
                subjective,
                objective,
                assessment,
                plan,
                now,
                audit,
                ct),
            ct);

        return ClinicalNoteView.FromDomain(updated);
    }

    public async Task<ClinicalNoteView> CloseAsync(
        ClinicalAuthorizationContext auth,
        Guid noteId,
        Guid expectedConcurrencyStamp,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(auth);
        ValidateGuid(noteId, "CLINICAL_INVALID_NOTE_ID", "NoteId");
        ValidateGuid(expectedConcurrencyStamp, "CLINICAL_INVALID_CONCURRENCY_STAMP", "ExpectedConcurrencyStamp");
        await EnsureSpecialistRoleAsync(auth, "CLOSE_CLINICAL_NOTE", "ClinicalNote", noteId, ct);

        var now = timeProvider.GetUtcNow();
        var scope = ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(auth);
        var audit = new ClinicalAuditEvent(
            Guid.CreateVersion7(),
            now,
            auth.AccountId,
            auth.Role.ToString(),
            "CLOSE_CLINICAL_NOTE",
            "ClinicalNote",
            noteId,
            ClinicalAuditOutcome.Succeeded,
            null,
            auth.CorrelationId);

        var closed = await ExecuteWithDeniedAuditAsync(
            auth,
            "CLOSE_CLINICAL_NOTE",
            "ClinicalNote",
            noteId,
            () => persistence.CloseAsync(
                auth.TenantId,
                noteId,
                expectedConcurrencyStamp,
                auth.AccountId,
                scope,
                now,
                audit,
                ct),
            ct);

        return ClinicalNoteView.FromDomain(closed);
    }

    public async Task<ClinicalNoteAddendumView> AddAddendumAsync(
        ClinicalAuthorizationContext auth,
        Guid noteId,
        string reason,
        string content,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(auth);
        ValidateGuid(noteId, "CLINICAL_INVALID_NOTE_ID", "NoteId");
        await EnsureSpecialistRoleAsync(auth, "ADD_CLINICAL_NOTE_ADDENDUM", "ClinicalNote", noteId, ct);

        var now = timeProvider.GetUtcNow();
        var scope = ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(auth);
        var addendum = await ExecuteWithDeniedAuditAsync(
            auth,
            "ADD_CLINICAL_NOTE_ADDENDUM",
            "ClinicalNote",
            noteId,
            () => persistence.AddAddendumAsync(
                auth.TenantId,
                noteId,
                auth.AccountId,
                scope,
                now,
                reason,
                content,
                a => new ClinicalAuditEvent(
                    Guid.CreateVersion7(),
                    now,
                    auth.AccountId,
                    auth.Role.ToString(),
                    "ADD_CLINICAL_NOTE_ADDENDUM",
                    "ClinicalNoteAddendum",
                    a.Id,
                    ClinicalAuditOutcome.Succeeded,
                    null,
                    auth.CorrelationId),
                ct),
            ct);

        return ClinicalNoteAddendumView.FromDomain(addendum);
    }

    private async Task<T> ExecuteWithDeniedAuditAsync<T>(
        ClinicalAuthorizationContext auth,
        string operation,
        string resourceType,
        Guid resourceId,
        Func<Task<T>> action,
        CancellationToken ct)
    {
        try
        {
            return await action();
        }
        catch (ClinicalApplicationException ex) when (ex.ErrorCode is ClinicalErrorCode.NotFound or ClinicalErrorCode.PermissionDenied)
        {
            try
            {
                await WriteDeniedAuditAsync(
                    auth,
                    operation,
                    resourceType,
                    resourceId,
                    ex.StableErrorCode ?? ex.ErrorCode.ToString().ToUpperInvariant(),
                    ct);
            }
            catch
            {
                // Audit failure must never convert a denial into authorization.
            }

            throw;
        }
    }

    private async Task EnsureSpecialistRoleAsync(
        ClinicalAuthorizationContext auth,
        string operation,
        string resourceType,
        Guid? resourceId,
        CancellationToken ct)
    {
        if (auth.Role == ClinicalOrgRole.Especialista)
        {
            return;
        }

        const string code = "CLINICAL_NOTE_FORBIDDEN";
        await WriteDeniedAuditAsync(auth, operation, resourceType, resourceId, code, ct);
        ClinicalAuthorizationPolicy.EnsureIsSpecialist(auth, code, "Only authorized specialists can access or author clinical notes.");
    }

    private Task WriteDeniedAuditAsync(ClinicalAuthorizationContext auth, string op, string resType, Guid? resId, string code, CancellationToken ct) =>
        auditWriter.WriteAsync(
            auth.TenantId,
            new ClinicalAuditEvent(Guid.CreateVersion7(), timeProvider.GetUtcNow(), auth.AccountId, auth.Role.ToString(), op, resType, resId, ClinicalAuditOutcome.Denied, code, auth.CorrelationId),
            ct);

    private Task WriteSucceededAuditAsync(ClinicalAuthorizationContext auth, string op, string resType, Guid? resId, CancellationToken ct) =>
        auditWriter.WriteAsync(
            auth.TenantId,
            new ClinicalAuditEvent(Guid.CreateVersion7(), timeProvider.GetUtcNow(), auth.AccountId, auth.Role.ToString(), op, resType, resId, ClinicalAuditOutcome.Succeeded, null, auth.CorrelationId),
            ct);

    private static void ValidateGuid(Guid value, string code, string label)
    {
        if (value == Guid.Empty)
        {
            throw new ClinicalApplicationException(ClinicalErrorCode.ValidationFailed, $"{label} cannot be empty.", code);
        }
    }
}
