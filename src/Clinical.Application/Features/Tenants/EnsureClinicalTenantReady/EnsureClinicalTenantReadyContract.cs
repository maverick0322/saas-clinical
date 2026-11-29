using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace Clinical.Application.Features.Tenants.EnsureClinicalTenantReady;

/// <summary>
/// Parsed CloudNativePG infrastructure reference in canonical <c>{namespace}/{cluster-name}@{cluster-uid}</c> format.
/// </summary>
public sealed partial class InfrastructureResourceReference
{
    public const int MaxLength = 128;

    private InfrastructureResourceReference(
        string @namespace,
        string clusterName,
        string clusterUid,
        string rawValue)
    {
        Namespace = @namespace;
        ClusterName = clusterName;
        ClusterUid = clusterUid;
        RawValue = rawValue;
    }

    public string Namespace { get; }

    public string ClusterName { get; }

    public string ClusterUid { get; }

    public string RawValue { get; }

    public bool MatchesTenantCluster(Guid tenantId) =>
        tenantId != Guid.Empty
        && string.Equals(ClusterName, $"pg-{tenantId:N}", StringComparison.Ordinal);

    public static bool TryParse(
        string? raw,
        [NotNullWhen(true)] out InfrastructureResourceReference? parsed)
    {
        parsed = null;
        if (!IsValidRawStructure(raw) || !TrySplitSegments(raw!, out var ns, out var clusterName, out var clusterUid))
        {
            return false;
        }

        if (!IsValidDns1123Label(ns) || !IsValidDns1123Label(clusterName) || !IsValidUidSegment(clusterUid))
        {
            return false;
        }

        parsed = new InfrastructureResourceReference(ns, clusterName, clusterUid, raw!);
        return true;
    }

    private static bool IsValidRawStructure(string? raw) =>
        !string.IsNullOrWhiteSpace(raw)
        && string.Equals(raw, raw.Trim(), StringComparison.Ordinal)
        && raw.Length <= MaxLength
        && !raw.Any(static ch => char.IsControl(ch) || char.IsWhiteSpace(ch));

    private static bool TrySplitSegments(
        string raw,
        out string @namespace,
        out string clusterName,
        out string clusterUid)
    {
        @namespace = string.Empty;
        clusterName = string.Empty;
        clusterUid = string.Empty;

        var slashIndex = raw.IndexOf('/', StringComparison.Ordinal);
        if (slashIndex <= 0)
        {
            return false;
        }

        var atIndex = raw.IndexOf('@', slashIndex + 1);
        if (atIndex <= slashIndex + 1 || atIndex >= raw.Length - 1)
        {
            return false;
        }

        @namespace = raw[..slashIndex];
        clusterName = raw[(slashIndex + 1)..atIndex];
        clusterUid = raw[(atIndex + 1)..];
        return true;
    }

    public static bool IsValidDns1123Label(string value) =>
        !string.IsNullOrEmpty(value) && Dns1123LabelRegex().IsMatch(value);

    private static bool IsValidUidSegment(string value) =>
        !string.IsNullOrEmpty(value) && !value.Any(static ch => ch is '/' or '@');

    [GeneratedRegex("^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$", RegexOptions.CultureInvariant)]
    private static partial Regex Dns1123LabelRegex();
}

public sealed record EnsureClinicalTenantReadyCommand(
    Guid TenantId,
    Guid OperationId,
    string ProvisioningRequestId,
    string InfrastructureResourceRef,
    uint EncryptionKeyVersion,
    byte[] EncryptionKeyFingerprint);

public sealed record ValidatedTenantPreparationRequest(
    Guid TenantId,
    Guid OperationId,
    string ProvisioningRequestId,
    InfrastructureResourceReference InfrastructureRef,
    uint EncryptionKeyVersion,
    byte[] EncryptionKeyFingerprint);

public sealed record EnsureClinicalTenantReadyResult(
    Guid TenantId,
    Guid OperationId,
    string ProvisioningRequestId,
    string InfrastructureResourceRef,
    string MigrationVersion,
    uint EncryptionKeyVersion,
    byte[] EncryptionKeyFingerprint);

public interface IClinicalTenantPreparer
{
    Task<EnsureClinicalTenantReadyResult> EnsureReadyAsync(
        ValidatedTenantPreparationRequest request,
        CancellationToken cancellationToken);
}
