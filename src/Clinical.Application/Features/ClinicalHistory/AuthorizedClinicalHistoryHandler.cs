using Clinical.Application.Authorization;
using Clinical.Application.Common;
using Clinical.Domain.ClinicalHistory;

namespace Clinical.Application.Features.ClinicalHistory;

public sealed record AllergyDto(
    Guid Id,
    string Allergen,
    string? Reaction,
    AllergySeverity? Severity,
    ClinicalInformationSource Source,
    DateTimeOffset RecordedAtUtc,
    Guid RecordedBy,
    bool IsCurrent,
    Guid? SupersedesId,
    Guid? SupersededById,
    DateTimeOffset? SupersededAtUtc,
    string? CorrectionReason);

public sealed record MedicalHistoryEntryDto(
    Guid Id,
    MedicalHistoryCategory Category,
    string Description,
    ClinicalInformationSource Source,
    DateTimeOffset RecordedAtUtc,
    Guid RecordedBy,
    bool IsCurrent,
    Guid? SupersedesId,
    Guid? SupersededById,
    DateTimeOffset? SupersededAtUtc,
    string? CorrectionReason);

public sealed record BloodTypeChangeDto(
    Guid Id,
    BloodType? PreviousBloodType,
    BloodType? NewBloodType,
    ClinicalInformationSource? PreviousSource,
    ClinicalInformationSource Source,
    string? Reason,
    DateTimeOffset ChangedAtUtc,
    Guid ChangedByAccountId);

public sealed record ClinicalHistorySpecialistView(
    Guid ClinicalRecordId,
    BloodType? BloodType,
    ClinicalInformationSource? BloodTypeSource,
    DateTimeOffset? BloodTypeRecordedAtUtc,
    Guid? BloodTypeRecordedBy,
    AllergyStatus AllergyStatus,
    bool? NoKnownAllergies,
    DateTimeOffset? NoKnownAllergiesRecordedAtUtc,
    Guid? NoKnownAllergiesRecordedBy,
    Guid? ConcurrencyStamp,
    IReadOnlyList<AllergyDto> Allergies,
    IReadOnlyList<MedicalHistoryEntryDto> MedicalHistoryEntries,
    IReadOnlyList<BloodTypeChangeDto> BloodTypeChanges);

public sealed record ClinicalHistoryAuxiliarView(
    Guid ClinicalRecordId,
    BloodType? BloodType,
    ClinicalInformationSource? BloodTypeSource,
    AllergyStatus AllergyStatus,
    bool? NoKnownAllergies,
    Guid? ConcurrencyStamp,
    IReadOnlyList<AllergyDto> DeclaredAllergies,
    IReadOnlyList<MedicalHistoryEntryDto> DeclaredMedicalHistoryEntries,
    IReadOnlyList<BloodTypeChangeDto> BloodTypeChanges);

public sealed record ClinicalHistoryResponse(
    string ProjectionRole,
    ClinicalHistorySpecialistView? SpecialistView,
    ClinicalHistoryAuxiliarView? AuxiliarView);

public sealed record ClinicalHistoryHeaderMutationResponse(
    string ProjectionRole,
    Guid ClinicalRecordId,
    BloodType? BloodType,
    ClinicalInformationSource? BloodTypeSource,
    AllergyStatus AllergyStatus,
    bool? NoKnownAllergies,
    Guid? ConcurrencyStamp,
    DateTimeOffset? BloodTypeRecordedAtUtc,
    Guid? BloodTypeRecordedBy,
    DateTimeOffset? NoKnownAllergiesRecordedAtUtc,
    Guid? NoKnownAllergiesRecordedBy);

