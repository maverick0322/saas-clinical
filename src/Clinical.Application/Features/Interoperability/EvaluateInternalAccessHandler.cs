using Clinical.Application.Authorization;
using Clinical.Application.Common;

namespace Clinical.Application.Features.Interoperability;

public enum InternalAccessCapability
{
    AgendaListAppointments = 1,
    AgendaReadAppointment = 2,
    AgendaManageAppointment = 3,
    BillingReadPatientBilling = 4,
    BillingManageBilling = 5,
    DocumentsReadStudy = 6,
    DocumentsUploadStudy = 7
}

public enum InternalAccessOutcome
{
    Allowed = 1,
    Denied = 2,
    PatientNotFound = 3,
    EncounterNotFound = 4
}

public enum InternalAccessBasis
{
    Unspecified = 0,
    PrimarySpecialist = 1,
    TreatingSpecialist = 2,
    AuxiliarLinkedSpecialist = 3,
    AdminClinicaAdministrative = 4,
    AdminUnassignedInitialAppointment = 5
}

public enum InternalScopeKind
{
    AllTenantPatients = 1,
    RestrictedPatientSet = 2,
    Empty = 3
}

public sealed record EvaluateInternalAccessResult(
    InternalAccessOutcome Outcome,
    string? ReasonCode,
    string? ReasonMessage,
    Guid? ResolvedRecordId,
    InternalAccessBasis AccessBasis);

public sealed record AuthorizedInternalScopeResult(
    InternalScopeKind ScopeKind,
    IReadOnlySet<Guid> AllowedPatientIds,
    int MaxScopeLimit);

