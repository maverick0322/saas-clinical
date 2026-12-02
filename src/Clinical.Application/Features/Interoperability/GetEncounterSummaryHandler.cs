using Clinical.Application.Common;

namespace Clinical.Application.Features.Interoperability;

public sealed class GetEncounterSummaryHandler(IClinicalInteroperabilityPersistence persistence)
{
    public async Task<EncounterSummaryInfo?> HandleAsync(
        Guid tenantId,
        Guid encounterId,
        CancellationToken ct)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.ValidationFailed,
                "TenantId cannot be empty.",
                "CLINICAL_INVALID_TENANT_ID");
        }

        if (encounterId == Guid.Empty)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.ValidationFailed,
                "EncounterId cannot be empty.",
                "CLINICAL_INVALID_ENCOUNTER_ID");
        }

        return await persistence.GetEncounterSummaryAsync(tenantId, encounterId, ct);
    }
}
