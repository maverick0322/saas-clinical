using System.Text.RegularExpressions;
using Clinical.Application.Common;
using Clinical.Application.Features.Tenants.EnsureClinicalTenantReady;
using Microsoft.Extensions.Options;

namespace Clinical.Infrastructure.Multitenancy;

internal interface ITenantDestinationPolicy
{
    void ValidateDestination(
        Guid tenantId,
        string host,
        int port,
        InfrastructureResourceReference? expectedInfrastructureRef);
}

/// <summary>
/// Enforces deterministic CloudNativePG read-write service hostnames and bounded ports for each tenant.
/// </summary>
internal sealed partial class StandardCnpgDestinationPolicy(
    IOptions<TenantDatabasesOptions> options) : ITenantDestinationPolicy
{
    public void ValidateDestination(
        Guid tenantId,
        string host,
        int port,
        InfrastructureResourceReference? expectedInfrastructureRef)
    {
        var cfg = options.Value;
        if (cfg.AllowedPort > 0 && port != cfg.AllowedPort)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantIdentityMismatch,
                "Tenant database port does not match expected CloudNativePG service port.",
                "CLINICAL_DESTINATION_PORT_MISMATCH");
        }

        var normalizedHost = host.Trim();
        var suffix = cfg.ServiceDnsSuffix?.Trim() ?? string.Empty;
        if (!IsValidDnsSubdomain(suffix))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantConnectionUnavailable,
                "Configured ServiceDnsSuffix is invalid.",
                "CLINICAL_DESTINATION_POLICY_INVALID");
        }

        if (expectedInfrastructureRef is not null)
        {
            var expectedHost = $"{expectedInfrastructureRef.ClusterName}-rw.{expectedInfrastructureRef.Namespace}.{suffix}";
            if (!string.Equals(normalizedHost, expectedHost, StringComparison.OrdinalIgnoreCase))
            {
                throw new ClinicalApplicationException(
                    ClinicalErrorCode.TenantIdentityMismatch,
                    "Tenant database host does not match the authenticated infrastructure reference.",
                    "CLINICAL_DESTINATION_HOST_MISMATCH");
            }

            return;
        }

        ValidateDeterministicHostPattern(tenantId, normalizedHost, suffix);
    }

    private static void ValidateDeterministicHostPattern(Guid tenantId, string normalizedHost, string suffix)
    {
        var expectedPrefix = $"pg-{tenantId:N}-rw.";
        var expectedSuffix = $".{suffix}";

        if (!normalizedHost.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase)
            || !normalizedHost.EndsWith(expectedSuffix, StringComparison.OrdinalIgnoreCase))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantIdentityMismatch,
                "Tenant database host does not match deterministic tenant cluster naming.",
                "CLINICAL_DESTINATION_HOST_MISMATCH");
        }

        var nsLength = normalizedHost.Length - expectedPrefix.Length - expectedSuffix.Length;
        if (nsLength <= 0)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantIdentityMismatch,
                "Tenant database host is missing namespace segment.",
                "CLINICAL_DESTINATION_HOST_MISMATCH");
        }

        var nsSegment = normalizedHost.Substring(expectedPrefix.Length, nsLength).ToLowerInvariant();
        if (!InfrastructureResourceReference.IsValidDns1123Label(nsSegment))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantIdentityMismatch,
                "Tenant database host namespace segment is invalid.",
                "CLINICAL_DESTINATION_HOST_MISMATCH");
        }
    }

    private static bool IsValidDnsSubdomain(string value) =>
        !string.IsNullOrEmpty(value) && DnsSubdomainRegex().IsMatch(value);

    [GeneratedRegex("^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?(?:\\.[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?)*$", RegexOptions.CultureInvariant)]
    private static partial Regex DnsSubdomainRegex();
}
