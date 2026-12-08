using Clinical.Application.Common;

namespace Clinical.Application.Authorization;

/// <summary>
/// Enforces the ratified CLINICAL-04 authorization matrix without inventing external permissions.
/// </summary>
public static class ClinicalAuthorizationPolicy
{
    public static void EnsureCanRegisterPatient(ClinicalAuthorizationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Role == ClinicalOrgRole.AdminClinica)
        {
            return;
        }

        if ((context.Role == ClinicalOrgRole.Especialista || context.Role == ClinicalOrgRole.Auxiliar)
            && context.CanRegisterPatients)
        {
            return;
        }

        throw Denied(
            "CLINICAL_REGISTER_PATIENT_FORBIDDEN",
            "Current account lacks permission to register patients.");
    }

    public static ClinicalPatientAccessScope ResolveVisiblePatientScope(ClinicalAuthorizationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        return context.Role switch
        {
            ClinicalOrgRole.AdminClinica => ClinicalPatientAccessScope.AllTenantPatients,
            ClinicalOrgRole.Especialista => ClinicalPatientAccessScope.ByActiveClinicalSpecialists(
                new HashSet<Guid> { context.AccountId }),
            ClinicalOrgRole.Auxiliar => ClinicalPatientAccessScope.ByActiveClinicalSpecialists(
                context.LinkedSpecialistIds),
            _ => throw Denied("CLINICAL_ROLE_FORBIDDEN", "Unsupported organizational role.")
        };
    }

    public static bool HasResourceAccess(
        ClinicalAuthorizationContext context,
        IReadOnlySet<Guid> activeClinicalSpecialistIds)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(activeClinicalSpecialistIds);

        return context.Role switch
        {
            ClinicalOrgRole.AdminClinica => true,
            ClinicalOrgRole.Especialista => activeClinicalSpecialistIds.Contains(context.AccountId),
            ClinicalOrgRole.Auxiliar => activeClinicalSpecialistIds.Any(context.LinkedSpecialistIds.Contains),
            _ => false
        };
    }

    public static bool HasResourceAccess(
        ClinicalAuthorizationContext context,
        Guid? activePrimarySpecialistId) =>
        HasResourceAccess(
            context,
            activePrimarySpecialistId.HasValue
                ? new HashSet<Guid> { activePrimarySpecialistId.Value }
                : new HashSet<Guid>());

    public static void EnsureCanUpdatePatientAdministrative(
        ClinicalAuthorizationContext context,
        IReadOnlySet<Guid> activeClinicalSpecialistIds)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(activeClinicalSpecialistIds);

        if (context.Role == ClinicalOrgRole.AdminClinica)
        {
            return;
        }

        if (context.Role == ClinicalOrgRole.Especialista)
        {
            if (activeClinicalSpecialistIds.Contains(context.AccountId))
            {
                return;
            }

            throw ResourceNotAccessible();
        }

        if (context.Role == ClinicalOrgRole.Auxiliar
            && activeClinicalSpecialistIds.Any(id => context.LinkedSpecialistIds.Contains(id)))
        {
            return;
        }

        throw ResourceNotAccessible();
    }

    public static void EnsureCanAssignInitialPrimary(
        ClinicalAuthorizationContext context,
        Guid recordCreatedBy,
        bool hasActivePrimary,
        Guid targetSpecialistId)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Role == ClinicalOrgRole.AdminClinica)
        {
            if (!context.CanAssignInitialPrimary)
            {
                throw Denied(
                    "CLINICAL_ASSIGN_PRIMARY_FORBIDDEN",
                    "Account does not hold permission to assign the initial primary specialist.");
            }

            return;
        }

        if (context.Role != ClinicalOrgRole.Auxiliar)
        {
            throw Denied(
                "CLINICAL_ASSIGN_PRIMARY_FORBIDDEN",
                "Only authorized administrators or auxiliaries may assign an initial primary specialist.");
        }

        if (!context.CanAssignInitialPrimary
            || recordCreatedBy != context.AccountId
            || hasActivePrimary
            || !context.LinkedSpecialistIds.Contains(targetSpecialistId))
        {
            throw Denied(
                "CLINICAL_ASSIGN_PRIMARY_FORBIDDEN",
                "Auxiliary is not authorized to assign this specialist to the selected clinical record.");
        }
    }

    public static void EnsureCanReassignPrimary(ClinicalAuthorizationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Role != ClinicalOrgRole.AdminClinica)
        {
            throw Denied(
                "CLINICAL_REASSIGN_PRIMARY_FORBIDDEN",
                "Only clinic administrators may reassign the primary specialist.");
        }
    }

    public static bool CanReadAssignmentHistory(
        ClinicalAuthorizationContext context,
        IReadOnlySet<Guid> activeClinicalSpecialistIds)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(activeClinicalSpecialistIds);

        return context.Role switch
        {
            ClinicalOrgRole.AdminClinica => true,
            ClinicalOrgRole.Especialista => activeClinicalSpecialistIds.Contains(context.AccountId),
            _ => false
        };
    }

    public static bool CanReadAssignmentHistory(
        ClinicalAuthorizationContext context,
        Guid? activePrimarySpecialistId) =>
        CanReadAssignmentHistory(
            context,
            activePrimarySpecialistId.HasValue
                ? new HashSet<Guid> { activePrimarySpecialistId.Value }
                : new HashSet<Guid>());

    public static void EnsureIsClinicAdmin(ClinicalAuthorizationContext context, string stableCode, string message)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Role != ClinicalOrgRole.AdminClinica)
        {
            throw Denied(stableCode, message);
        }
    }

    public static void EnsureIsSpecialist(ClinicalAuthorizationContext context, string stableCode, string message)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Role != ClinicalOrgRole.Especialista)
        {
            throw Denied(stableCode, message);
        }
    }

    public static void EnsureCanAccessClinicalContent(ClinicalAuthorizationContext context, string stableCode, string message)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Role is not (ClinicalOrgRole.Especialista or ClinicalOrgRole.Auxiliar))
        {
            throw Denied(stableCode, message);
        }
    }

    public static ClinicalApplicationException ResourceNotAccessible() =>
        new(
            ClinicalErrorCode.NotFound,
            "The requested clinical resource was not found.",
            "CLINICAL_RESOURCE_NOT_FOUND");

    private static ClinicalApplicationException Denied(string stableCode, string message) =>
        new(ClinicalErrorCode.PermissionDenied, message, stableCode);
}