public sealed class EvaluateInternalAccessHandler(
    EffectiveAuthorizationResolver authorizationResolver,
    IClinicalInteroperabilityPersistence persistence)
{
    public const int DefaultMaxScopeLimit = 10_000;

    public async Task<PatientRecordLookup?> EvaluatePrescriptionAccessAsync(
        Guid tenantId,
        Guid specialistAccountId,
        Guid patientId,
        Guid recordId,
        Guid encounterId,
        string correlationId,
        IPatientPersistence patients,
        CancellationToken ct)
    {
        var auth = await ResolveEffectiveActorAsync(tenantId, specialistAccountId, "ESPECIALISTA", correlationId, ct);
        var target = await persistence.GetPatientAccessTargetAsync(tenantId, patientId, recordId, encounterId, ct);
        if (!target.PatientExists || target.RecordId != recordId || !target.EncounterExists ||
            ResolveClinicalBasis(auth, target) == InternalAccessBasis.Unspecified)
        {
            return null;
        }

        var scope = ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(auth);
        var patient = await patients.GetByIdAsync(auth.ToExecutionContext(), patientId, ct, scope);
        return patient?.ClinicalRecordId == recordId ? patient : null;
    }

    public async Task<EvaluateInternalAccessResult> EvaluatePatientAccessAsync(
        Guid tenantId,
        Guid actorAccountId,
        string? claimedRoleRaw,
        Guid patientId,
        Guid? expectedRecordId,
        Guid? expectedEncounterId,
        InternalAccessCapability capability,
        string correlationId,
        CancellationToken ct)
    {
        var auth = await ResolveEffectiveActorAsync(tenantId, actorAccountId, claimedRoleRaw, correlationId, ct);
        var target = await persistence.GetPatientAccessTargetAsync(tenantId, patientId, expectedRecordId, expectedEncounterId, ct);

        if (!target.PatientExists)
        {
            return new EvaluateInternalAccessResult(
                InternalAccessOutcome.PatientNotFound,
                "PATIENT_NOT_FOUND",
                "Patient was not found in this clinic.",
                null,
                InternalAccessBasis.Unspecified);
        }

        if (expectedEncounterId.HasValue && !target.EncounterExists)
        {
            return new EvaluateInternalAccessResult(
                InternalAccessOutcome.EncounterNotFound,
                "ENCOUNTER_NOT_FOUND",
                "Clinical encounter was not found for this patient.",
                null,
                InternalAccessBasis.Unspecified);
        }

        return EvaluatePolicy(auth, target, capability);
    }

    public async Task<AuthorizedInternalScopeResult> GetAuthorizedPatientScopeAsync(
        Guid tenantId,
        Guid actorAccountId,
        string? claimedRoleRaw,
        InternalAccessCapability capability,
        string correlationId,
        CancellationToken ct)
    {
        var auth = await ResolveEffectiveActorAsync(tenantId, actorAccountId, claimedRoleRaw, correlationId, ct);

        if (!IsCapabilityAllowedForRoleScope(auth, capability))
        {
            return new AuthorizedInternalScopeResult(InternalScopeKind.Empty, new HashSet<Guid>(), DefaultMaxScopeLimit);
        }

        if (auth.Role == ClinicalOrgRole.AdminClinica)
        {
            return new AuthorizedInternalScopeResult(InternalScopeKind.AllTenantPatients, new HashSet<Guid>(), DefaultMaxScopeLimit);
        }

        var scope = ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(auth);
        var ids = await persistence.GetAuthorizedPatientIdsAsync(tenantId, scope, DefaultMaxScopeLimit, ct);
        var kind = ids.Count == 0 ? InternalScopeKind.Empty : InternalScopeKind.RestrictedPatientSet;

        return new AuthorizedInternalScopeResult(kind, ids, DefaultMaxScopeLimit);
    }

    private async Task<ClinicalAuthorizationContext> ResolveEffectiveActorAsync(
        Guid tenantId,
        Guid actorAccountId,
        string? claimedRoleRaw,
        string correlationId,
        CancellationToken ct)
    {
        if (!TryParseOptionalRole(claimedRoleRaw, out var claimedRole))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.PermissionDenied,
                "Claimed organizational role is not valid for clinical access.",
                "CLINICAL_ROLE_MISMATCH");
        }

        // We pass a placeholder first if claimedRole is omitted, or enforce exact match when provided.
        var effectiveSeedRole = claimedRole ?? ClinicalOrgRole.Auxiliar;
        var identity = new AuthenticatedClinicalIdentity(tenantId, actorAccountId, effectiveSeedRole, correlationId);

        if (claimedRole.HasValue)
        {
            return await authorizationResolver.ResolveAsync(identity, ct);
        }

        // When consumer omits claimed_role, resolve using Identity's authoritative role?
        // EffectiveAuthorizationResolver strictly requires identity.ClaimedRole == account.Role;
        // consumers always pass claimedRole from the authenticated actor JWT.
        throw new ClinicalApplicationException(
            ClinicalErrorCode.ValidationFailed,
            "Claimed organizational role is required.",
            "CLINICAL_CLAIMED_ROLE_REQUIRED");
    }

    private static bool TryParseOptionalRole(string? raw, out ClinicalOrgRole? role)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            role = null;
            return true;
        }

        switch (raw.Trim().ToUpperInvariant())
        {
            case "ADMIN_CLINICA":
                role = ClinicalOrgRole.AdminClinica;
                return true;
            case "ESPECIALISTA":
                role = ClinicalOrgRole.Especialista;
                return true;
            case "AUXILIAR":
                role = ClinicalOrgRole.Auxiliar;
                return true;
            default:
                role = null;
                return false;
        }
    }

    private static bool IsCapabilityAllowedForRoleScope(ClinicalAuthorizationContext auth, InternalAccessCapability capability) =>
        capability switch
        {
            InternalAccessCapability.AgendaListAppointments or InternalAccessCapability.AgendaReadAppointment =>
                auth.Role is ClinicalOrgRole.AdminClinica or ClinicalOrgRole.Especialista or ClinicalOrgRole.Auxiliar,
            InternalAccessCapability.AgendaManageAppointment =>
                auth.Role is ClinicalOrgRole.AdminClinica or ClinicalOrgRole.Auxiliar,
            InternalAccessCapability.BillingReadPatientBilling or InternalAccessCapability.BillingManageBilling =>
                auth.Role is ClinicalOrgRole.AdminClinica or ClinicalOrgRole.Auxiliar,
            InternalAccessCapability.DocumentsReadStudy =>
                auth.Role is ClinicalOrgRole.Especialista or ClinicalOrgRole.Auxiliar,
            InternalAccessCapability.DocumentsUploadStudy =>
                auth.Role == ClinicalOrgRole.Especialista && auth.CanUploadStudies,
            _ => false
        };

    private static EvaluateInternalAccessResult EvaluatePolicy(
        ClinicalAuthorizationContext auth,
        PatientAccessTargetInfo target,
        InternalAccessCapability capability) =>
        capability switch
        {
            InternalAccessCapability.AgendaListAppointments or InternalAccessCapability.AgendaReadAppointment =>
                EvaluateAgendaRead(auth, target),
            InternalAccessCapability.AgendaManageAppointment =>
                EvaluateAgendaManage(auth, target),
            InternalAccessCapability.BillingReadPatientBilling or InternalAccessCapability.BillingManageBilling =>
                EvaluateBilling(auth, target),
            InternalAccessCapability.DocumentsReadStudy =>
                EvaluateDocumentsRead(auth, target),
            InternalAccessCapability.DocumentsUploadStudy =>
                EvaluateDocumentsUpload(auth, target),
            _ => Denied("CLINICAL_UNSUPPORTED_CAPABILITY", "Capability is not supported.")
        };

    private static EvaluateInternalAccessResult EvaluateAgendaRead(ClinicalAuthorizationContext auth, PatientAccessTargetInfo target)
    {
        if (auth.Role == ClinicalOrgRole.AdminClinica)
        {
            return Allowed(target.RecordId, InternalAccessBasis.AdminClinicaAdministrative);
        }

        var basis = ResolveClinicalBasis(auth, target);
        return basis != InternalAccessBasis.Unspecified
            ? Allowed(target.RecordId, basis)
            : Denied("OUT_OF_CLINICAL_SCOPE", "Actor has no active clinical link to this patient.");
    }

    private static EvaluateInternalAccessResult EvaluateAgendaManage(ClinicalAuthorizationContext auth, PatientAccessTargetInfo target)
    {
        if (auth.Role == ClinicalOrgRole.Especialista)
        {
            return Denied("FORBIDDEN_AGENDA_ROLE", "Specialists cannot manage internal appointments.");
        }

        if (auth.Role == ClinicalOrgRole.AdminClinica)
        {
            var basis = target.ActivePrimarySpecialistId.HasValue
                ? InternalAccessBasis.AdminClinicaAdministrative
                : InternalAccessBasis.AdminUnassignedInitialAppointment;
            return Allowed(target.RecordId, basis);
        }

        var clinicalBasis = ResolveClinicalBasis(auth, target);
        return clinicalBasis != InternalAccessBasis.Unspecified
            ? Allowed(target.RecordId, clinicalBasis)
            : Denied("OUT_OF_AGENDA_SCOPE", "Auxiliary does not have an active clinical link to manage appointments for this patient.");
    }

    private static EvaluateInternalAccessResult EvaluateBilling(ClinicalAuthorizationContext auth, PatientAccessTargetInfo target)
    {
        if (auth.Role == ClinicalOrgRole.AdminClinica)
        {
            return Allowed(target.RecordId, InternalAccessBasis.AdminClinicaAdministrative);
        }

        if (auth.Role == ClinicalOrgRole.Auxiliar && ResolveClinicalBasis(auth, target) == InternalAccessBasis.AuxiliarLinkedSpecialist)
        {
            return Allowed(target.RecordId, InternalAccessBasis.AuxiliarLinkedSpecialist);
        }

        return Denied("CLINICAL_BILLING_ACCESS_FORBIDDEN", "Actor is not authorized for billing operations on this patient.");
    }

    private static EvaluateInternalAccessResult EvaluateDocumentsRead(ClinicalAuthorizationContext auth, PatientAccessTargetInfo target)
    {
        if (auth.Role == ClinicalOrgRole.AdminClinica)
        {
            return Denied("FORBIDDEN_STUDY_ROLE", "Clinic administrators do not have general access to clinical studies.");
        }

        var basis = ResolveClinicalBasis(auth, target);
        return basis != InternalAccessBasis.Unspecified
            ? Allowed(target.RecordId, basis)
            : Denied("NO_CLINICAL_LINK", "Actor has no active clinical link to read studies for this patient.");
    }

    private static EvaluateInternalAccessResult EvaluateDocumentsUpload(ClinicalAuthorizationContext auth, PatientAccessTargetInfo target)
    {
        if (auth.Role != ClinicalOrgRole.Especialista)
        {
            return Denied("FORBIDDEN_STUDY_UPLOAD", "Only authorized specialists can upload clinical studies.");
        }

        if (!auth.CanUploadStudies)
        {
            return Denied("FORBIDDEN_STUDY_UPLOAD", "Specialist lacks effective CanUploadStudies permission.");
        }

        var basis = ResolveClinicalBasis(auth, target);
        return basis != InternalAccessBasis.Unspecified
            ? Allowed(target.RecordId, basis)
            : Denied("NO_CLINICAL_LINK", "Specialist has no active clinical link to this patient.");
    }

    private static InternalAccessBasis ResolveClinicalBasis(ClinicalAuthorizationContext auth, PatientAccessTargetInfo target)
    {
        if (auth.Role == ClinicalOrgRole.Especialista)
        {
            if (target.ActivePrimarySpecialistId == auth.AccountId)
            {
                return InternalAccessBasis.PrimarySpecialist;
            }

            if (target.ActiveClinicalSpecialistIds.Contains(auth.AccountId))
            {
                return InternalAccessBasis.TreatingSpecialist;
            }

            return InternalAccessBasis.Unspecified;
        }

        if (auth.Role == ClinicalOrgRole.Auxiliar &&
            target.ActiveClinicalSpecialistIds.Any(id => auth.LinkedSpecialistIds.Contains(id)))
        {
            return InternalAccessBasis.AuxiliarLinkedSpecialist;
        }

        return InternalAccessBasis.Unspecified;
    }

    private static EvaluateInternalAccessResult Allowed(Guid? recordId, InternalAccessBasis basis) =>
        new(InternalAccessOutcome.Allowed, null, null, recordId, basis);

    private static EvaluateInternalAccessResult Denied(string code, string message) =>
        new(InternalAccessOutcome.Denied, code, message, null, InternalAccessBasis.Unspecified);
}
