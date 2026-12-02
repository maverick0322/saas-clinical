using System.Text;
using Clinical.Application.Authorization;
using Clinical.Application.Common;
using Clinical.Domain.Indications;
using Clinical.Infrastructure.Persistence.Records;
using Clinical.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Clinical.Infrastructure.Persistence;

internal sealed class EfClinicalIndicationPersistence(
    TenantDatabaseSessionFactory sessionFactory,
    ClinicalFieldProtector fieldProtector,
    ILogger<EfClinicalIndicationPersistence> logger) : IClinicalIndicationPersistence
{
    private const string ConcurrencyMessage = "Clinical indication encountered a concurrency conflict.";

    public async Task<ClinicalIndication> CreateAsync(
        Guid tenantId,
        Guid encounterId,
        Guid authorAccountId,
        ClinicalPatientAccessScope accessScope,
        ClinicalIndication indication,
        ClinicalAuditEvent auditEvent,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(accessScope);
        ArgumentNullException.ThrowIfNull(indication);
        ArgumentNullException.ThrowIfNull(auditEvent);

        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            tenantId,
            "create clinical indication",
            ConcurrencyMessage,
            "Failed to record clinical indication.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, ct);
                var writeKey = session.KeyScope.GetWriteKey();
                return await ClinicalTransactionExecutor.ExecuteWriteTransactionAsync(
                    session.DbContext,
                    tenantId,
                    "create clinical indication",
                    ConcurrencyMessage,
                    "Failed to record clinical indication.",
                    logger,
                    async txCt =>
                    {
                        var encounter = await session.DbContext.ClinicalEncounters
                            .AsNoTracking()
                            .Where(e => e.Id == encounterId)
                            .Select(e => new { e.Id, e.ClinicalRecordId, e.SpecialistAccountId })
                            .SingleOrDefaultAsync(txCt)
                            ?? throw ClinicalAccessScopeQueries.ResourceNotFound();

                        await ClinicalAccessScopeQueries.LockClinicalRecordByIdAsync(session.DbContext, encounter.ClinicalRecordId, txCt);
                        await ClinicalAccessScopeQueries.EnsureClinicalRecordAccessAsync(session.DbContext, encounter.ClinicalRecordId, accessScope, txCt);

                        if (encounter.SpecialistAccountId != authorAccountId)
                        {
                            throw new ClinicalApplicationException(
                                ClinicalErrorCode.PermissionDenied,
                                "Only the specialist conducting the encounter can record indications.",
                                "CLINICAL_ENCOUNTER_AUTHOR_MISMATCH");
                        }

                        session.DbContext.ClinicalIndications.Add(EncryptForInsert(tenantId, writeKey, indication));
                        session.DbContext.ClinicalAuditEvents.Add(EfClinicalAuditWriter.ToRow(auditEvent));
                        await session.DbContext.SaveChangesAsync(txCt);
                        return indication;
                    },
                    ct);
            },
            cancellationToken);
    }

    public async Task<IReadOnlyList<ClinicalIndication>?> ListByEncounterAsync(
        Guid tenantId,
        Guid encounterId,
        ClinicalPatientAccessScope accessScope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(accessScope);

        return await ClinicalTransactionExecutor.ExecuteOperationAsync<IReadOnlyList<ClinicalIndication>?>(
            tenantId,
            "list clinical indications",
            ConcurrencyMessage,
            "Failed to list clinical indications.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, ct);
                var encounter = await session.DbContext.ClinicalEncounters
                    .AsNoTracking()
                    .Where(e => e.Id == encounterId)
                    .Select(e => new { e.Id, e.ClinicalRecordId })
                    .SingleOrDefaultAsync(ct);

                if (encounter is null
                    || !await ClinicalAccessScopeQueries.HasClinicalRecordAccessAsync(session.DbContext, encounter.ClinicalRecordId, accessScope, ct))
                {
                    return null;
                }

                var rows = await session.DbContext.ClinicalIndications
                    .AsNoTracking()
                    .Where(i => i.EncounterId == encounterId)
                    .OrderBy(i => i.CreatedAtUtc)
                    .ThenBy(i => i.Id)
                    .ToListAsync(ct);

                return rows.Select(r => DecryptRow(tenantId, session.KeyScope, r)).ToArray();
            },
            cancellationToken);
    }

    private ClinicalIndicationRow EncryptForInsert(Guid tenantId, TenantKeyMaterial writeKey, ClinicalIndication ind)
    {
        var rowId = ind.Id;
        const string rt = ClinicalEncryptedFields.ClinicalIndicationRecordType;

        return new ClinicalIndicationRow
        {
            Id = rowId,
            EncounterId = ind.EncounterId,
            AuthorAccountId = ind.AuthorAccountId,
            CategoryCipher = fieldProtector.EncryptRequired(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.ClinicalIndication.Category, ind.Category, SerializeCategory),
            DescriptionCipher = fieldProtector.EncryptRequired(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.ClinicalIndication.Description, ind.Description, ClinicalFieldSerializer.SerializeUtf8),
            CreatedAtUtc = ind.CreatedAtUtc
        };
    }

    private ClinicalIndication DecryptRow(Guid tenantId, TenantKeyScope keyScope, ClinicalIndicationRow row)
    {
        var rowId = row.Id;
        const string rt = ClinicalEncryptedFields.ClinicalIndicationRecordType;

        var category = fieldProtector.DecryptRequired(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.ClinicalIndication.Category, row.CategoryCipher, DeserializeCategory);
        var description = fieldProtector.DecryptRequired(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.ClinicalIndication.Description, row.DescriptionCipher, ClinicalFieldSerializer.DeserializeUtf8);

        return ClinicalIndication.Rehydrate(row.Id, row.EncounterId, row.AuthorAccountId, category, description, row.CreatedAtUtc);
    }

    private static byte[] SerializeCategory(IndicationCategory category) =>
        Encoding.UTF8.GetBytes(((int)category).ToString(System.Globalization.CultureInfo.InvariantCulture));

    private static IndicationCategory DeserializeCategory(byte[] bytes)
    {
        var text = Encoding.UTF8.GetString(bytes);
        if (!int.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var num)
            || !Enum.IsDefined((IndicationCategory)num))
        {
            throw new InvalidOperationException("Decrypted indication category is invalid.");
        }

        return (IndicationCategory)num;
    }
}
