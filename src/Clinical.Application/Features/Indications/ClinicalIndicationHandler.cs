using Clinical.Application.Authorization;
using Clinical.Application.Common;
using Clinical.Domain.Indications;

namespace Clinical.Application.Features.Indications;

public sealed record ClinicalIndicationView(
    Guid Id,
    Guid EncounterId,
    Guid AuthorAccountId,
    IndicationCategory Category,
    string Description,
    DateTimeOffset CreatedAtUtc)
{
    internal static ClinicalIndicationView FromDomain(ClinicalIndication i) =>
        new(i.Id, i.EncounterId, i.AuthorAccountId, i.Category, i.Description, i.CreatedAtUtc);
}

public sealed class ClinicalIndicationHandler(
    IClinicalIndicationPersistence persistence,
    IClinicalAuditWriter auditWriter,
    TimeProvider timeProvider)
{
    public async Task<ClinicalIndicationView> CreateAsync(
        ClinicalAuthorizationContext auth,
        Guid encounterId,
        IndicationCategory category,
        string description,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(auth);
        ValidateGuid(encounterId, "CLINICAL_INVALID_ENCOUNTER_ID", "EncounterId");
        await EnsureSpecialistRoleAsync(auth, "CREATE_CLINICAL_INDICATION", encounterId, ct);

        var now = timeProvider.GetUtcNow();
        var indication = ClinicalIndication.Create(
            Guid.CreateVersion7(),
            encounterId,
            auth.AccountId,
            category,
            description,
            now);

        var scope = ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(auth);
        var audit = new ClinicalAuditEvent(
            Guid.CreateVersion7(),
            now,
            auth.AccountId,
            auth.Role.ToString(),
            "CREATE_CLINICAL_INDICATION",
            "ClinicalIndication",
            indication.Id,
            ClinicalAuditOutcome.Succeeded,
            null,
            auth.CorrelationId);

        var created = await ExecuteWithDeniedAuditAsync(
            auth,
            "CREATE_CLINICAL_INDICATION",
            "ClinicalEncounter",
            encounterId,
            () => persistence.CreateAsync(auth.TenantId, encounterId, auth.AccountId, scope, indication, audit, ct),
            ct);
        return ClinicalIndicationView.FromDomain(created);
    }

    public async Task<IReadOnlyList<ClinicalIndicationView>> ListByEncounterAsync(
        ClinicalAuthorizationContext auth,
        Guid encounterId,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(auth);
        ValidateGuid(encounterId, "CLINICAL_INVALID_ENCOUNTER_ID", "EncounterId");
        await EnsureSpecialistRoleAsync(auth, "LIST_CLINICAL_INDICATIONS", encounterId, ct);

        var scope = ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(auth);
        var items = await persistence.ListByEncounterAsync(auth.TenantId, encounterId, scope, ct);
        if (items is null)
        {
            await WriteDeniedAuditAsync(auth, "LIST_CLINICAL_INDICATIONS", encounterId, "CLINICAL_RESOURCE_NOT_FOUND", ct);
            throw ClinicalAuthorizationPolicy.ResourceNotAccessible();
        }

        await WriteSucceededAuditAsync(auth, "LIST_CLINICAL_INDICATIONS", encounterId, ct);
        return items.Select(ClinicalIndicationView.FromDomain).ToArray();
    }

    private async Task EnsureSpecialistRoleAsync(
        ClinicalAuthorizationContext auth,
        string operation,
        Guid encounterId,
        CancellationToken ct)
    {
        if (auth.Role == ClinicalOrgRole.Especialista)
        {
            return;
        }

        const string code = "CLINICAL_INDICATION_FORBIDDEN";
        await WriteDeniedAuditAsync(auth, operation, encounterId, code, ct);
        ClinicalAuthorizationPolicy.EnsureIsSpecialist(
            auth,
            code,
            "Only authorized specialists can manage clinical indications.");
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
                await auditWriter.WriteAsync(
                    auth.TenantId,
                    new ClinicalAuditEvent(
                        Guid.CreateVersion7(),
                        timeProvider.GetUtcNow(),
                        auth.AccountId,
                        auth.Role.ToString(),
                        operation,
                        resourceType,
                        resourceId,
                        ClinicalAuditOutcome.Denied,
                        ex.StableErrorCode ?? ex.ErrorCode.ToString().ToUpperInvariant(),
                        auth.CorrelationId),
                    ct);
            }
            catch
            {
                // Audit failure must never convert a denial into authorization.
            }

            throw;
        }
    }

    private Task WriteDeniedAuditAsync(ClinicalAuthorizationContext auth, string op, Guid encounterId, string code, CancellationToken ct) =>
        auditWriter.WriteAsync(
            auth.TenantId,
            new ClinicalAuditEvent(Guid.CreateVersion7(), timeProvider.GetUtcNow(), auth.AccountId, auth.Role.ToString(), op, "ClinicalEncounter", encounterId, ClinicalAuditOutcome.Denied, code, auth.CorrelationId),
            ct);

    private Task WriteSucceededAuditAsync(ClinicalAuthorizationContext auth, string op, Guid encounterId, CancellationToken ct) =>
        auditWriter.WriteAsync(
            auth.TenantId,
            new ClinicalAuditEvent(Guid.CreateVersion7(), timeProvider.GetUtcNow(), auth.AccountId, auth.Role.ToString(), op, "ClinicalEncounter", encounterId, ClinicalAuditOutcome.Succeeded, null, auth.CorrelationId),
            ct);

    private static void ValidateGuid(Guid value, string code, string label)
    {
        if (value == Guid.Empty)
        {
            throw new ClinicalApplicationException(ClinicalErrorCode.ValidationFailed, $"{label} cannot be empty.", code);
        }
    }
}
