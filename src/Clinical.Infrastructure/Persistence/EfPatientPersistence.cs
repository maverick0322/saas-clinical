using Clinical.Application.Authorization;
using Clinical.Application.Common;
using Clinical.Domain.ClinicalRecords;
using Clinical.Domain.Common;
using Clinical.Domain.Patients;
using Clinical.Infrastructure.Persistence.Records;
using Clinical.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Clinical.Infrastructure.Persistence;

internal sealed class EfPatientPersistence(
    TenantDatabaseSessionFactory sessionFactory,
    ClinicalFieldProtector fieldProtector,
    ILogger<EfPatientPersistence> logger) : IPatientPersistence
{
    public async Task<(Patient Patient, ClinicalRecord ClinicalRecord)> RegisterWithClinicalRecordAsync(
        TenantExecutionContext context,
        Func<string, (Patient Patient, ClinicalRecord ClinicalRecord)> factory,
        CancellationToken cancellationToken,
        ClinicalAuditEvent? auditEvent = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(factory);

        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            context.TenantId,
            "register patient and clinical record",
            "A concurrent write conflict occurred while registering the patient.",
            "Failed to persist patient and clinical record.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(context.TenantId, ct);
                var writeKey = session.KeyScope.GetWriteKey();
                return await ClinicalTransactionExecutor.ExecuteWriteTransactionAsync(
                    session.DbContext,
                    context.TenantId,
                    "register patient and clinical record",
                    "A concurrent write conflict occurred while registering the patient.",
                    "Failed to persist patient and clinical record.",
                    logger,
                    async txCt =>
                    {
                        var nextSeqValue = await session.DbContext.Database
                            .SqlQueryRaw<long>($"SELECT nextval('{ClinicalDbContext.SchemaName}.{ClinicalDbContext.PatientCodeSequenceName}') AS \"Value\"")
                            .SingleAsync(txCt);

                        var patientCode = PatientCode.Format(nextSeqValue);
                        var (patient, clinicalRecord) = factory(patientCode);

                        var patientRow = EncryptPatientForInsert(context.TenantId, writeKey, patient);
                        var recordRow = new ClinicalRecordRow
                        {
                            Id = clinicalRecord.Id,
                            PatientId = clinicalRecord.PatientId,
                            CreatedAtUtc = clinicalRecord.CreatedAt,
                            CreatedBy = clinicalRecord.CreatedBy
                        };

                        session.DbContext.Patients.Add(patientRow);
                        session.DbContext.ClinicalRecords.Add(recordRow);
                        if (auditEvent is not null)
                        {
                            session.DbContext.ClinicalAuditEvents.Add(EfClinicalAuditWriter.ToRow(auditEvent));
                        }

                        await session.DbContext.SaveChangesAsync(txCt);

                        return (patient, clinicalRecord);
                    },
                    ct);
            },
            cancellationToken);
    }

    public async Task<PatientRecordLookup?> GetByIdAsync(
        TenantExecutionContext context,
        Guid patientId,
        CancellationToken cancellationToken,
        ClinicalPatientAccessScope? accessScope = null)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (accessScope is { AllowAllTenantPatients: false } && accessScope.AllowedSpecialistIds.Count == 0)
        {
            return null;
        }

        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            context.TenantId,
            "get patient by id",
            "Patient read encountered a concurrency conflict.",
            "Failed to retrieve patient.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(context.TenantId, ct);

                var query =
                    from p in session.DbContext.Patients.AsNoTracking()
                    join r in session.DbContext.ClinicalRecords.AsNoTracking() on p.Id equals r.PatientId
                    where p.Id == patientId
                    select new { Patient = p, ClinicalRecordId = r.Id };

                if (accessScope is { AllowAllTenantPatients: false })
                {
                    var allowedIds = accessScope.AllowedSpecialistIds.ToArray();
                    query = query.Where(x =>
                        session.DbContext.PrimarySpecialistAssignments.Any(
                            a => a.ClinicalRecordId == x.ClinicalRecordId
                                && a.EndedAtUtc == null
                                && allowedIds.Contains(a.SpecialistAccountId))
                        || session.DbContext.TreatingSpecialistAssignments.Any(
                            t => t.ClinicalRecordId == x.ClinicalRecordId
                                && t.EndedAtUtc == null
                                && allowedIds.Contains(t.SpecialistAccountId)));
                }

                var joined = await query.SingleOrDefaultAsync(ct);

                if (joined is null)
                {
                    return null;
                }

                var patient = DecryptPatientRow(context.TenantId, session.KeyScope, joined.Patient);
                return new PatientRecordLookup(patient, joined.ClinicalRecordId);
            },
            cancellationToken);
    }

    public async Task<PatientRecordLookup?> GetByCodeAsync(
        TenantExecutionContext context,
        string patientCode,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            context.TenantId,
            "get patient by code",
            "Patient read encountered a concurrency conflict.",
            "Failed to retrieve patient.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(context.TenantId, ct);

                var joined = await (
                    from p in session.DbContext.Patients.AsNoTracking()
                    join r in session.DbContext.ClinicalRecords.AsNoTracking() on p.Id equals r.PatientId
                    where p.PatientCode == patientCode
                    select new { Patient = p, ClinicalRecordId = r.Id })
                    .SingleOrDefaultAsync(ct);

                if (joined is null)
                {
                    return null;
                }

                var patient = DecryptPatientRow(context.TenantId, session.KeyScope, joined.Patient);
                return new PatientRecordLookup(patient, joined.ClinicalRecordId);
            },
            cancellationToken);
    }

    public async Task<PatientSearchPage> SearchAsync(
        TenantExecutionContext context,
        PatientSearchCriteria criteria,
        CancellationToken cancellationToken,
        ClinicalPatientAccessScope? accessScope = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(criteria);

        if (accessScope is { AllowAllTenantPatients: false } && accessScope.AllowedSpecialistIds.Count == 0)
        {
            return new PatientSearchPage([], 0, criteria.Page, criteria.PageSize);
        }

        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            context.TenantId,
            "search patients",
            "Patient search encountered a concurrency conflict.",
            "Failed to search patients.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(context.TenantId, ct);

                var query =
                    from p in session.DbContext.Patients.AsNoTracking()
                    join r in session.DbContext.ClinicalRecords.AsNoTracking() on p.Id equals r.PatientId
                    select new
                    {
                        p.Id,
                        ClinicalRecordId = r.Id,
                        p.PatientCode,
                        p.GivenNames,
                        p.FirstSurname,
                        p.SecondSurname,
                        p.SearchName,
                        p.BirthDateCipher
                    };

                if (accessScope is { AllowAllTenantPatients: false })
                {
                    var allowedIds = accessScope.AllowedSpecialistIds.ToArray();
                    query = query.Where(x =>
                        session.DbContext.PrimarySpecialistAssignments.Any(
                            a => a.ClinicalRecordId == x.ClinicalRecordId
                                && a.EndedAtUtc == null
                                && allowedIds.Contains(a.SpecialistAccountId))
                        || session.DbContext.TreatingSpecialistAssignments.Any(
                            t => t.ClinicalRecordId == x.ClinicalRecordId
                                && t.EndedAtUtc == null
                                && allowedIds.Contains(t.SpecialistAccountId)));
                }

                if (!string.IsNullOrWhiteSpace(criteria.ExactPatientCode))
                {
                    query = query.Where(x => x.PatientCode == criteria.ExactPatientCode);
                }
                else
                {
                    foreach (var token in criteria.NameTokens)
                    {
                        var pattern = $"%{EscapeLikePattern(token)}%";
                        query = query.Where(x => EF.Functions.Like(x.SearchName, pattern, @"\"));
                    }
                }

                var totalCount = await query.CountAsync(ct);
                var skip = (criteria.Page - 1) * criteria.PageSize;

                var rows = await query
                    .OrderBy(x => x.SearchName)
                    .ThenBy(x => x.PatientCode)
                    .Skip(skip)
                    .Take(criteria.PageSize)
                    .ToListAsync(ct);

                var items = new List<PatientSearchItem>(rows.Count);
                foreach (var row in rows)
                {
                    var birthDate = fieldProtector.DecryptRequired(
                        context.TenantId,
                        session.KeyScope,
                        ClinicalEncryptedFields.PatientRecordType,
                        row.Id,
                        ClinicalEncryptedFields.Patient.BirthDate,
                        row.BirthDateCipher,
                        ClinicalFieldSerializer.DeserializeDateOnly);

                    var fullName = NameNormalizer.BuildFullName(row.GivenNames, row.FirstSurname, row.SecondSurname);
                    items.Add(new PatientSearchItem(row.Id, row.ClinicalRecordId, row.PatientCode, fullName, birthDate.Year));
                }

                return new PatientSearchPage(items, totalCount, criteria.Page, criteria.PageSize);
            },
            cancellationToken);
    }

    public async Task<DuplicateCandidatesPage> FindCandidatesBySearchNameAsync(
        TenantExecutionContext context,
        string normalizedSearchName,
        int maxCandidates,
        CancellationToken cancellationToken,
        ClinicalPatientAccessScope? accessScope = null)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (accessScope is { AllowAllTenantPatients: false } && accessScope.AllowedSpecialistIds.Count == 0)
        {
            return new DuplicateCandidatesPage([], false);
        }

        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            context.TenantId,
            "find duplicate patient candidates",
            "Duplicate candidate lookup encountered a concurrency conflict.",
            "Failed to find duplicate patient candidates.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(context.TenantId, ct);

                var query =
                    from p in session.DbContext.Patients.AsNoTracking()
                    join r in session.DbContext.ClinicalRecords.AsNoTracking() on p.Id equals r.PatientId
                    where p.SearchName == normalizedSearchName
                    select new
                    {
                        p.Id,
                        ClinicalRecordId = r.Id,
                        p.PatientCode,
                        p.GivenNames,
                        p.FirstSurname,
                        p.SecondSurname,
                        p.BirthDateCipher
                    };

                if (accessScope is { AllowAllTenantPatients: false })
                {
                    var allowedIds = accessScope.AllowedSpecialistIds.ToArray();
                    query = query.Where(x =>
                        session.DbContext.PrimarySpecialistAssignments.Any(
                            a => a.ClinicalRecordId == x.ClinicalRecordId
                                && a.EndedAtUtc == null
                                && allowedIds.Contains(a.SpecialistAccountId))
                        || session.DbContext.TreatingSpecialistAssignments.Any(
                            t => t.ClinicalRecordId == x.ClinicalRecordId
                                && t.EndedAtUtc == null
                                && allowedIds.Contains(t.SpecialistAccountId)));
                }

                var rows = await query
                    .OrderBy(x => x.PatientCode)
                    .Take(maxCandidates + 1)
                    .ToListAsync(ct);

                var isInconclusive = rows.Count > maxCandidates;
                var boundedRows = isInconclusive ? rows.Take(maxCandidates).ToList() : rows;
                var snapshots = new List<DuplicateCandidateSnapshot>(boundedRows.Count);

                foreach (var row in boundedRows)
                {
                    var birthDate = fieldProtector.DecryptRequired(
                        context.TenantId,
                        session.KeyScope,
                        ClinicalEncryptedFields.PatientRecordType,
                        row.Id,
                        ClinicalEncryptedFields.Patient.BirthDate,
                        row.BirthDateCipher,
                        ClinicalFieldSerializer.DeserializeDateOnly);

                    var fullName = NameNormalizer.BuildFullName(row.GivenNames, row.FirstSurname, row.SecondSurname);
                    snapshots.Add(new DuplicateCandidateSnapshot(row.Id, row.ClinicalRecordId, row.PatientCode, fullName, birthDate));
                }

                return new DuplicateCandidatesPage(snapshots, isInconclusive);
            },
            cancellationToken);
    }

    public async Task<PatientRecordLookup> UpdateAdministrativeAsync(
        TenantExecutionContext context,
        Guid patientId,
        Guid expectedConcurrencyStamp,
        Action<Patient> applyUpdate,
        CancellationToken cancellationToken,
        ClinicalAuditEvent? auditEvent = null,
        ClinicalPatientAccessScope? accessScope = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(applyUpdate);

        if (accessScope is { AllowAllTenantPatients: false } && accessScope.AllowedSpecialistIds.Count == 0)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.NotFound,
                "The requested clinical resource was not found.",
                "CLINICAL_RESOURCE_NOT_FOUND");
        }

        return await ClinicalTransactionExecutor.ExecuteOperationAsync(
            context.TenantId,
            "update patient administrative data",
            "Patient administrative data was modified concurrently.",
            "Failed to update patient administrative data.",
            logger,
            async ct =>
            {
                await using var session = await sessionFactory.OpenVerifiedSessionAsync(context.TenantId, ct);
                var writeKey = session.KeyScope.GetWriteKey();

                return await ClinicalTransactionExecutor.ExecuteWriteTransactionAsync(
                    session.DbContext,
                    context.TenantId,
                    "update patient administrative data",
                    "Patient administrative data was modified concurrently.",
                    "Failed to update patient administrative data.",
                    logger,
                    async txCt =>
                    {
                        var clinicalRecordId = await session.DbContext.ClinicalRecords
                            .FromSqlInterpolated($"SELECT * FROM clinical.clinical_records WHERE patient_id = {patientId} FOR UPDATE")
                            .Select(r => r.Id)
                            .SingleOrDefaultAsync(txCt);

                        if (clinicalRecordId == Guid.Empty)
                        {
                            throw new ClinicalApplicationException(
                                ClinicalErrorCode.NotFound,
                                "The requested clinical resource was not found.",
                                "CLINICAL_RESOURCE_NOT_FOUND");
                        }

                        if (accessScope is { AllowAllTenantPatients: false })
                        {
                            await ClinicalAccessScopeQueries.EnsureClinicalRecordAccessAsync(
                                session.DbContext,
                                clinicalRecordId,
                                accessScope,
                                txCt);
                        }

                        var row = await session.DbContext.Patients
                            .SingleOrDefaultAsync(x => x.Id == patientId, txCt);

                        if (row is null)
                        {
                            throw new ClinicalApplicationException(
                                ClinicalErrorCode.NotFound,
                                "The requested clinical resource was not found.",
                                "CLINICAL_RESOURCE_NOT_FOUND");
                        }

                        if (row.ConcurrencyStamp != expectedConcurrencyStamp)
                        {
                            throw new ClinicalApplicationException(
                                ClinicalErrorCode.ConcurrencyConflict,
                                "Patient administrative data was modified concurrently.");
                        }

                        var previous = DecryptPatientRow(context.TenantId, session.KeyScope, row);
                        var updated = DecryptPatientRow(context.TenantId, session.KeyScope, row);
                        applyUpdate(updated);

                        session.DbContext.Entry(row).Property(x => x.ConcurrencyStamp).OriginalValue = expectedConcurrencyStamp;
                        ApplyUpdatedPatientFields(context.TenantId, writeKey, previous, updated, row);
                        if (auditEvent is not null)
                        {
                            session.DbContext.ClinicalAuditEvents.Add(EfClinicalAuditWriter.ToRow(auditEvent));
                        }

                        await session.DbContext.SaveChangesAsync(txCt);
                        return new PatientRecordLookup(updated, clinicalRecordId);
                    },
                    ct);
            },
            cancellationToken);
    }

    private PatientRow EncryptPatientForInsert(Guid tenantId, TenantKeyMaterial writeKey, Patient patient)
    {
        var rowId = patient.Id;
        const string rt = ClinicalEncryptedFields.PatientRecordType;

        return new PatientRow
        {
            Id = rowId,
            PatientCode = patient.PatientCode,
            GivenNames = patient.GivenNames,
            FirstSurname = patient.FirstSurname,
            SecondSurname = patient.SecondSurname,
            SearchName = patient.SearchName,
            BirthDateCipher = fieldProtector.EncryptRequired(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.BirthDate, patient.BirthDate, ClinicalFieldSerializer.SerializeDateOnly),
            CurpCipher = fieldProtector.EncryptOptional(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.Curp, patient.Curp, ClinicalFieldSerializer.SerializeUtf8),
            SexCipher = fieldProtector.EncryptOptionalValue(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.Sex, patient.Sex, ClinicalFieldSerializer.SerializeSex),
            GenderCipher = fieldProtector.EncryptOptional(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.Gender, patient.Gender, ClinicalFieldSerializer.SerializeUtf8),
            MaritalStatusCipher = fieldProtector.EncryptOptionalValue(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.MaritalStatus, patient.MaritalStatus, ClinicalFieldSerializer.SerializeMaritalStatus),
            OccupationCipher = fieldProtector.EncryptOptional(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.Occupation, patient.Occupation, ClinicalFieldSerializer.SerializeUtf8),
            PhoneCipher = fieldProtector.EncryptOptional(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.Phone, patient.Phone, ClinicalFieldSerializer.SerializeUtf8),
            EmailCipher = fieldProtector.EncryptOptional(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.Email, patient.Email, ClinicalFieldSerializer.SerializeUtf8),
            AddressCipher = fieldProtector.EncryptOptional(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.Address, patient.Address, ClinicalFieldSerializer.SerializeAddress),
            EmergencyContactCipher = fieldProtector.EncryptOptional(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.EmergencyContact, patient.EmergencyContact, ClinicalFieldSerializer.SerializeEmergencyContact),
            CreatedAtUtc = patient.CreatedAt,
            CreatedBy = patient.CreatedBy,
            UpdatedAtUtc = patient.UpdatedAt,
            UpdatedBy = patient.UpdatedBy,
            ConcurrencyStamp = patient.ConcurrencyStamp
        };
    }

    private void ApplyUpdatedPatientFields(
        Guid tenantId,
        TenantKeyMaterial writeKey,
        Patient previous,
        Patient updated,
        PatientRow row)
    {
        var rowId = updated.Id;
        const string rt = ClinicalEncryptedFields.PatientRecordType;

        row.GivenNames = updated.GivenNames;
        row.FirstSurname = updated.FirstSurname;
        row.SecondSurname = updated.SecondSurname;
        row.SearchName = updated.SearchName;

        row.BirthDateCipher = fieldProtector.EncryptIfChanged(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.BirthDate, previous.BirthDate, updated.BirthDate, row.BirthDateCipher, ClinicalFieldSerializer.SerializeDateOnly);
        row.CurpCipher = fieldProtector.EncryptOptionalIfChanged(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.Curp, previous.Curp, updated.Curp, row.CurpCipher, ClinicalFieldSerializer.SerializeUtf8, StringComparer.Ordinal);
        row.SexCipher = fieldProtector.EncryptOptionalValueIfChanged(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.Sex, previous.Sex, updated.Sex, row.SexCipher, ClinicalFieldSerializer.SerializeSex);
        row.GenderCipher = fieldProtector.EncryptOptionalIfChanged(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.Gender, previous.Gender, updated.Gender, row.GenderCipher, ClinicalFieldSerializer.SerializeUtf8, StringComparer.Ordinal);
        row.MaritalStatusCipher = fieldProtector.EncryptOptionalValueIfChanged(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.MaritalStatus, previous.MaritalStatus, updated.MaritalStatus, row.MaritalStatusCipher, ClinicalFieldSerializer.SerializeMaritalStatus);
        row.OccupationCipher = fieldProtector.EncryptOptionalIfChanged(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.Occupation, previous.Occupation, updated.Occupation, row.OccupationCipher, ClinicalFieldSerializer.SerializeUtf8, StringComparer.Ordinal);
        row.PhoneCipher = fieldProtector.EncryptOptionalIfChanged(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.Phone, previous.Phone, updated.Phone, row.PhoneCipher, ClinicalFieldSerializer.SerializeUtf8, StringComparer.Ordinal);
        row.EmailCipher = fieldProtector.EncryptOptionalIfChanged(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.Email, previous.Email, updated.Email, row.EmailCipher, ClinicalFieldSerializer.SerializeUtf8, StringComparer.Ordinal);
        row.AddressCipher = fieldProtector.EncryptOptionalIfChanged(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.Address, previous.Address, updated.Address, row.AddressCipher, ClinicalFieldSerializer.SerializeAddress);
        row.EmergencyContactCipher = fieldProtector.EncryptOptionalIfChanged(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.EmergencyContact, previous.EmergencyContact, updated.EmergencyContact, row.EmergencyContactCipher, ClinicalFieldSerializer.SerializeEmergencyContact);

        row.UpdatedAtUtc = updated.UpdatedAt;
        row.UpdatedBy = updated.UpdatedBy;
        row.ConcurrencyStamp = updated.ConcurrencyStamp;
    }

    private Patient DecryptPatientRow(Guid tenantId, TenantKeyScope keyScope, PatientRow row)
    {
        var rowId = row.Id;
        const string rt = ClinicalEncryptedFields.PatientRecordType;

        var birthDate = fieldProtector.DecryptRequired(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.Patient.BirthDate, row.BirthDateCipher, ClinicalFieldSerializer.DeserializeDateOnly);
        var curp = fieldProtector.DecryptOptional(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.Patient.Curp, row.CurpCipher, ClinicalFieldSerializer.DeserializeUtf8);
        var sex = fieldProtector.DecryptOptionalValue(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.Patient.Sex, row.SexCipher, ClinicalFieldSerializer.DeserializeSex);
        var gender = fieldProtector.DecryptOptional(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.Patient.Gender, row.GenderCipher, ClinicalFieldSerializer.DeserializeUtf8);
        var maritalStatus = fieldProtector.DecryptOptionalValue(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.Patient.MaritalStatus, row.MaritalStatusCipher, ClinicalFieldSerializer.DeserializeMaritalStatus);
        var occupation = fieldProtector.DecryptOptional(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.Patient.Occupation, row.OccupationCipher, ClinicalFieldSerializer.DeserializeUtf8);
        var phone = fieldProtector.DecryptOptional(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.Patient.Phone, row.PhoneCipher, ClinicalFieldSerializer.DeserializeUtf8);
        var email = fieldProtector.DecryptOptional(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.Patient.Email, row.EmailCipher, ClinicalFieldSerializer.DeserializeUtf8);
        var address = fieldProtector.DecryptOptional(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.Patient.Address, row.AddressCipher, ClinicalFieldSerializer.DeserializeAddress);
        var emergencyContact = fieldProtector.DecryptOptional(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.Patient.EmergencyContact, row.EmergencyContactCipher, ClinicalFieldSerializer.DeserializeEmergencyContact);

        return Patient.Rehydrate(
            row.Id,
            row.PatientCode,
            row.GivenNames,
            row.FirstSurname,
            row.SecondSurname,
            birthDate,
            curp,
            sex,
            gender,
            maritalStatus,
            occupation,
            phone,
            email,
            address,
            emergencyContact,
            row.CreatedAtUtc,
            row.CreatedBy,
            row.UpdatedAtUtc,
            row.UpdatedBy,
            row.ConcurrencyStamp);
    }

    private static string EscapeLikePattern(string token) =>
        token
            .Replace(@"\", @"\\", StringComparison.Ordinal)
            .Replace("%", @"\%", StringComparison.Ordinal)
            .Replace("_", @"\_", StringComparison.Ordinal);
}
