using Clinical.Application.Common;
using Clinical.Domain.ClinicalRecords;
using Clinical.Domain.Common;
using Clinical.Domain.Patients;
using Clinical.Infrastructure.Persistence.Records;
using Clinical.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Clinical.Infrastructure.Persistence;

internal sealed class EfPatientPersistence(
    TenantDatabaseSessionFactory sessionFactory,
    AesGcmFieldEncryptor encryptor,
    ILogger<EfPatientPersistence> logger) : IPatientPersistence
{
    public async Task<(Patient Patient, ClinicalRecord ClinicalRecord)> RegisterWithClinicalRecordAsync(
        TenantExecutionContext context,
        Func<string, (Patient Patient, ClinicalRecord ClinicalRecord)> factory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(factory);

        using var keyScope = sessionFactory.CreateKeyScope(context.TenantId);
        var writeKey = keyScope.GetWriteKey();

        await using var session = await sessionFactory.OpenVerifiedSessionAsync(context.TenantId, cancellationToken);
        await using var transaction = await session.DbContext.Database.BeginTransactionAsync(cancellationToken);

        try
        {
            var nextSeqValue = await session.DbContext.Database
                .SqlQueryRaw<long>($"SELECT nextval('{ClinicalDbContext.SchemaName}.{ClinicalDbContext.PatientCodeSequenceName}') AS \"Value\"")
                .SingleAsync(cancellationToken);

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
            await session.DbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return (patient, clinicalRecord);
        }
        catch (Exception ex) when (ex is ClinicalDomainException or ClinicalApplicationException)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
        catch (DbUpdateException ex)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw TranslateDbUpdateException(ex, context.TenantId, "register patient and clinical record");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await transaction.RollbackAsync(cancellationToken);
            logger.LogError(ex, "Unexpected persistence failure during patient registration for TenantId={TenantId}.", context.TenantId);
            throw new ClinicalApplicationException(ClinicalErrorCode.PersistenceFailure, "Failed to persist patient and clinical record.");
        }
    }

    public async Task<PatientRecordLookup?> GetByIdAsync(
        TenantExecutionContext context,
        Guid patientId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        using var keyScope = sessionFactory.CreateKeyScope(context.TenantId);
        await using var session = await sessionFactory.OpenVerifiedSessionAsync(context.TenantId, cancellationToken);

        var joined = await (
            from p in session.DbContext.Patients.AsNoTracking()
            join r in session.DbContext.ClinicalRecords.AsNoTracking() on p.Id equals r.PatientId
            where p.Id == patientId
            select new { Patient = p, ClinicalRecordId = r.Id })
            .SingleOrDefaultAsync(cancellationToken);

        if (joined is null)
        {
            return null;
        }

        var patient = DecryptPatientRow(context.TenantId, keyScope, joined.Patient);
        return new PatientRecordLookup(patient, joined.ClinicalRecordId);
    }

    public async Task<PatientRecordLookup?> GetByCodeAsync(
        TenantExecutionContext context,
        string patientCode,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        using var keyScope = sessionFactory.CreateKeyScope(context.TenantId);
        await using var session = await sessionFactory.OpenVerifiedSessionAsync(context.TenantId, cancellationToken);

        var joined = await (
            from p in session.DbContext.Patients.AsNoTracking()
            join r in session.DbContext.ClinicalRecords.AsNoTracking() on p.Id equals r.PatientId
            where p.PatientCode == patientCode
            select new { Patient = p, ClinicalRecordId = r.Id })
            .SingleOrDefaultAsync(cancellationToken);

        if (joined is null)
        {
            return null;
        }

        var patient = DecryptPatientRow(context.TenantId, keyScope, joined.Patient);
        return new PatientRecordLookup(patient, joined.ClinicalRecordId);
    }

    public async Task<PatientSearchPage> SearchAsync(
        TenantExecutionContext context,
        PatientSearchCriteria criteria,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(criteria);

        using var keyScope = sessionFactory.CreateKeyScope(context.TenantId);
        await using var session = await sessionFactory.OpenVerifiedSessionAsync(context.TenantId, cancellationToken);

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

        var totalCount = await query.CountAsync(cancellationToken);
        var skip = (criteria.Page - 1) * criteria.PageSize;

        var rows = await query
            .OrderBy(x => x.SearchName)
            .ThenBy(x => x.PatientCode)
            .Skip(skip)
            .Take(criteria.PageSize)
            .ToListAsync(cancellationToken);

        var items = new List<PatientSearchItem>(rows.Count);
        foreach (var row in rows)
        {
            var birthDate = DecryptRequired(
                context.TenantId,
                keyScope,
                ClinicalEncryptedFields.PatientRecordType,
                row.Id,
                ClinicalEncryptedFields.Patient.BirthDate,
                row.BirthDateCipher,
                ClinicalFieldSerializer.DeserializeDateOnly);

            var fullName = NameNormalizer.BuildFullName(row.GivenNames, row.FirstSurname, row.SecondSurname);
            items.Add(new PatientSearchItem(row.Id, row.ClinicalRecordId, row.PatientCode, fullName, birthDate.Year));
        }

        return new PatientSearchPage(items, totalCount, criteria.Page, criteria.PageSize);
    }

    public async Task<DuplicateCandidatesPage> FindCandidatesBySearchNameAsync(
        TenantExecutionContext context,
        string normalizedSearchName,
        int maxCandidates,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        using var keyScope = sessionFactory.CreateKeyScope(context.TenantId);
        await using var session = await sessionFactory.OpenVerifiedSessionAsync(context.TenantId, cancellationToken);

        var rows = await (
            from p in session.DbContext.Patients.AsNoTracking()
            join r in session.DbContext.ClinicalRecords.AsNoTracking() on p.Id equals r.PatientId
            where p.SearchName == normalizedSearchName
            orderby p.PatientCode
            select new
            {
                p.Id,
                ClinicalRecordId = r.Id,
                p.PatientCode,
                p.GivenNames,
                p.FirstSurname,
                p.SecondSurname,
                p.BirthDateCipher
            })
            .Take(maxCandidates + 1)
            .ToListAsync(cancellationToken);

        var isInconclusive = rows.Count > maxCandidates;
        var boundedRows = isInconclusive ? rows.Take(maxCandidates).ToList() : rows;
        var snapshots = new List<DuplicateCandidateSnapshot>(boundedRows.Count);

        foreach (var row in boundedRows)
        {
            var birthDate = DecryptRequired(
                context.TenantId,
                keyScope,
                ClinicalEncryptedFields.PatientRecordType,
                row.Id,
                ClinicalEncryptedFields.Patient.BirthDate,
                row.BirthDateCipher,
                ClinicalFieldSerializer.DeserializeDateOnly);

            var fullName = NameNormalizer.BuildFullName(row.GivenNames, row.FirstSurname, row.SecondSurname);
            snapshots.Add(new DuplicateCandidateSnapshot(row.Id, row.ClinicalRecordId, row.PatientCode, fullName, birthDate));
        }

        return new DuplicateCandidatesPage(snapshots, isInconclusive);
    }

    public async Task<PatientRecordLookup> UpdateAdministrativeAsync(
        TenantExecutionContext context,
        Guid patientId,
        Guid expectedConcurrencyStamp,
        Action<Patient> applyUpdate,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(applyUpdate);

        using var keyScope = sessionFactory.CreateKeyScope(context.TenantId);
        var writeKey = keyScope.GetWriteKey();

        await using var session = await sessionFactory.OpenVerifiedSessionAsync(context.TenantId, cancellationToken);

        var row = await session.DbContext.Patients
            .SingleOrDefaultAsync(x => x.Id == patientId, cancellationToken);

        if (row is null)
        {
            throw new ClinicalApplicationException(ClinicalErrorCode.NotFound, "Patient was not found.");
        }

        var clinicalRecordId = await session.DbContext.ClinicalRecords
            .AsNoTracking()
            .Where(r => r.PatientId == patientId)
            .Select(r => r.Id)
            .SingleAsync(cancellationToken);

        if (row.ConcurrencyStamp != expectedConcurrencyStamp)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.ConcurrencyConflict,
                "Patient administrative data was modified concurrently.");
        }

        var previous = DecryptPatientRow(context.TenantId, keyScope, row);
        var updated = DecryptPatientRow(context.TenantId, keyScope, row);
        applyUpdate(updated);

        session.DbContext.Entry(row).Property(x => x.ConcurrencyStamp).OriginalValue = expectedConcurrencyStamp;
        ApplyUpdatedPatientFields(context.TenantId, writeKey, previous, updated, row);

        try
        {
            await session.DbContext.SaveChangesAsync(cancellationToken);
            return new PatientRecordLookup(updated, clinicalRecordId);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.ConcurrencyConflict,
                "Patient administrative data was modified concurrently.");
        }
        catch (DbUpdateException ex)
        {
            throw TranslateDbUpdateException(ex, context.TenantId, "update patient administrative data");
        }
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
            BirthDateCipher = encryptor.Encrypt(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.BirthDate, ClinicalFieldSerializer.SerializeDateOnly(patient.BirthDate)),
            CurpCipher = patient.Curp is null ? null : encryptor.Encrypt(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.Curp, ClinicalFieldSerializer.SerializeUtf8(patient.Curp)),
            SexCipher = patient.Sex is null ? null : encryptor.Encrypt(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.Sex, ClinicalFieldSerializer.SerializeSex(patient.Sex.Value)),
            GenderCipher = patient.Gender is null ? null : encryptor.Encrypt(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.Gender, ClinicalFieldSerializer.SerializeUtf8(patient.Gender)),
            MaritalStatusCipher = patient.MaritalStatus is null ? null : encryptor.Encrypt(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.MaritalStatus, ClinicalFieldSerializer.SerializeMaritalStatus(patient.MaritalStatus.Value)),
            OccupationCipher = patient.Occupation is null ? null : encryptor.Encrypt(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.Occupation, ClinicalFieldSerializer.SerializeUtf8(patient.Occupation)),
            PhoneCipher = patient.Phone is null ? null : encryptor.Encrypt(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.Phone, ClinicalFieldSerializer.SerializeUtf8(patient.Phone)),
            EmailCipher = patient.Email is null ? null : encryptor.Encrypt(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.Email, ClinicalFieldSerializer.SerializeUtf8(patient.Email)),
            AddressCipher = patient.Address is null ? null : encryptor.Encrypt(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.Address, ClinicalFieldSerializer.SerializeAddress(patient.Address)),
            EmergencyContactCipher = patient.EmergencyContact is null ? null : encryptor.Encrypt(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.EmergencyContact, ClinicalFieldSerializer.SerializeEmergencyContact(patient.EmergencyContact)),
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

        if (previous.BirthDate != updated.BirthDate)
        {
            row.BirthDateCipher = encryptor.Encrypt(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.BirthDate, ClinicalFieldSerializer.SerializeDateOnly(updated.BirthDate));
        }

        if (!string.Equals(previous.Curp, updated.Curp, StringComparison.Ordinal))
        {
            row.CurpCipher = updated.Curp is null ? null : encryptor.Encrypt(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.Curp, ClinicalFieldSerializer.SerializeUtf8(updated.Curp));
        }

        if (previous.Sex != updated.Sex)
        {
            row.SexCipher = updated.Sex is null ? null : encryptor.Encrypt(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.Sex, ClinicalFieldSerializer.SerializeSex(updated.Sex.Value));
        }

        if (!string.Equals(previous.Gender, updated.Gender, StringComparison.Ordinal))
        {
            row.GenderCipher = updated.Gender is null ? null : encryptor.Encrypt(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.Gender, ClinicalFieldSerializer.SerializeUtf8(updated.Gender));
        }

        if (previous.MaritalStatus != updated.MaritalStatus)
        {
            row.MaritalStatusCipher = updated.MaritalStatus is null ? null : encryptor.Encrypt(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.MaritalStatus, ClinicalFieldSerializer.SerializeMaritalStatus(updated.MaritalStatus.Value));
        }

        if (!string.Equals(previous.Occupation, updated.Occupation, StringComparison.Ordinal))
        {
            row.OccupationCipher = updated.Occupation is null ? null : encryptor.Encrypt(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.Occupation, ClinicalFieldSerializer.SerializeUtf8(updated.Occupation));
        }

        if (!string.Equals(previous.Phone, updated.Phone, StringComparison.Ordinal))
        {
            row.PhoneCipher = updated.Phone is null ? null : encryptor.Encrypt(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.Phone, ClinicalFieldSerializer.SerializeUtf8(updated.Phone));
        }

        if (!string.Equals(previous.Email, updated.Email, StringComparison.Ordinal))
        {
            row.EmailCipher = updated.Email is null ? null : encryptor.Encrypt(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.Email, ClinicalFieldSerializer.SerializeUtf8(updated.Email));
        }

        if (previous.Address != updated.Address)
        {
            row.AddressCipher = updated.Address is null ? null : encryptor.Encrypt(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.Address, ClinicalFieldSerializer.SerializeAddress(updated.Address));
        }

        if (previous.EmergencyContact != updated.EmergencyContact)
        {
            row.EmergencyContactCipher = updated.EmergencyContact is null ? null : encryptor.Encrypt(writeKey, tenantId, rt, rowId, ClinicalEncryptedFields.Patient.EmergencyContact, ClinicalFieldSerializer.SerializeEmergencyContact(updated.EmergencyContact));
        }

        row.UpdatedAtUtc = updated.UpdatedAt;
        row.UpdatedBy = updated.UpdatedBy;
        row.ConcurrencyStamp = updated.ConcurrencyStamp;
    }

    private Patient DecryptPatientRow(Guid tenantId, TenantKeyScope keyScope, PatientRow row)
    {
        var rowId = row.Id;
        const string rt = ClinicalEncryptedFields.PatientRecordType;

        var birthDate = DecryptRequired(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.Patient.BirthDate, row.BirthDateCipher, ClinicalFieldSerializer.DeserializeDateOnly);
        var curp = DecryptOptional(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.Patient.Curp, row.CurpCipher, ClinicalFieldSerializer.DeserializeUtf8);
        var sex = DecryptOptionalValue(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.Patient.Sex, row.SexCipher, ClinicalFieldSerializer.DeserializeSex);
        var gender = DecryptOptional(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.Patient.Gender, row.GenderCipher, ClinicalFieldSerializer.DeserializeUtf8);
        var maritalStatus = DecryptOptionalValue(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.Patient.MaritalStatus, row.MaritalStatusCipher, ClinicalFieldSerializer.DeserializeMaritalStatus);
        var occupation = DecryptOptional(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.Patient.Occupation, row.OccupationCipher, ClinicalFieldSerializer.DeserializeUtf8);
        var phone = DecryptOptional(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.Patient.Phone, row.PhoneCipher, ClinicalFieldSerializer.DeserializeUtf8);
        var email = DecryptOptional(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.Patient.Email, row.EmailCipher, ClinicalFieldSerializer.DeserializeUtf8);
        var address = DecryptOptional(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.Patient.Address, row.AddressCipher, ClinicalFieldSerializer.DeserializeAddress);
        var emergencyContact = DecryptOptional(tenantId, keyScope, rt, rowId, ClinicalEncryptedFields.Patient.EmergencyContact, row.EmergencyContactCipher, ClinicalFieldSerializer.DeserializeEmergencyContact);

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

    private T DecryptRequired<T>(
        Guid tenantId,
        TenantKeyScope keyScope,
        string recordType,
        Guid rowId,
        string fieldName,
        byte[] cipher,
        Func<byte[], T> deserializer)
    {
        var (_, keyVersion) = encryptor.ReadHeader(cipher);
        var key = keyScope.GetKey(keyVersion);
        var plaintext = encryptor.Decrypt(key, tenantId, recordType, rowId, fieldName, cipher);
        try
        {
            return deserializer(plaintext);
        }
        finally
        {
            Array.Clear(plaintext);
        }
    }

    private T? DecryptOptional<T>(
        Guid tenantId,
        TenantKeyScope keyScope,
        string recordType,
        Guid rowId,
        string fieldName,
        byte[]? cipher,
        Func<byte[], T> deserializer) where T : class =>
        cipher is null ? null : DecryptRequired(tenantId, keyScope, recordType, rowId, fieldName, cipher, deserializer);

    private T? DecryptOptionalValue<T>(
        Guid tenantId,
        TenantKeyScope keyScope,
        string recordType,
        Guid rowId,
        string fieldName,
        byte[]? cipher,
        Func<byte[], T> deserializer) where T : struct =>
        cipher is null ? null : DecryptRequired(tenantId, keyScope, recordType, rowId, fieldName, cipher, deserializer);

    private ClinicalApplicationException TranslateDbUpdateException(
        DbUpdateException ex,
        Guid tenantId,
        string operation)
    {
        if (ex.InnerException is PostgresException pgEx)
        {
            logger.LogWarning(
                "PostgreSQL constraint error during {Operation} for TenantId={TenantId} (SqlState={SqlState}, Constraint={Constraint}).",
                operation,
                tenantId,
                pgEx.SqlState,
                pgEx.ConstraintName ?? "unknown");

            return pgEx.SqlState switch
            {
                PostgresErrorCodes.UniqueViolation => new ClinicalApplicationException(
                    ClinicalErrorCode.ConcurrencyConflict,
                    "A uniqueness or concurrent write conflict occurred."),
                PostgresErrorCodes.ForeignKeyViolation => new ClinicalApplicationException(
                    ClinicalErrorCode.BusinessRuleConflict,
                    "Referenced parent clinical entity does not exist or cannot be removed."),
                PostgresErrorCodes.CheckViolation => new ClinicalApplicationException(
                    ClinicalErrorCode.ValidationFailed,
                    "Persisted entity violated database integrity constraints."),
                _ => new ClinicalApplicationException(
                    ClinicalErrorCode.PersistenceFailure,
                    "Database operation failed.")
            };
        }

        logger.LogWarning("Database update failed during {Operation} for TenantId={TenantId}.", operation, tenantId);
        return new ClinicalApplicationException(ClinicalErrorCode.PersistenceFailure, "Database operation failed.");
    }

    private static string EscapeLikePattern(string token) =>
        token
            .Replace(@"\", @"\\", StringComparison.Ordinal)
            .Replace("%", @"\%", StringComparison.Ordinal)
            .Replace("_", @"\_", StringComparison.Ordinal);
}
