using System.Data;
using Clinical.Application.Authorization;
using Clinical.Application.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace Clinical.Infrastructure.Persistence;

internal sealed class EfClinicalTimelinePersistence(
    TenantDatabaseSessionFactory sessionFactory,
    ILogger<EfClinicalTimelinePersistence> logger) : IClinicalTimelinePersistence
{
    private const string TimelineEventsCte = """
        WITH timeline_events AS (
            SELECT
                e.id AS event_id,
                'ENCOUNTER_STARTED'::text AS event_type,
                e.started_at_utc AS occurred_at_utc,
                e.specialist_account_id AS author_account_id,
                'ClinicalEncounter'::text AS resource_type,
                e.id AS resource_id,
                e.id AS encounter_id
            FROM clinical.clinical_encounters e
            WHERE e.clinical_record_id = @recordId

            UNION ALL

            SELECT
                e.id AS event_id,
                'ENCOUNTER_FINALIZED'::text AS event_type,
                e.ended_at_utc AS occurred_at_utc,
                e.specialist_account_id AS author_account_id,
                'ClinicalEncounter'::text AS resource_type,
                e.id AS resource_id,
                e.id AS encounter_id
            FROM clinical.clinical_encounters e
            WHERE e.clinical_record_id = @recordId
              AND e.status = 'FINALIZADA'
              AND e.ended_at_utc IS NOT NULL

            UNION ALL

            SELECT
                n.id AS event_id,
                'CLINICAL_NOTE_CLOSED'::text AS event_type,
                n.closed_at_utc AS occurred_at_utc,
                n.author_account_id AS author_account_id,
                'ClinicalNote'::text AS resource_type,
                n.id AS resource_id,
                n.encounter_id AS encounter_id
            FROM clinical.clinical_notes n
            INNER JOIN clinical.clinical_encounters e ON e.id = n.encounter_id
            WHERE e.clinical_record_id = @recordId
              AND n.status = 'CERRADA'
              AND n.closed_at_utc IS NOT NULL

            UNION ALL

            SELECT
                a.id AS event_id,
                'CLINICAL_NOTE_ADDENDUM_RECORDED'::text AS event_type,
                a.created_at_utc AS occurred_at_utc,
                a.author_account_id AS author_account_id,
                'ClinicalNoteAddendum'::text AS resource_type,
                n.id AS resource_id,
                n.encounter_id AS encounter_id
            FROM clinical.clinical_note_addenda a
            INNER JOIN clinical.clinical_notes n ON n.id = a.clinical_note_id
            INNER JOIN clinical.clinical_encounters e ON e.id = n.encounter_id
            WHERE e.clinical_record_id = @recordId
              AND n.status = 'CERRADA'

            UNION ALL

            SELECT
                p.id AS event_id,
                'PREPARATION_REVIEWED'::text AS event_type,
                p.reviewed_at_utc AS occurred_at_utc,
                p.reviewed_by_account_id AS author_account_id,
                'PatientPreparation'::text AS resource_type,
                p.id AS resource_id,
                p.encounter_id AS encounter_id
            FROM clinical.patient_preparations p
            WHERE p.clinical_record_id = @recordId
              AND p.status = 'REVISADA'
              AND p.reviewed_at_utc IS NOT NULL
              AND p.reviewed_by_account_id IS NOT NULL

            UNION ALL

            SELECT
                pa.id AS event_id,
                'PREPARATION_ADDENDUM_RECORDED'::text AS event_type,
                pa.created_at_utc AS occurred_at_utc,
                pa.author_account_id AS author_account_id,
                'PatientPreparationAddendum'::text AS resource_type,
                p.id AS resource_id,
                p.encounter_id AS encounter_id
            FROM clinical.patient_preparation_addenda pa
            INNER JOIN clinical.patient_preparations p ON p.id = pa.patient_preparation_id
            WHERE p.clinical_record_id = @recordId
              AND p.status = 'REVISADA'

            UNION ALL

            SELECT
                al.id AS event_id,
                CASE WHEN al.supersedes_id IS NULL THEN 'ALLERGY_RECORDED' ELSE 'ALLERGY_CORRECTED' END::text AS event_type,
                al.recorded_at_utc AS occurred_at_utc,
                al.recorded_by AS author_account_id,
                'Allergy'::text AS resource_type,
                al.id AS resource_id,
                NULL::uuid AS encounter_id
            FROM clinical.allergies al
            WHERE al.clinical_record_id = @recordId

            UNION ALL

            SELECT
                mh.id AS event_id,
                CASE WHEN mh.supersedes_id IS NULL THEN 'MEDICAL_HISTORY_RECORDED' ELSE 'MEDICAL_HISTORY_CORRECTED' END::text AS event_type,
                mh.recorded_at_utc AS occurred_at_utc,
                mh.recorded_by AS author_account_id,
                'MedicalHistoryEntry'::text AS resource_type,
                mh.id AS resource_id,
                NULL::uuid AS encounter_id
            FROM clinical.medical_history_entries mh
            WHERE mh.clinical_record_id = @recordId

            UNION ALL

            SELECT
                bt.id AS event_id,
                'BLOOD_TYPE_CHANGED'::text AS event_type,
                bt.changed_at_utc AS occurred_at_utc,
                bt.changed_by_account_id AS author_account_id,
                'ClinicalHistoryBloodTypeChange'::text AS resource_type,
                bt.id AS resource_id,
                NULL::uuid AS encounter_id
            FROM clinical.clinical_history_blood_type_changes bt
            WHERE bt.clinical_record_id = @recordId

            UNION ALL

            SELECT
                ind.id AS event_id,
                'INDICATION_RECORDED'::text AS event_type,
                ind.created_at_utc AS occurred_at_utc,
                ind.author_account_id AS author_account_id,
                'ClinicalIndication'::text AS resource_type,
                ind.id AS resource_id,
                ind.encounter_id AS encounter_id
            FROM clinical.clinical_indications ind
            INNER JOIN clinical.clinical_encounters e ON e.id = ind.encounter_id
            WHERE e.clinical_record_id = @recordId
        )
        """;

    public async Task<ClinicalTimelinePage?> GetTimelineAsync(
        Guid tenantId,
        Guid clinicalRecordId,
        ClinicalPatientAccessScope accessScope,
        DateTimeOffset? fromUtc,
        DateTimeOffset? toExclusiveUtc,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(accessScope);

        if (!accessScope.AllowAllTenantPatients && accessScope.AllowedSpecialistIds.Count == 0)
        {
            return null;
        }

        return await ClinicalTransactionExecutor.ExecuteOperationAsync<ClinicalTimelinePage?>(
            tenantId,
            "get clinical record timeline",
            "Timeline read encountered a concurrency conflict.",
            "Failed to retrieve clinical record timeline.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(tenantId, ct);
                await using var tx = await session.DbContext.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
                await session.DbContext.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY;", ct);

                if (!await ClinicalAccessScopeQueries.HasClinicalRecordAccessAsync(session.DbContext, clinicalRecordId, accessScope, ct))
                {
                    await tx.CommitAsync(ct);
                    return null;
                }

                var conn = (NpgsqlConnection)session.DbContext.Database.GetDbConnection();
                var dbTx = (NpgsqlTransaction)tx.GetDbTransaction();

                var totalCount = await ExecuteCountAsync(conn, dbTx, clinicalRecordId, fromUtc, toExclusiveUtc, ct);
                var items = await ExecutePageQueryAsync(conn, dbTx, clinicalRecordId, fromUtc, toExclusiveUtc, page, pageSize, ct);

                await tx.CommitAsync(ct);
                return new ClinicalTimelinePage(clinicalRecordId, items, totalCount, page, pageSize);
            },
            cancellationToken);
    }

    private static async Task<int> ExecuteCountAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid clinicalRecordId,
        DateTimeOffset? fromUtc,
        DateTimeOffset? toExclusiveUtc,
        CancellationToken ct)
    {
        const string sql = TimelineEventsCte + """
            SELECT COUNT(*)::int
            FROM timeline_events
            WHERE (@fromUtc IS NULL OR occurred_at_utc >= @fromUtc)
              AND (@toExclusiveUtc IS NULL OR occurred_at_utc < @toExclusiveUtc);
            """;

        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        AddFilterParameters(cmd, clinicalRecordId, fromUtc, toExclusiveUtc);
        var result = await cmd.ExecuteScalarAsync(ct);
        return Convert.ToInt32(result);
    }

    private static async Task<IReadOnlyList<ClinicalTimelineItem>> ExecutePageQueryAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid clinicalRecordId,
        DateTimeOffset? fromUtc,
        DateTimeOffset? toExclusiveUtc,
        int page,
        int pageSize,
        CancellationToken ct)
    {
        const string sql = TimelineEventsCte + """
            SELECT
                event_id,
                event_type,
                occurred_at_utc,
                author_account_id,
                resource_type,
                resource_id,
                encounter_id
            FROM timeline_events
            WHERE (@fromUtc IS NULL OR occurred_at_utc >= @fromUtc)
              AND (@toExclusiveUtc IS NULL OR occurred_at_utc < @toExclusiveUtc)
            ORDER BY occurred_at_utc DESC, event_type ASC, event_id DESC
            LIMIT @pageSize OFFSET @offset;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        AddFilterParameters(cmd, clinicalRecordId, fromUtc, toExclusiveUtc);
        cmd.Parameters.AddWithValue("pageSize", NpgsqlDbType.Integer, pageSize);
        cmd.Parameters.AddWithValue("offset", NpgsqlDbType.Integer, (page - 1) * pageSize);

        var items = new List<ClinicalTimelineItem>(pageSize);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var eventId = reader.GetGuid(0);
            var eventType = reader.GetString(1);
            var occurredAt = reader.GetFieldValue<DateTimeOffset>(2);
            var authorId = reader.GetGuid(3);
            var resourceType = reader.GetString(4);
            var resourceId = reader.GetGuid(5);
            var encounterId = reader.IsDBNull(6) ? (Guid?)null : reader.GetGuid(6);

            items.Add(new ClinicalTimelineItem(
                eventId,
                eventType,
                occurredAt,
                authorId,
                resourceType,
                resourceId,
                encounterId,
                BuildDetailPath(clinicalRecordId, resourceType, resourceId, encounterId)));
        }

        return items;
    }

    private static void AddFilterParameters(
        NpgsqlCommand cmd,
        Guid clinicalRecordId,
        DateTimeOffset? fromUtc,
        DateTimeOffset? toExclusiveUtc)
    {
        cmd.Parameters.AddWithValue("recordId", NpgsqlDbType.Uuid, clinicalRecordId);
        cmd.Parameters.AddWithValue("fromUtc", NpgsqlDbType.TimestampTz, fromUtc.HasValue ? fromUtc.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("toExclusiveUtc", NpgsqlDbType.TimestampTz, toExclusiveUtc.HasValue ? toExclusiveUtc.Value : DBNull.Value);
    }

    private static string BuildDetailPath(
        Guid clinicalRecordId,
        string resourceType,
        Guid resourceId,
        Guid? encounterId) =>
        resourceType switch
        {
            "ClinicalEncounter" => $"/v1/encounters/{resourceId:D}",
            "ClinicalNote" or "ClinicalNoteAddendum" => $"/v1/clinical-notes/{resourceId:D}",
            "PatientPreparation" or "PatientPreparationAddendum" => $"/v1/preparations/{resourceId:D}",
            "ClinicalIndication" when encounterId.HasValue => $"/v1/encounters/{encounterId.Value:D}/indications",
            "Allergy" or "MedicalHistoryEntry" or "ClinicalHistoryBloodTypeChange" => $"/v1/clinical-records/{clinicalRecordId:D}/history",
            _ => $"/v1/clinical-records/{clinicalRecordId:D}"
        };
}
