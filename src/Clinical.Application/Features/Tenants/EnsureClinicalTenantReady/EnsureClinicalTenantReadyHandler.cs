using System.Security.Cryptography;
using Clinical.Application.Common;

namespace Clinical.Application.Features.Tenants.EnsureClinicalTenantReady;

/// <summary>
/// Validates the provisioning request contract and coordinates idempotent tenant database preparation.
/// Independent from global tenant activation (<c>ACTIVA</c>) and never triggers Identity provisioning.
/// </summary>
public sealed class EnsureClinicalTenantReadyHandler(IClinicalTenantPreparer preparer)
{
    public const int ProvisioningRequestIdMaxLength = 64;
    public const uint InitialSupportedKeyVersion = 1u;
    public const int ExpectedFingerprintBytes = 32;

    public async Task<EnsureClinicalTenantReadyResult> HandleAsync(
        EnsureClinicalTenantReadyCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        cancellationToken.ThrowIfCancellationRequested();

        var validated = ValidateCommand(command);
        var result = await preparer.EnsureReadyAsync(validated, cancellationToken);

        VerifyResultCoherence(validated, result);
        return result;
    }

    private static ValidatedTenantPreparationRequest ValidateCommand(EnsureClinicalTenantReadyCommand command)
    {
        if (command.TenantId == Guid.Empty)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.ValidationFailed,
                "TenantId must be a non-empty UUID.",
                "CLINICAL_INVALID_TENANT_ID");
        }

        if (command.OperationId == Guid.Empty)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.ValidationFailed,
                "OperationId must be a non-empty UUID.",
                "CLINICAL_INVALID_OPERATION_ID");
        }

        var requestId = ValidateProvisioningRequestId(command.ProvisioningRequestId);
        var infraRef = ValidateInfrastructureRef(command.TenantId, command.InfrastructureResourceRef);
        ValidateKeyVersionAndFingerprint(command.EncryptionKeyVersion, command.EncryptionKeyFingerprint);

        return new ValidatedTenantPreparationRequest(
            command.TenantId,
            command.OperationId,
            requestId,
            infraRef,
            command.EncryptionKeyVersion,
            (byte[])command.EncryptionKeyFingerprint.Clone());
    }

    private static string ValidateProvisioningRequestId(string? provisioningRequestId)
    {
        if (string.IsNullOrWhiteSpace(provisioningRequestId)
            || !string.Equals(provisioningRequestId, provisioningRequestId.Trim(), StringComparison.Ordinal)
            || provisioningRequestId.Length > ProvisioningRequestIdMaxLength
            || provisioningRequestId.Any(static ch => char.IsControl(ch) || char.IsWhiteSpace(ch)))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.ValidationFailed,
                "ProvisioningRequestId must be a non-empty bounded identifier without whitespace or control characters.",
                "CLINICAL_INVALID_PROVISIONING_REQUEST_ID");
        }

        return provisioningRequestId;
    }

    private static InfrastructureResourceReference ValidateInfrastructureRef(
        Guid tenantId,
        string? rawInfrastructureRef)
    {
        if (!InfrastructureResourceReference.TryParse(rawInfrastructureRef, out var infraRef))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.ValidationFailed,
                "InfrastructureResourceRef must conform to namespace/cluster-name@cluster-uid format.",
                "CLINICAL_INVALID_INFRASTRUCTURE_REF");
        }

        if (!infraRef.MatchesTenantCluster(tenantId))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.PreconditionFailed,
                "InfrastructureResourceRef cluster name does not belong to the requested tenant.",
                "CLINICAL_INFRASTRUCTURE_TENANT_MISMATCH");
        }

        return infraRef;
    }

    private static void ValidateKeyVersionAndFingerprint(uint keyVersion, byte[]? fingerprint)
    {
        if (keyVersion == 0)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.ValidationFailed,
                "EncryptionKeyVersion must be at least 1.",
                "CLINICAL_INVALID_KEY_VERSION");
        }

        if (keyVersion != InitialSupportedKeyVersion)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.PreconditionFailed,
                "EncryptionKeyVersion is not supported for tenant preparation.",
                "CLINICAL_UNSUPPORTED_KEY_VERSION");
        }

        if (fingerprint is null || fingerprint.Length != ExpectedFingerprintBytes)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.ValidationFailed,
                "EncryptionKeyFingerprint must be exactly 32 bytes (SHA-256).",
                "CLINICAL_INVALID_KEY_FINGERPRINT");
        }
    }

    private static void VerifyResultCoherence(
        ValidatedTenantPreparationRequest expected,
        EnsureClinicalTenantReadyResult result)
    {
        if (result.TenantId != expected.TenantId
            || result.OperationId != expected.OperationId
            || !string.Equals(result.ProvisioningRequestId, expected.ProvisioningRequestId, StringComparison.Ordinal)
            || !string.Equals(result.InfrastructureResourceRef, expected.InfrastructureRef.RawValue, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(result.MigrationVersion)
            || result.EncryptionKeyVersion != expected.EncryptionKeyVersion
            || !HasMatchingFingerprint(result.EncryptionKeyFingerprint, expected.EncryptionKeyFingerprint))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.PersistenceFailure,
                "Tenant preparation completed with incoherent verification evidence.",
                "CLINICAL_PREPARATION_VERIFICATION_FAILED");
        }
    }

    private static bool HasMatchingFingerprint(byte[]? actual, byte[] expected) =>
        actual is not null
        && actual.Length == ExpectedFingerprintBytes
        && expected.Length == ExpectedFingerprintBytes
        && CryptographicOperations.FixedTimeEquals(actual, expected);
}
