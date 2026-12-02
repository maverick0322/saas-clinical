using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Clinical.Application.Authorization;
using Clinical.Application.Common;

namespace Clinical.Api.Auth;

internal static class ClaimsPrincipalExtensions
{
    public static AuthenticatedClinicalIdentity? TryExtractAuthenticatedIdentity(
        this ClaimsPrincipal user,
        HttpContext httpContext)
    {
        if (user.Identity?.IsAuthenticated != true)
        {
            return null;
        }

        var roleValue = ReadSingleClaim(user, "role");
        if (roleValue is null || int.TryParse(roleValue, out _))
        {
            return null;
        }

        if (string.Equals(roleValue, "SUPER_ADMIN", StringComparison.Ordinal))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.PermissionDenied,
                "Platform SUPER_ADMIN accounts do not have clinical access.",
                "CLINICAL_SUPER_ADMIN_FORBIDDEN");
        }

        var mappedRole = MapClosedClinicRole(roleValue);
        if (mappedRole is null)
        {
            return null;
        }

        var subValue = ReadSingleClaim(user, JwtRegisteredClaimNames.Sub);
        var tenantValue = ReadSingleClaim(user, "tenant_id");
        if (!Guid.TryParse(subValue, out var accountId) || accountId == Guid.Empty ||
            !Guid.TryParse(tenantValue, out var tenantId) || tenantId == Guid.Empty)
        {
            return null;
        }

        return new AuthenticatedClinicalIdentity(
            tenantId,
            accountId,
            mappedRole.Value,
            httpContext.TraceIdentifier);
    }

    private static string? ReadSingleClaim(ClaimsPrincipal user, string claimType)
    {
        var matches = user.Claims
            .Where(c => string.Equals(c.Type, claimType, StringComparison.Ordinal))
            .Select(c => c.Value?.Trim())
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .ToList();

        return matches.Count == 1 ? matches[0] : null;
    }

    private static ClinicalOrgRole? MapClosedClinicRole(string roleText) =>
        roleText switch
        {
            "ADMIN_CLINICA" => ClinicalOrgRole.AdminClinica,
            "ESPECIALISTA" => ClinicalOrgRole.Especialista,
            "AUXILIAR" => ClinicalOrgRole.Auxiliar,
            _ => null
        };
}
