using Clinical.Application.Authorization;
using Clinical.Application.Common;
using Clinical.Application.Features.Preparations;
using Clinical.Domain.Encounters;

namespace Clinical.Application.Features.Encounters;

public sealed record ClinicalEncounterView(
    Guid Id,
    Guid ClinicalRecordId,
    Guid SpecialistAccountId,
    Guid? AppointmentId,
    string Reason,
    EncounterStatus Status,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? EndedAtUtc,
    Guid ConcurrencyStamp)
{
    internal static ClinicalEncounterView FromDomain(ClinicalEncounter e) =>
        new(e.Id, e.ClinicalRecordId, e.SpecialistAccountId, e.AppointmentId, e.Reason, e.Status, e.StartedAtUtc, e.EndedAtUtc, e.ConcurrencyStamp);
}

public sealed record EncounterStartView(
    ClinicalEncounterView Encounter,
    PatientPreparationView? ReviewedPreparation);

public sealed record EncounterPageView(
    IReadOnlyList<ClinicalEncounterView> Items,
    int TotalCount,
    int Page,
    int PageSize);

public sealed class ClinicalEncounterHandler(
    IClinicalEncounterPersistence persistence,
    IAgendaReferenceClient agendaClient,
    IClinicalAuditWriter auditWriter,
    TimeProvider timeProvider)
{
    public async Task<EncounterStartView> StartAsync(
        ClinicalAuthorizationContext auth,
        Guid clinicalRecordId,
        Guid? appointmentId,
        Guid? preparationIdToReview,
        Guid? expectedPreparationConcurrencyStamp,
        string reason,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(auth);
        ValidateGuid(clinicalRecordId, "CLINICAL_INVALID_RECORD_ID", "ClinicalRecordId");
        if (appointmentId.HasValue)
        {
            ValidateGuid(appointmentId.Value, "CLINICAL_INVALID_APPOINTMENT_ID", "AppointmentId");
        }

        if (preparationIdToReview.HasValue)
        {
            ValidateGuid(preparationIdToReview.Value, "CLINICAL_INVALID_PREPARATION_ID", "PreparationIdToReview");
            if (!expectedPreparationConcurrencyStamp.HasValue || expectedPreparationConcurrencyStamp.Value == Guid.Empty)
            {
                throw new ClinicalApplicationException(
                    ClinicalErrorCode.ValidationFailed,
                    "ExpectedPreparationConcurrencyStamp is required when reviewing a preparation.",
                    "CLINICAL_PREPARATION_CONCURRENCY_REQUIRED");
            }
        }

        await EnsureSpecialistRoleAsync(auth, "START_ENCOUNTER", "ClinicalRecord", clinicalRecordId, ct);

        var scope = ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(auth);
        if (appointmentId.HasValue)
        {
            var recordPatientId = await persistence.GetRecordPatientIdAuthorizedAsync(
                auth.TenantId,
                clinicalRecordId,
                scope,
                ct);
            if (!recordPatientId.HasValue)
            {
                await WriteDeniedAuditAsync(auth, "START_ENCOUNTER", "ClinicalRecord", clinicalRecordId, "CLINICAL_RESOURCE_NOT_FOUND", ct);
                throw ClinicalAuthorizationPolicy.ResourceNotAccessible();
            }

            await ValidateAppointmentReferenceAsync(auth, recordPatientId.Value, appointmentId.Value, ct);
        }

        var now = timeProvider.GetUtcNow();
        var encounter = ClinicalEncounter.Start(
            Guid.CreateVersion7(),
            clinicalRecordId,
            auth.AccountId,
            appointmentId,
            reason,
            now,
            Guid.CreateVersion7());

        var audit = new ClinicalAuditEvent(
            Guid.CreateVersion7(),
            now,
            auth.AccountId,
            auth.Role.ToString(),
            "START_ENCOUNTER",
            "ClinicalEncounter",
            encounter.Id,
            ClinicalAuditOutcome.Succeeded,
            null,
            auth.CorrelationId);

        ClinicalAuditEvent? prepReviewAudit = preparationIdToReview.HasValue
            ? new ClinicalAuditEvent(
                Guid.CreateVersion7(),
                now,
                auth.AccountId,
                auth.Role.ToString(),
                "REVIEW_PREPARATION",
                "PatientPreparation",
                preparationIdToReview.Value,
                ClinicalAuditOutcome.Succeeded,
                null,
                auth.CorrelationId)
            : null;

        var started = await ExecuteWithDeniedAuditAsync(
            auth,
            "START_ENCOUNTER",
            "ClinicalRecord",
            clinicalRecordId,
            () => persistence.StartAsync(
                auth.TenantId,
                clinicalRecordId,
                scope,
                encounter,
                preparationIdToReview,
                expectedPreparationConcurrencyStamp,
                now,
                audit,
                prepReviewAudit,
                ct),
            ct);

        return new EncounterStartView(
            ClinicalEncounterView.FromDomain(started.Encounter),
            started.ReviewedPreparation is null ? null : PatientPreparationView.FromDomain(started.ReviewedPreparation));
    }

    public async Task<EncounterPageView> ListByRecordAsync(
        ClinicalAuthorizationContext auth,
        Guid clinicalRecordId,
        int page,
        int pageSize,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(auth);
        ValidateGuid(clinicalRecordId, "CLINICAL_INVALID_RECORD_ID", "ClinicalRecordId");
        await EnsureSpecialistRoleAsync(auth, "LIST_ENCOUNTERS", "ClinicalRecord", clinicalRecordId, ct);

        var normalizedPage = page < 1 ? 1 : page;
        var normalizedSize = Math.Clamp(pageSize, 1, 50);
        var scope = ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(auth);

        var result = await persistence.ListByRecordAsync(auth.TenantId, clinicalRecordId, scope, normalizedPage, normalizedSize, ct);
        if (result is null)
        {
            await WriteDeniedAuditAsync(auth, "LIST_ENCOUNTERS", "ClinicalRecord", clinicalRecordId, "CLINICAL_RESOURCE_NOT_FOUND", ct);
            throw ClinicalAuthorizationPolicy.ResourceNotAccessible();
        }

        await WriteSucceededAuditAsync(auth, "LIST_ENCOUNTERS", "ClinicalRecord", clinicalRecordId, ct);
        return new EncounterPageView(
            result.Items.Select(ClinicalEncounterView.FromDomain).ToArray(),
            result.TotalCount,
            result.Page,
            result.PageSize);
    }

    public async Task<BillableEncounterPage> ListBillableAsync(
        ClinicalAuthorizationContext auth,
        int page,
        int pageSize,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(auth);

        if (auth.Role is not (ClinicalOrgRole.AdminClinica or ClinicalOrgRole.Auxiliar))
        {
            await WriteDeniedAuditAsync(
                auth,
                "LIST_BILLABLE_ENCOUNTERS",
                "ClinicalEncounter",
                Guid.Empty,
                "CLINICAL_BILLABLE_ENCOUNTERS_FORBIDDEN",
                ct);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.PermissionDenied,
                "Only AdminClinica and Auxiliar can list billable encounters.",
                "CLINICAL_BILLABLE_ENCOUNTERS_FORBIDDEN");
        }

        var normalizedPage = page < 1 ? 1 : page;
        var normalizedSize = Math.Clamp(pageSize <= 0 ? 50 : pageSize, 1, 100);
        var scope = ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(auth);

        var result = await persistence.ListBillableAsync(auth.TenantId, scope, normalizedPage, normalizedSize, ct);
        await WriteSucceededAuditAsync(auth, "LIST_BILLABLE_ENCOUNTERS", "ClinicalEncounter", Guid.Empty, ct);
        return result;
    }

    public async Task<ClinicalEncounterView> GetByIdAsync(
        ClinicalAuthorizationContext auth,
        Guid encounterId,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(auth);
        ValidateGuid(encounterId, "CLINICAL_INVALID_ENCOUNTER_ID", "EncounterId");
        await EnsureSpecialistRoleAsync(auth, "GET_ENCOUNTER", "ClinicalEncounter", encounterId, ct);

        var scope = ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(auth);
        var encounter = await persistence.GetByIdAsync(auth.TenantId, encounterId, scope, ct);
        if (encounter is null)
        {
            await WriteDeniedAuditAsync(auth, "GET_ENCOUNTER", "ClinicalEncounter", encounterId, "CLINICAL_RESOURCE_NOT_FOUND", ct);
            throw ClinicalAuthorizationPolicy.ResourceNotAccessible();
        }

        await WriteSucceededAuditAsync(auth, "GET_ENCOUNTER", "ClinicalEncounter", encounterId, ct);
        return ClinicalEncounterView.FromDomain(encounter);
    }

    public async Task<ClinicalEncounterView> FinalizeAsync(
        ClinicalAuthorizationContext auth,
        Guid encounterId,
        Guid expectedConcurrencyStamp,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(auth);
        ValidateGuid(encounterId, "CLINICAL_INVALID_ENCOUNTER_ID", "EncounterId");
        ValidateGuid(expectedConcurrencyStamp, "CLINICAL_INVALID_CONCURRENCY_STAMP", "ExpectedConcurrencyStamp");
        await EnsureSpecialistRoleAsync(auth, "FINALIZE_ENCOUNTER", "ClinicalEncounter", encounterId, ct);

        var now = timeProvider.GetUtcNow();
        var scope = ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(auth);
        var audit = new ClinicalAuditEvent(
            Guid.CreateVersion7(),
            now,
            auth.AccountId,
            auth.Role.ToString(),
            "FINALIZE_ENCOUNTER",
            "ClinicalEncounter",
            encounterId,
            ClinicalAuditOutcome.Succeeded,
            null,
            auth.CorrelationId);

        var finalized = await ExecuteWithDeniedAuditAsync(
            auth,
            "FINALIZE_ENCOUNTER",
            "ClinicalEncounter",
            encounterId,
            () => persistence.FinalizeAsync(
                auth.TenantId,
                encounterId,
                expectedConcurrencyStamp,
                auth.AccountId,
                scope,
                now,
                audit,
                ct),
            ct);

        return ClinicalEncounterView.FromDomain(finalized);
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

    private async Task ValidateAppointmentReferenceAsync(
        ClinicalAuthorizationContext auth,
        Guid recordPatientId,
        Guid appointmentId,
        CancellationToken ct)
    {
        var reference = await agendaClient.GetAppointmentReferenceAsync(
            auth.TenantId,
            appointmentId,
            auth.CorrelationId,
            ct);

        if (reference is null)
        {
            await WriteDeniedAuditAsync(auth, "START_ENCOUNTER", "Appointment", appointmentId, "CLINICAL_APPOINTMENT_NOT_FOUND", ct);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.NotFound,
                "The referenced appointment was not found.",
                "CLINICAL_APPOINTMENT_NOT_FOUND");
        }

        if (reference.TenantId != auth.TenantId ||
            reference.AppointmentId != appointmentId ||
            reference.PatientId != recordPatientId ||
            reference.SpecialistId != auth.AccountId)
        {
            await WriteDeniedAuditAsync(auth, "START_ENCOUNTER", "Appointment", appointmentId, "CLINICAL_APPOINTMENT_REFERENCE_MISMATCH", ct);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.BusinessRuleConflict,
                "The appointment does not match the patient, specialist, or clinic of this encounter.",
                "CLINICAL_APPOINTMENT_REFERENCE_MISMATCH");
        }

        if (reference.Status is not (
            AgendaAppointmentStatus.Programada or
            AgendaAppointmentStatus.Confirmada or
            AgendaAppointmentStatus.EnCurso or
            AgendaAppointmentStatus.Completada))
        {
            await WriteDeniedAuditAsync(auth, "START_ENCOUNTER", "Appointment", appointmentId, "CLINICAL_APPOINTMENT_INVALID_STATE", ct);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.BusinessRuleConflict,
                $"Appointment status '{reference.Status}' is not eligible to start a clinical encounter.",
                "CLINICAL_APPOINTMENT_INVALID_STATE");
        }
    }

    private async Task EnsureSpecialistRoleAsync(
        ClinicalAuthorizationContext auth,
        string operation,
        string resourceType,
        Guid resourceId,
        CancellationToken ct)
    {
        if (auth.Role == ClinicalOrgRole.Especialista)
        {
            return;
        }

        const string code = "CLINICAL_ENCOUNTER_FORBIDDEN";
        await WriteDeniedAuditAsync(auth, operation, resourceType, resourceId, code, ct);
        ClinicalAuthorizationPolicy.EnsureIsSpecialist(auth, code, "Only authorized specialists can manage clinical encounters.");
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
