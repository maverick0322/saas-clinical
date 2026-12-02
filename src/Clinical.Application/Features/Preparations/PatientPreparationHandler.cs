using Clinical.Application.Authorization;
using Clinical.Application.Common;
using Clinical.Domain.Preparations;

namespace Clinical.Application.Features.Preparations;

public sealed record PreparationMeasurementsDto(
    decimal? WeightKg,
    decimal? HeightCm,
    decimal? TemperatureCelsius,
    int? SystolicBloodPressureMmHg,
    int? DiastolicBloodPressureMmHg,
    int? HeartRateBpm,
    int? RespiratoryRateRpm,
    decimal? OxygenSaturationPercent,
    decimal? CapillaryGlucoseMgDl,
    decimal? Bmi)
{
    internal static PreparationMeasurementsDto FromDomain(PreparationMeasurements m) =>
        new(
            m.WeightKg,
            m.HeightCm,
            m.TemperatureCelsius,
            m.SystolicBloodPressureMmHg,
            m.DiastolicBloodPressureMmHg,
            m.HeartRateBpm,
            m.RespiratoryRateRpm,
            m.OxygenSaturationPercent,
            m.CapillaryGlucoseMgDl,
            m.Bmi);

    internal PreparationMeasurements ToDomain() =>
        new(
            WeightKg,
            HeightCm,
            TemperatureCelsius,
            SystolicBloodPressureMmHg,
            DiastolicBloodPressureMmHg,
            HeartRateBpm,
            RespiratoryRateRpm,
            OxygenSaturationPercent,
            CapillaryGlucoseMgDl);
}

public sealed record PatientPreparationView(
    Guid Id,
    Guid ClinicalRecordId,
    Guid? EncounterId,
    PreparationStatus Status,
    string? PreliminaryNotes,
    PreparationMeasurementsDto Measurements,
    DateTimeOffset CreatedAtUtc,
    Guid CreatedByAccountId,
    DateTimeOffset? UpdatedAtUtc,
    Guid? UpdatedByAccountId,
    DateTimeOffset? ReviewedAtUtc,
    Guid? ReviewedByAccountId,
    Guid ConcurrencyStamp)
{
    internal static PatientPreparationView FromDomain(PatientPreparation p) =>
        new(
            p.Id,
            p.ClinicalRecordId,
            p.EncounterId,
            p.Status,
            p.PreliminaryNotes,
            PreparationMeasurementsDto.FromDomain(p.Measurements),
            p.CreatedAtUtc,
            p.CreatedByAccountId,
            p.UpdatedAtUtc,
            p.UpdatedByAccountId,
            p.ReviewedAtUtc,
            p.ReviewedByAccountId,
            p.ConcurrencyStamp);
}

public sealed record PatientPreparationAddendumView(
    Guid Id,
    Guid PatientPreparationId,
    Guid AuthorAccountId,
    DateTimeOffset CreatedAtUtc,
    string Reason,
    string Content)
{
    internal static PatientPreparationAddendumView FromDomain(PatientPreparationAddendum a) =>
        new(a.Id, a.PatientPreparationId, a.AuthorAccountId, a.CreatedAtUtc, a.Reason, a.Content);
}

public sealed record PatientPreparationDetailsView(
    PatientPreparationView Preparation,
    IReadOnlyList<PatientPreparationAddendumView> Addenda);

public sealed record PatientPreparationPageView(
    IReadOnlyList<PatientPreparationView> Items,
    int TotalCount,
    int Page,
    int PageSize);

