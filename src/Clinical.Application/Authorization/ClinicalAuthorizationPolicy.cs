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
            ClinicalOrgRole.Especialista => ClinicalPatientAccessScope.ByActivePrimarySpecialists(
                new HashSet<Guid> { context.AccountId }),
            ClinicalOrgRole.Auxiliar => ClinicalPatientAccessScope.ByActivePrimarySpecialists(
                context.LinkedSpecialistIds),
            _ => throw Denied("CLINICAL_ROLE_FORBIDDEN", "Unsupported organizational role.")
        };
    }

    public static bool HasResourceAccess(
        ClinicalAuthorizationContext context,
        Guid? activePrimarySpecialistId)
    {
        ArgumentNullException.ThrowIfNull(context);

        return context.Role switch
        {
            ClinicalOrgRole.AdminClinica => true,
            ClinicalOrgRole.Especialista => activePrimarySpecialistId.HasValue
                && activePrimarySpecialistId.Value == context.AccountId,
            ClinicalOrgRole.Auxiliar => activePrimarySpecialistId.HasValue
                && context.LinkedSpecialistIds.Contains(activePrimarySpecialistId.Value),
            _ => false
        };
    }

    public static void EnsureCanUpdatePatientAdministrative(
        ClinicalAuthorizationContext context,
        Guid? activePrimarySpecialistId)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Role == ClinicalOrgRole.AdminClinica)
        {
            return;
        }

        if (context.Role == ClinicalOrgRole.Especialista)
        {
            throw Denied(
                "CLINICAL_UPDATE_PATIENT_FORBIDDEN",
                "Specialists cannot update administrative patient records in CLINICAL-04.");
        }

        if (context.Role == ClinicalOrgRole.Auxiliar
            && activePrimarySpecialistId.HasValue
            && context.LinkedSpecialistIds.Contains(activePrimarySpecialistId.Value))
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
        Guid? activePrimarySpecialistId)
    {
        ArgumentNullException.ThrowIfNull(context);

        return context.Role switch
        {
            ClinicalOrgRole.AdminClinica => true,
            ClinicalOrgRole.Especialista => activePrimarySpecialistId.HasValue
                && activePrimarySpecialistId.Value == context.AccountId,
            _ => false
        };
    }

    public static ClinicalApplicationException ResourceNotAccessible() =>
        new(
            ClinicalErrorCode.NotFound,
            "The requested clinical resource was not found.",
            "CLINICAL_RESOURCE_NOT_FOUND");

    private static ClinicalApplicationException Denied(string stableCode, string message) =>
        new(ClinicalErrorCode.PermissionDenied, message, stableCode);
}