public sealed class AuthorizedClinicalHistoryHandler(
    IClinicalHistoryPersistence persistence,
    IClinicalAuditWriter auditWriter,
    TimeProvider timeProvider)
{
    public async Task<ClinicalHistoryResponse> GetAsync(
        ClinicalAuthorizationContext auth,
        Guid clinicalRecordId,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(auth);
        ValidateRecordId(clinicalRecordId);
        await EnsureCanAccessClinicalHistoryAsync(auth, "GET_CLINICAL_HISTORY", clinicalRecordId, ct);

        var scope = ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(auth);
        var includeProfessional = auth.Role == ClinicalOrgRole.Especialista;
        var details = await persistence.GetByClinicalRecordIdAuthorizedAsync(
            auth.ToExecutionContext(),
            clinicalRecordId,
            scope,
            includeProfessional,
            ct);

        if (details is null)
        {
            await WriteDeniedAuditAsync(auth, "GET_CLINICAL_HISTORY", "ClinicalRecord", clinicalRecordId, "CLINICAL_RESOURCE_NOT_FOUND", ct);
            throw ClinicalAuthorizationPolicy.ResourceNotAccessible();
        }

        await WriteSucceededAuditAsync(auth, "GET_CLINICAL_HISTORY", "ClinicalRecord", clinicalRecordId, ct);

        var currentAllergyCount = details.TotalCurrentAllergyCount ?? details.Allergies.Count(a => a.IsCurrent);
        var allergyStatus = details.History.ResolveAllergyStatus(currentAllergyCount);
        var allergies = details.Allergies.Select(ToAllergyDto).ToArray();
        var entries = details.MedicalHistoryEntries.Select(ToEntryDto).ToArray();
        var changes = (details.BloodTypeChanges ?? [])
            .Select(c => new BloodTypeChangeDto(c.Id, c.PreviousBloodType, c.NewBloodType, c.PreviousSource, c.Source, c.Reason, c.ChangedAtUtc, c.ChangedByAccountId))
            .ToArray();
        Guid? concurrencyStamp = details.IsPersisted ? details.History.ConcurrencyStamp : null;

        if (auth.Role == ClinicalOrgRole.Auxiliar)
        {
            return new ClinicalHistoryResponse(
                "AUXILIAR_DECLARED_ONLY",
                null,
                new ClinicalHistoryAuxiliarView(
                    details.History.ClinicalRecordId,
                    details.History.BloodType,
                    details.History.BloodTypeSource,
                    allergyStatus,
                    details.History.NoKnownAllergies,
                    concurrencyStamp,
                    allergies,
                    entries,
                    changes));
        }

        return new ClinicalHistoryResponse(
            "ESPECIALISTA_FULL",
            new ClinicalHistorySpecialistView(
                details.History.ClinicalRecordId,
                details.History.BloodType,
                details.History.BloodTypeSource,
                details.History.BloodTypeRecordedAt,
                details.History.BloodTypeRecordedBy,
                allergyStatus,
                details.History.NoKnownAllergies,
                details.History.NoKnownAllergiesRecordedAt,
                details.History.NoKnownAllergiesRecordedBy,
                concurrencyStamp,
                allergies,
                entries,
                changes),
            null);
    }

    public async Task<ClinicalHistoryHeaderMutationResponse> RecordBloodTypeAsync(
        ClinicalAuthorizationContext auth,
        Guid clinicalRecordId,
        BloodType? bloodType,
        ClinicalInformationSource source,
        string? changeReason,
        Guid? expectedConcurrencyStamp,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(auth);
        ValidateRecordId(clinicalRecordId);
        await EnsureCanAccessClinicalHistoryAsync(auth, "RECORD_BLOOD_TYPE", clinicalRecordId, ct);
        await EnsureAllowedSourceAsync(auth, source, "RECORD_BLOOD_TYPE", clinicalRecordId, ct);

        var now = timeProvider.GetUtcNow();
        var scope = ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(auth);
        var audit = new ClinicalAuditEvent(
            Guid.CreateVersion7(),
            now,
            auth.AccountId,
            auth.Role.ToString(),
            "RECORD_BLOOD_TYPE",
            "ClinicalHistory",
            clinicalRecordId,
            ClinicalAuditOutcome.Succeeded,
            null,
            auth.CorrelationId);

        var result = await ExecuteWithDeniedAuditAsync(
            auth,
            "RECORD_BLOOD_TYPE",
            "ClinicalRecord",
            clinicalRecordId,
            () => persistence.RecordBloodTypeAuthorizedAsync(
                auth.ToExecutionContext(),
                clinicalRecordId,
                scope,
                expectedConcurrencyStamp,
                bloodType,
                source,
                changeReason,
                now,
                audit,
                ct),
            ct);

        return ToHeaderMutationResponse(auth.Role, result.History, result.History.ResolveAllergyStatus(result.TotalCurrentAllergyCount));
    }

    public async Task<ClinicalHistoryHeaderMutationResponse> DeclareNoKnownAllergiesAsync(
        ClinicalAuthorizationContext auth,
        Guid clinicalRecordId,
        Guid? expectedConcurrencyStamp,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(auth);
        ValidateRecordId(clinicalRecordId);
        await EnsureCanAccessClinicalHistoryAsync(auth, "DECLARE_NO_KNOWN_ALLERGIES", clinicalRecordId, ct);

        var now = timeProvider.GetUtcNow();
        var scope = ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(auth);
        var audit = new ClinicalAuditEvent(
            Guid.CreateVersion7(),
            now,
            auth.AccountId,
            auth.Role.ToString(),
            "DECLARE_NO_KNOWN_ALLERGIES",
            "ClinicalHistory",
            clinicalRecordId,
            ClinicalAuditOutcome.Succeeded,
            null,
            auth.CorrelationId);

        var result = await ExecuteWithDeniedAuditAsync(
            auth,
            "DECLARE_NO_KNOWN_ALLERGIES",
            "ClinicalRecord",
            clinicalRecordId,
            () => persistence.DeclareNoKnownAllergiesAuthorizedAsync(
                auth.ToExecutionContext(),
                clinicalRecordId,
                scope,
                expectedConcurrencyStamp,
                now,
                audit,
                ct),
            ct);

        return ToHeaderMutationResponse(auth.Role, result.History, result.History.ResolveAllergyStatus(result.TotalCurrentAllergyCount));
    }

    public async Task<AllergyDto> AddAllergyAsync(
        ClinicalAuthorizationContext auth,
        Guid clinicalRecordId,
        string allergen,
        string? reaction,
        AllergySeverity? severity,
        ClinicalInformationSource source,
        Guid? expectedHistoryConcurrencyStamp,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(auth);
        ValidateRecordId(clinicalRecordId);
        await EnsureCanAccessClinicalHistoryAsync(auth, "ADD_ALLERGY", clinicalRecordId, ct);
        await EnsureAllowedSourceAsync(auth, source, "ADD_ALLERGY", clinicalRecordId, ct);

        var now = timeProvider.GetUtcNow();
        var scope = ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(auth);
        var (_, allergy, _) = await ExecuteWithDeniedAuditAsync(
            auth,
            "ADD_ALLERGY",
            "ClinicalRecord",
            clinicalRecordId,
            () => persistence.AddAllergyAuthorizedAsync(
                auth.ToExecutionContext(),
                clinicalRecordId,
                scope,
                expectedHistoryConcurrencyStamp,
                now,
                history =>
                {
                    var created = Allergy.Create(
                        Guid.CreateVersion7(),
                        clinicalRecordId,
                        allergen,
                        reaction,
                        severity,
                        source,
                        now,
                        auth.AccountId);
                    history.TouchForNewAllergy(now, auth.AccountId, Guid.CreateVersion7());
                    return created;
                },
                a => new ClinicalAuditEvent(
                    Guid.CreateVersion7(),
                    now,
                    auth.AccountId,
                    auth.Role.ToString(),
                    "ADD_ALLERGY",
                    "Allergy",
                    a.Id,
                    ClinicalAuditOutcome.Succeeded,
                    null,
                    auth.CorrelationId),
                ct),
            ct);

        return ToAllergyDto(allergy);
    }

    public async Task<MedicalHistoryEntryDto> AddMedicalEntryAsync(
        ClinicalAuthorizationContext auth,
        Guid clinicalRecordId,
        MedicalHistoryCategory category,
        string description,
        ClinicalInformationSource source,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(auth);
        ValidateRecordId(clinicalRecordId);
        await EnsureCanAccessClinicalHistoryAsync(auth, "ADD_MEDICAL_HISTORY_ENTRY", clinicalRecordId, ct);
        await EnsureAllowedSourceAsync(auth, source, "ADD_MEDICAL_HISTORY_ENTRY", clinicalRecordId, ct);

        var now = timeProvider.GetUtcNow();
        var scope = ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(auth);
        var (_, entry) = await ExecuteWithDeniedAuditAsync(
            auth,
            "ADD_MEDICAL_HISTORY_ENTRY",
            "ClinicalRecord",
            clinicalRecordId,
            () => persistence.AddMedicalHistoryEntryAuthorizedAsync(
                auth.ToExecutionContext(),
                clinicalRecordId,
                scope,
                now,
                _ => MedicalHistoryEntry.Create(
                    Guid.CreateVersion7(),
                    clinicalRecordId,
                    category,
                    description,
                    source,
                    now,
                    auth.AccountId),
                e => new ClinicalAuditEvent(
                    Guid.CreateVersion7(),
                    now,
                    auth.AccountId,
                    auth.Role.ToString(),
                    "ADD_MEDICAL_HISTORY_ENTRY",
                    "MedicalHistoryEntry",
                    e.Id,
                    ClinicalAuditOutcome.Succeeded,
                    null,
                    auth.CorrelationId),
                ct),
            ct);

        return ToEntryDto(entry);
    }

    public async Task<AllergyDto> CorrectAllergyAsync(
        ClinicalAuthorizationContext auth,
        Guid clinicalRecordId,
        Guid allergyId,
        string allergen,
        string? reaction,
        AllergySeverity? severity,
        ClinicalInformationSource source,
        string correctionReason,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(auth);
        ValidateRecordId(clinicalRecordId);
        if (allergyId == Guid.Empty)
        {
            throw new ClinicalApplicationException(ClinicalErrorCode.ValidationFailed, "AllergyId cannot be empty.", "CLINICAL_INVALID_ALLERGY_ID");
        }

        await EnsureCanAccessClinicalHistoryAsync(auth, "CORRECT_ALLERGY", clinicalRecordId, ct);
        await EnsureAllowedSourceAsync(auth, source, "CORRECT_ALLERGY", clinicalRecordId, ct);

        var now = timeProvider.GetUtcNow();
        var scope = ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(auth);
        var (_, replacement) = await ExecuteWithDeniedAuditAsync(
            auth,
            "CORRECT_ALLERGY",
            "Allergy",
            allergyId,
            () => persistence.CorrectAllergyAuthorizedAsync(
                auth.ToExecutionContext(),
                clinicalRecordId,
                allergyId,
                scope,
                allowProfessionalSource: auth.Role == ClinicalOrgRole.Especialista,
                allergen,
                reaction,
                severity,
                source,
                correctionReason,
                now,
                r => new ClinicalAuditEvent(
                    Guid.CreateVersion7(),
                    now,
                    auth.AccountId,
                    auth.Role.ToString(),
                    "CORRECT_ALLERGY",
                    "Allergy",
                    r.Id,
                    ClinicalAuditOutcome.Succeeded,
                    null,
                    auth.CorrelationId),
                ct),
            ct);

        return ToAllergyDto(replacement);
    }

    public async Task<MedicalHistoryEntryDto> CorrectMedicalEntryAsync(
        ClinicalAuthorizationContext auth,
        Guid clinicalRecordId,
        Guid entryId,
        MedicalHistoryCategory category,
        string description,
        ClinicalInformationSource source,
        string correctionReason,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(auth);
        ValidateRecordId(clinicalRecordId);
        if (entryId == Guid.Empty)
        {
            throw new ClinicalApplicationException(ClinicalErrorCode.ValidationFailed, "EntryId cannot be empty.", "CLINICAL_INVALID_ENTRY_ID");
        }

        await EnsureCanAccessClinicalHistoryAsync(auth, "CORRECT_MEDICAL_HISTORY_ENTRY", clinicalRecordId, ct);
        await EnsureAllowedSourceAsync(auth, source, "CORRECT_MEDICAL_HISTORY_ENTRY", clinicalRecordId, ct);

        var now = timeProvider.GetUtcNow();
        var scope = ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(auth);
        var (_, replacement) = await ExecuteWithDeniedAuditAsync(
            auth,
            "CORRECT_MEDICAL_HISTORY_ENTRY",
            "MedicalHistoryEntry",
            entryId,
            () => persistence.CorrectMedicalHistoryEntryAuthorizedAsync(
                auth.ToExecutionContext(),
                clinicalRecordId,
                entryId,
                scope,
                allowProfessionalSource: auth.Role == ClinicalOrgRole.Especialista,
                category,
                description,
                source,
                correctionReason,
                now,
                r => new ClinicalAuditEvent(
                    Guid.CreateVersion7(),
                    now,
                    auth.AccountId,
                    auth.Role.ToString(),
                    "CORRECT_MEDICAL_HISTORY_ENTRY",
                    "MedicalHistoryEntry",
                    r.Id,
                    ClinicalAuditOutcome.Succeeded,
                    null,
                    auth.CorrelationId),
                ct),
            ct);

        return ToEntryDto(replacement);
    }

    private async Task EnsureCanAccessClinicalHistoryAsync(
        ClinicalAuthorizationContext auth,
        string operation,
        Guid clinicalRecordId,
        CancellationToken ct)
    {
        if (auth.Role is ClinicalOrgRole.Especialista or ClinicalOrgRole.Auxiliar)
        {
            return;
        }

        const string code = "CLINICAL_HISTORY_ACCESS_FORBIDDEN";
        await WriteDeniedAuditAsync(auth, operation, "ClinicalRecord", clinicalRecordId, code, ct);
        ClinicalAuthorizationPolicy.EnsureCanAccessClinicalContent(
            auth,
            code,
            "Current organizational role cannot access clinical history.");
    }

    private async Task EnsureAllowedSourceAsync(
        ClinicalAuthorizationContext auth,
        ClinicalInformationSource source,
        string operation,
        Guid clinicalRecordId,
        CancellationToken ct)
    {
        if (auth.Role == ClinicalOrgRole.Auxiliar && source == ClinicalInformationSource.ProfessionalRecorded)
        {
            const string code = "CLINICAL_AUXILIAR_PROFESSIONAL_SOURCE_FORBIDDEN";
            await WriteDeniedAuditAsync(auth, operation, "ClinicalRecord", clinicalRecordId, code, ct);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.PermissionDenied,
                "Auxiliaries can only record patient-or-representative-declared information.",
                code);
        }
    }

    private Task WriteDeniedAuditAsync(
        ClinicalAuthorizationContext auth,
        string operation,
        string resourceType,
        Guid resourceId,
        string reasonCode,
        CancellationToken ct) =>
        auditWriter.WriteAsync(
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
                reasonCode,
                auth.CorrelationId),
            ct);

    private Task WriteSucceededAuditAsync(
        ClinicalAuthorizationContext auth,
        string operation,
        string resourceType,
        Guid resourceId,
        CancellationToken ct) =>
        auditWriter.WriteAsync(
            auth.TenantId,
            new ClinicalAuditEvent(
                Guid.CreateVersion7(),
                timeProvider.GetUtcNow(),
                auth.AccountId,
                auth.Role.ToString(),
                operation,
                resourceType,
                resourceId,
                ClinicalAuditOutcome.Succeeded,
                null,
                auth.CorrelationId),
            ct);

    private static void ValidateRecordId(Guid clinicalRecordId)
    {
        if (clinicalRecordId == Guid.Empty)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.ValidationFailed,
                "ClinicalRecordId cannot be empty.",
                "CLINICAL_INVALID_RECORD_ID");
        }
    }

    private static AllergyDto ToAllergyDto(Allergy a) =>
        new(
            a.Id,
            a.Allergen,
            a.Reaction,
            a.Severity,
            a.Source,
            a.RecordedAt,
            a.RecordedBy,
            a.IsCurrent,
            a.SupersedesId,
            a.SupersededById,
            a.SupersededAt,
            a.CorrectionReason);

    private static MedicalHistoryEntryDto ToEntryDto(MedicalHistoryEntry e) =>
        new(
            e.Id,
            e.Category,
            e.Description,
            e.Source,
            e.RecordedAt,
            e.RecordedBy,
            e.IsCurrent,
            e.SupersedesId,
            e.SupersededById,
            e.SupersededAt,
            e.CorrectionReason);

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

    private static ClinicalHistoryHeaderMutationResponse ToHeaderMutationResponse(
        ClinicalOrgRole role,
        Domain.ClinicalHistory.ClinicalHistory h,
        AllergyStatus status)
    {
        var isAuxiliar = role == ClinicalOrgRole.Auxiliar;
        return new ClinicalHistoryHeaderMutationResponse(
            isAuxiliar ? "AUXILIAR_DECLARED_ONLY" : "ESPECIALISTA_FULL",
            h.ClinicalRecordId,
            h.BloodType,
            h.BloodTypeSource,
            status,
            h.NoKnownAllergies,
            h.ConcurrencyStamp,
            isAuxiliar ? null : h.BloodTypeRecordedAt,
            isAuxiliar ? null : h.BloodTypeRecordedBy,
            isAuxiliar ? null : h.NoKnownAllergiesRecordedAt,
            isAuxiliar ? null : h.NoKnownAllergiesRecordedBy);
    }
}
