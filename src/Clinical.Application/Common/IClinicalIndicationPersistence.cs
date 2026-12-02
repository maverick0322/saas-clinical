using Clinical.Application.Authorization;
using Clinical.Domain.Indications;

namespace Clinical.Application.Common;

public interface IClinicalIndicationPersistence
{
    Task<ClinicalIndication> CreateAsync(
        Guid tenantId,
        Guid encounterId,
        Guid authorAccountId,
        ClinicalPatientAccessScope accessScope,
        ClinicalIndication indication,
        ClinicalAuditEvent auditEvent,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<ClinicalIndication>?> ListByEncounterAsync(
        Guid tenantId,
        Guid encounterId,
        ClinicalPatientAccessScope accessScope,
        CancellationToken cancellationToken);
}