public sealed class PatientPreparationHandler(
    IPatientPreparationPersistence persistence,
    IClinicalAuditWriter auditWriter,
    TimeProvider timeProvider)
{
    public async Task<PatientPreparationView> CreateAsync(
        ClinicalAuthorizationContext auth,
        Guid clinicalRecordId,
        string? preliminaryNotes,
        PreparationMeasurements? measurements,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(auth);
        ValidateGuid(clinicalRecordId, "CLINICAL_INVALID_RECORD_ID", "ClinicalRecordId");
        await EnsureClinicalAccessRoleAsync(auth, "CREATE_PREPARATION", "ClinicalRecord", clinicalRecordId, ct);

        var now = timeProvider.GetUtcNow();
        var prep = PatientPreparation.Create(
            Guid.CreateVersion7(),
            clinicalRecordId,
            preliminaryNotes,
            measurements,
            now,
            auth.AccountId,
            Guid.CreateVersion7());

        var scope = ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(auth);
        var audit = new ClinicalAuditEvent(
            Guid.CreateVersion7(),
            now,
            auth.AccountId,
            auth.Role.ToString(),
            "CREATE_PREPARATION",
            "PatientPreparation",
            prep.Id,
            ClinicalAuditOutcome.Succeeded,
            null,
            auth.CorrelationId);

        var created = await ExecuteWithDeniedAuditAsync(
            auth,
            "CREATE_PREPARATION",
            "ClinicalRecord",
            clinicalRecordId,
            () => persistence.CreateAsync(auth.TenantId, clinicalRecordId, scope, prep, audit, ct),
            ct);
        return PatientPreparationView.FromDomain(created);
    }

    public async Task<PatientPreparationPageView> ListByRecordAsync(
        ClinicalAuthorizationContext auth,
        Guid clinicalRecordId,
        int page,
        int pageSize,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(auth);
        ValidateGuid(clinicalRecordId, "CLINICAL_INVALID_RECORD_ID", "ClinicalRecordId");
        await EnsureClinicalAccessRoleAsync(auth, "LIST_PREPARATIONS", "ClinicalRecord", clinicalRecordId, ct);

        var normalizedPage = page < 1 ? 1 : page;
        var normalizedSize = Math.Clamp(pageSize, 1, 50);
        var scope = ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(auth);

        var result = await persistence.ListByRecordAsync(auth.TenantId, clinicalRecordId, scope, normalizedPage, normalizedSize, ct);
        if (result is null)
        {
            await WriteDeniedAuditAsync(auth, "LIST_PREPARATIONS", "ClinicalRecord", clinicalRecordId, "CLINICAL_RESOURCE_NOT_FOUND", ct);
            throw ClinicalAuthorizationPolicy.ResourceNotAccessible();
        }

        await WriteSucceededAuditAsync(auth, "LIST_PREPARATIONS", "ClinicalRecord", clinicalRecordId, ct);
        return new PatientPreparationPageView(
            result.Items.Select(PatientPreparationView.FromDomain).ToArray(),
            result.TotalCount,
            result.Page,
            result.PageSize);
    }

    public async Task<PatientPreparationDetailsView> GetByIdAsync(
        ClinicalAuthorizationContext auth,
        Guid preparationId,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(auth);
        ValidateGuid(preparationId, "CLINICAL_INVALID_PREPARATION_ID", "PreparationId");
        await EnsureClinicalAccessRoleAsync(auth, "GET_PREPARATION", "PatientPreparation", preparationId, ct);

        var scope = ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(auth);
        var details = await persistence.GetByIdAsync(auth.TenantId, preparationId, scope, ct);
        if (details is null)
        {
            await WriteDeniedAuditAsync(auth, "GET_PREPARATION", "PatientPreparation", preparationId, "CLINICAL_RESOURCE_NOT_FOUND", ct);
            throw ClinicalAuthorizationPolicy.ResourceNotAccessible();
        }

        await WriteSucceededAuditAsync(auth, "GET_PREPARATION", "PatientPreparation", preparationId, ct);
        return new PatientPreparationDetailsView(
            PatientPreparationView.FromDomain(details.Preparation),
            details.Addenda.Select(PatientPreparationAddendumView.FromDomain).ToArray());
    }

    public async Task<PatientPreparationView> UpdatePendingAsync(
        ClinicalAuthorizationContext auth,
        Guid preparationId,
        Guid expectedConcurrencyStamp,
        string? preliminaryNotes,
        PreparationMeasurements? measurements,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(auth);
        ValidateGuid(preparationId, "CLINICAL_INVALID_PREPARATION_ID", "PreparationId");
        ValidateGuid(expectedConcurrencyStamp, "CLINICAL_INVALID_CONCURRENCY_STAMP", "ExpectedConcurrencyStamp");
        await EnsureClinicalAccessRoleAsync(auth, "UPDATE_PREPARATION", "PatientPreparation", preparationId, ct);

        var now = timeProvider.GetUtcNow();
        var scope = ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(auth);
        var audit = new ClinicalAuditEvent(
            Guid.CreateVersion7(),
            now,
            auth.AccountId,
            auth.Role.ToString(),
            "UPDATE_PREPARATION",
            "PatientPreparation",
            preparationId,
            ClinicalAuditOutcome.Succeeded,
            null,
            auth.CorrelationId);

        var updated = await ExecuteWithDeniedAuditAsync(
            auth,
            "UPDATE_PREPARATION",
            "PatientPreparation",
            preparationId,
            () => persistence.UpdatePendingAsync(
                auth.TenantId,
                preparationId,
                expectedConcurrencyStamp,
                scope,
                preliminaryNotes,
                measurements,
                now,
                auth.AccountId,
                audit,
                ct),
            ct);

        return PatientPreparationView.FromDomain(updated);
    }

    public async Task<PatientPreparationView> ReviewAsync(
        ClinicalAuthorizationContext auth,
        Guid preparationId,
        Guid encounterId,
        Guid expectedConcurrencyStamp,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(auth);
        ValidateGuid(preparationId, "CLINICAL_INVALID_PREPARATION_ID", "PreparationId");
        ValidateGuid(encounterId, "CLINICAL_INVALID_ENCOUNTER_ID", "EncounterId");
        ValidateGuid(expectedConcurrencyStamp, "CLINICAL_INVALID_CONCURRENCY_STAMP", "ExpectedConcurrencyStamp");

        if (auth.Role != ClinicalOrgRole.Especialista)
        {
            const string code = "CLINICAL_PREPARATION_REVIEW_FORBIDDEN";
            await WriteDeniedAuditAsync(auth, "REVIEW_PREPARATION", "PatientPreparation", preparationId, code, ct);
            ClinicalAuthorizationPolicy.EnsureIsSpecialist(auth, code, "Only authorized specialists can review patient preparations.");
        }

        var now = timeProvider.GetUtcNow();
        var scope = ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(auth);
        var audit = new ClinicalAuditEvent(
            Guid.CreateVersion7(),
            now,
            auth.AccountId,
            auth.Role.ToString(),
            "REVIEW_PREPARATION",
            "PatientPreparation",
            preparationId,
            ClinicalAuditOutcome.Succeeded,
            null,
            auth.CorrelationId);

        var reviewed = await ExecuteWithDeniedAuditAsync(
            auth,
            "REVIEW_PREPARATION",
            "PatientPreparation",
            preparationId,
            () => persistence.ReviewAndLinkToEncounterAsync(
                auth.TenantId,
                preparationId,
                encounterId,
                expectedConcurrencyStamp,
                auth.AccountId,
                scope,
                now,
                audit,
                ct),
            ct);

        return PatientPreparationView.FromDomain(reviewed);
    }

    public async Task<PatientPreparationAddendumView> AddAddendumAsync(
        ClinicalAuthorizationContext auth,
        Guid preparationId,
        string reason,
        string content,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(auth);
        ValidateGuid(preparationId, "CLINICAL_INVALID_PREPARATION_ID", "PreparationId");

        if (auth.Role != ClinicalOrgRole.Especialista)
        {
            const string code = "CLINICAL_PREPARATION_ADDENDUM_FORBIDDEN";
            await WriteDeniedAuditAsync(auth, "ADD_PREPARATION_ADDENDUM", "PatientPreparation", preparationId, code, ct);
            ClinicalAuthorizationPolicy.EnsureIsSpecialist(auth, code, "Only authorized specialists can add addenda to reviewed preparations.");
        }

        var now = timeProvider.GetUtcNow();
        var scope = ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(auth);
        var addendum = await ExecuteWithDeniedAuditAsync(
            auth,
            "ADD_PREPARATION_ADDENDUM",
            "PatientPreparation",
            preparationId,
            () => persistence.AddAddendumAsync(
                auth.TenantId,
                preparationId,
                scope,
                now,
                auth.AccountId,
                reason,
                content,
                a => new ClinicalAuditEvent(
                    Guid.CreateVersion7(),
                    now,
                    auth.AccountId,
                    auth.Role.ToString(),
                    "ADD_PREPARATION_ADDENDUM",
                    "PatientPreparationAddendum",
                    a.Id,
                    ClinicalAuditOutcome.Succeeded,
                    null,
                    auth.CorrelationId),
                ct),
            ct);

        return PatientPreparationAddendumView.FromDomain(addendum);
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

    private async Task EnsureClinicalAccessRoleAsync(
        ClinicalAuthorizationContext auth,
        string operation,
        string resourceType,
        Guid resourceId,
        CancellationToken ct)
    {
        if (auth.Role is ClinicalOrgRole.Especialista or ClinicalOrgRole.Auxiliar)
        {
            return;
        }

        const string code = "CLINICAL_PREPARATION_ACCESS_FORBIDDEN";
        await WriteDeniedAuditAsync(auth, operation, resourceType, resourceId, code, ct);
        ClinicalAuthorizationPolicy.EnsureCanAccessClinicalContent(auth, code, "Current role cannot access patient preparations.");
    }

    private Task WriteDeniedAuditAsync(ClinicalAuthorizationContext auth, string op, string resType, Guid resId, string code, CancellationToken ct) =>
        auditWriter.WriteAsync(
            auth.TenantId,
            new ClinicalAuditEvent(Guid.CreateVersion7(), timeProvider.GetUtcNow(), auth.AccountId, auth.Role.ToString(), op, resType, resId, ClinicalAuditOutcome.Denied, code, auth.CorrelationId),
            ct);

    private Task WriteSucceededAuditAsync(ClinicalAuthorizationContext auth, string op, string resType, Guid resId, CancellationToken ct) =>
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
