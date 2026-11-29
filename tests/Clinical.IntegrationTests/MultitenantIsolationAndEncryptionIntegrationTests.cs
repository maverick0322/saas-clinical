using System.Collections.Concurrent;
using System.Text;
using Clinical.Application.Common;
using Clinical.Application.Features.ClinicalHistory.AddAllergy;
using Clinical.Application.Features.ClinicalHistory.AddMedicalHistoryEntry;
using Clinical.Application.Features.ClinicalHistory.GetClinicalHistory;
using Clinical.Application.Features.ClinicalHistory.RecordBloodType;
using Clinical.Application.Features.Patients.GetPatient;
using Clinical.Application.Features.Patients.RegisterPatient;
using Clinical.Application.Features.Patients.SearchPatients;
using Clinical.Domain.ClinicalHistory;
using Clinical.Domain.Patients;
using Clinical.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Xunit;

namespace Clinical.IntegrationTests;

[Collection(MultiTenantPostgreSqlCollection.CollectionName)]
public sealed class MultitenantIsolationAndEncryptionIntegrationTests(MultiTenantPostgreSqlFixture fixture)
{
    private static readonly Guid ActorId = Guid.Parse("66666666-6666-7666-8666-666666666666");

    [Fact]
    public async Task DirectSqlByteaInspection_ConfirmsEncryptedStorageWithoutPlaintext_AndFreshReloadRecoversValues()
    {
        var ct = TestContext.Current.CancellationToken;
        await fixture.ResetClinicalDataAsync(ct);

        const string secretCurp = "XYZW910715MDFRRL08";
        const string secretPhone = "+52 55 9876 5432";
        const string secretEmail = "sensible.paciente@example.test";
        const string secretStreet = "Av. Insurgentes Sur";
        const string secretEmergency = "Contacto Confidencial";
        const string secretAllergen = "Sulfametoxazol";
        const string secretReaction = "Shock anafilactico";
        const string secretEntry = "Apendicectomia 2010";

        Guid patientId;
        Guid recordId;

        using (var provider = fixture.BuildServiceProvider())
        await using (var scope = provider.CreateAsyncScope())
        {
            var register = scope.ServiceProvider.GetRequiredService<RegisterPatientHandler>();
            var recordBlood = scope.ServiceProvider.GetRequiredService<RecordBloodTypeHandler>();
            var addAllergy = scope.ServiceProvider.GetRequiredService<AddAllergyHandler>();
            var addEntry = scope.ServiceProvider.GetRequiredService<AddMedicalHistoryEntryHandler>();
            var ctx = new TenantExecutionContext(fixture.Tenant1Id, ActorId);

            var created = await register.HandleAsync(
                ctx,
                new RegisterPatientCommand(
                    "Beatriz",
                    "Salazar",
                    null,
                    new DateOnly(1991, 7, 15),
                    Curp: secretCurp,
                    Sex: Sex.Female,
                    Gender: "Mujer",
                    MaritalStatus: MaritalStatus.Single,
                    Occupation: "Quimica",
                    Phone: secretPhone,
                    Email: secretEmail,
                    Address: new PatientAddressInput(Street: secretStreet, PostalCode: "03100", Country: "Mexico"),
                    EmergencyContact: new EmergencyContactInput(Name: secretEmergency, Phone: "5512340000")),
                ct);

            patientId = created.PatientId;
            recordId = created.ClinicalRecordId;

            await recordBlood.HandleAsync(ctx, new RecordBloodTypeCommand(recordId, BloodType.BNegative), ct);
            await addAllergy.HandleAsync(
                ctx,
                new AddAllergyCommand(recordId, secretAllergen, secretReaction, AllergySeverity.Severe, ClinicalInformationSource.ProfessionalRecorded),
                ct);
            await addEntry.HandleAsync(
                ctx,
                new AddMedicalHistoryEntryCommand(recordId, MedicalHistoryCategory.Surgical, secretEntry, ClinicalInformationSource.ProfessionalRecorded),
                ct);
        }

        // Direct SQL inspection outside EF Core
        await using (var conn = new NpgsqlConnection(fixture.Tenant1ConnectionString))
        {
            await conn.OpenAsync(ct);
            await using var cmd = new NpgsqlCommand(
                """
                SELECT p.birth_date_cipher, p.curp_cipher, p.phone_cipher, p.email_cipher,
                       p.address_cipher, p.emergency_contact_cipher, h.blood_type_cipher,
                       a.allergen_cipher, a.reaction_cipher, m.description_cipher
                FROM clinical.patients p
                JOIN clinical.clinical_records r ON r.patient_id = p.id
                JOIN clinical.clinical_histories h ON h.clinical_record_id = r.id
                JOIN clinical.allergies a ON a.clinical_record_id = h.clinical_record_id
                JOIN clinical.medical_history_entries m ON m.clinical_record_id = h.clinical_record_id
                WHERE p.id = @patientId;
                """,
                conn);
            cmd.Parameters.AddWithValue("patientId", patientId);

            await using var reader = await cmd.ExecuteReaderAsync(ct);
            Assert.True(await reader.ReadAsync(ct));

            var cipherColumns = Enumerable.Range(0, reader.FieldCount)
                .Select(i => (byte[])reader.GetValue(i))
                .ToArray();

            var forbiddenPlaintexts = new[]
            {
                "1991-07-15", secretCurp, secretPhone, secretEmail, secretStreet,
                secretEmergency, "B-", secretAllergen, secretReaction, secretEntry
            };

            foreach (var cipher in cipherColumns)
            {
                Assert.True(cipher.Length >= AesGcmFieldEncryptor.HeaderSize);
                Assert.Equal(AesGcmFieldEncryptor.CurrentFormatVersion, cipher[0]);

                foreach (var plain in forbiddenPlaintexts)
                {
                    var needle = Encoding.UTF8.GetBytes(plain);
                    Assert.False(ContainsSequence(cipher, needle), $"Plaintext '{plain}' appeared in cipher column.");
                }
            }
        }

        // Fresh provider/scope reloads decrypted values faithfully
        using var freshProvider = fixture.BuildServiceProvider();
        await using var freshScope = freshProvider.CreateAsyncScope();
        var getPatient = freshScope.ServiceProvider.GetRequiredService<GetPatientHandler>();
        var getHistory = freshScope.ServiceProvider.GetRequiredService<GetClinicalHistoryHandler>();
        var freshCtx = new TenantExecutionContext(fixture.Tenant1Id, ActorId);

        var loadedPatient = await getPatient.GetByIdAsync(freshCtx, patientId, ct);
        Assert.NotNull(loadedPatient);
        Assert.Equal(new DateOnly(1991, 7, 15), loadedPatient.BirthDate);
        Assert.Equal(secretCurp, loadedPatient.Curp);
        Assert.Equal(secretPhone, loadedPatient.Phone);
        Assert.Equal(secretEmail, loadedPatient.Email);
        Assert.Equal(secretStreet, loadedPatient.Address?.Street);
        Assert.Equal("03100", loadedPatient.Address?.PostalCode);
        Assert.Equal(secretEmergency, loadedPatient.EmergencyContact?.Name);

        var loadedHistory = await getHistory.HandleAsync(freshCtx, new GetClinicalHistoryQuery(recordId), ct);
        Assert.Equal(BloodType.BNegative, loadedHistory.BloodType);
        Assert.Equal(secretAllergen, Assert.Single(loadedHistory.Allergies).Allergen);
        Assert.Equal(secretEntry, Assert.Single(loadedHistory.MedicalHistoryEntries).Description);
    }

    [Fact]
    public async Task SwappedConnectionAndUninitializedDatabase_AreRejectedWithoutMutatingTenantMetadata()
    {
        var ct = TestContext.Current.CancellationToken;
        await fixture.ResetClinicalDataAsync(ct);

        // Point Tenant1 connection file at Tenant2's PostgreSQL database
        var swappedDir = fixture.BuildSwappedConnectionDirectory(fixture.Tenant1Id, fixture.Tenant2ConnectionString);
        using (var swappedProvider = fixture.BuildServiceProvider(connectionsDirectory: swappedDir))
        await using (var scope = swappedProvider.CreateAsyncScope())
        {
            var register = scope.ServiceProvider.GetRequiredService<RegisterPatientHandler>();
            var search = scope.ServiceProvider.GetRequiredService<SearchPatientsHandler>();
            var getPatient = scope.ServiceProvider.GetRequiredService<GetPatientHandler>();
            var ctx = new TenantExecutionContext(fixture.Tenant1Id, ActorId);

            var regEx = await Assert.ThrowsAsync<ClinicalApplicationException>(() =>
                register.HandleAsync(ctx, new RegisterPatientCommand("Nombre", "Cruzado", null, new DateOnly(1990, 1, 1)), ct));
            Assert.Equal(ClinicalErrorCode.TenantIdentityMismatch, regEx.ErrorCode);

            var searchEx = await Assert.ThrowsAsync<ClinicalApplicationException>(() =>
                search.HandleAsync(ctx, new SearchPatientsQuery("Nombre"), ct));
            Assert.Equal(ClinicalErrorCode.TenantIdentityMismatch, searchEx.ErrorCode);

            var codeEx = await Assert.ThrowsAsync<ClinicalApplicationException>(() =>
                getPatient.GetByCodeAsync(ctx, "PAC-000001", ct));
            Assert.Equal(ClinicalErrorCode.TenantIdentityMismatch, codeEx.ErrorCode);
        }

        // Verify Tenant2 metadata marker was never overwritten
        await using (var db2 = fixture.CreateDbContext(fixture.Tenant2ConnectionString))
        {
            var metadata = await db2.TenantMetadata.SingleAsync(ct);
            Assert.Equal(fixture.Tenant2Id, metadata.TenantId);
        }

        // Non-clinical database name in connection string must fail closed at connection resolver
        var wrongDbConnString = await fixture.CreateUninitializedClinicalDatabaseConnectionAsync(
            fixture.Tenant1Id,
            "clinical_uninit_test",
            ct);
        var uninitTenantId = Guid.NewGuid();
        var wrongDbDir = fixture.BuildSwappedConnectionDirectory(uninitTenantId, wrongDbConnString);

        using (var wrongDbProvider = fixture.BuildServiceProvider(connectionsDirectory: wrongDbDir))
        await using (var scope = wrongDbProvider.CreateAsyncScope())
        {
            var search = scope.ServiceProvider.GetRequiredService<SearchPatientsHandler>();
            var ctx = new TenantExecutionContext(uninitTenantId, ActorId);

            var ex = await Assert.ThrowsAsync<ClinicalApplicationException>(() =>
                search.HandleAsync(ctx, new SearchPatientsQuery("PAC-000001"), ct));
            Assert.Equal(ClinicalErrorCode.TenantConnectionUnavailable, ex.ErrorCode);
        }

        // Database named 'clinical' without tenant_metadata marker must fail closed and never auto-initialize
        await using (var conn = new NpgsqlConnection(fixture.Tenant1ConnectionString))
        {
            await conn.OpenAsync(ct);
            await using var deleteCmd = new NpgsqlCommand("DELETE FROM clinical.tenant_metadata;", conn);
            await deleteCmd.ExecuteNonQueryAsync(ct);
        }

        try
        {
            using var noMarkerProvider = fixture.BuildServiceProvider();
            await using var noMarkerScope = noMarkerProvider.CreateAsyncScope();
            var search = noMarkerScope.ServiceProvider.GetRequiredService<SearchPatientsHandler>();
            var ctx = new TenantExecutionContext(fixture.Tenant1Id, ActorId);

            var ex = await Assert.ThrowsAsync<ClinicalApplicationException>(() =>
                search.HandleAsync(ctx, new SearchPatientsQuery("PAC-000001"), ct));
            Assert.Equal(ClinicalErrorCode.TenantDatabaseNotInitialized, ex.ErrorCode);

            await using var verifyConn = new NpgsqlConnection(fixture.Tenant1ConnectionString);
            await verifyConn.OpenAsync(ct);
            await using var countCmd = new NpgsqlCommand("SELECT COUNT(*) FROM clinical.tenant_metadata;", verifyConn);
            var markerCount = Convert.ToInt32(await countCmd.ExecuteScalarAsync(ct));
            Assert.Equal(0, markerCount);
        }
        finally
        {
            await using var restoreConn = new NpgsqlConnection(fixture.Tenant1ConnectionString);
            await restoreConn.OpenAsync(ct);
            await using var restoreCmd = new NpgsqlCommand(
                """
                INSERT INTO clinical.tenant_metadata (singleton_id, tenant_id, initialized_at_utc)
                VALUES (1, @tenantId, @initializedAtUtc)
                ON CONFLICT (singleton_id) DO NOTHING;
                """,
                restoreConn);
            restoreCmd.Parameters.AddWithValue("tenantId", fixture.Tenant1Id);
            restoreCmd.Parameters.AddWithValue("initializedAtUtc", DateTimeOffset.UtcNow);
            await restoreCmd.ExecuteNonQueryAsync(ct);
        }
    }

    [Fact]
    public async Task CrossTenantIsolation_UnderSameCodesAndConcurrentMixedWorkload_NeverMixesTenantsOrKeys()
    {
        var ct = TestContext.Current.CancellationToken;
        await fixture.ResetClinicalDataAsync(ct);

        using var provider = fixture.BuildServiceProvider();
        using var barrier = new CountdownEvent(8);

        var workers = Enumerable.Range(0, 8).Select(i => Task.Run(async () =>
        {
            var isTenant1 = i % 2 == 0;
            var tenantId = isTenant1 ? fixture.Tenant1Id : fixture.Tenant2Id;
            var surname = isTenant1 ? "Uno" : "Dos";
            var birthDate = isTenant1 ? new DateOnly(1981, 1, 1 + i) : new DateOnly(1992, 2, 1 + i);

            await using var scope = provider.CreateAsyncScope();
            var register = scope.ServiceProvider.GetRequiredService<RegisterPatientHandler>();
            var getPatient = scope.ServiceProvider.GetRequiredService<GetPatientHandler>();
            var ctx = new TenantExecutionContext(tenantId, ActorId);

            barrier.Signal();
            barrier.Wait(ct);

            var created = await register.HandleAsync(
                ctx,
                new RegisterPatientCommand($"Concurrente{i}", surname, null, birthDate, Curp: $"ABCD800101HDFRRL0{i}"),
                ct);

            var fetched = await getPatient.GetByCodeAsync(ctx, created.PatientCode, ct);
            Assert.NotNull(fetched);
            Assert.Equal(created.PatientId, fetched.PatientId);
            Assert.Equal(birthDate, fetched.BirthDate);
            return (tenantId, created.PatientCode, created.PatientId);
        }, ct)).ToArray();

        var results = await Task.WhenAll(workers);
        var tenant1Codes = results.Where(r => r.tenantId == fixture.Tenant1Id).Select(r => r.PatientCode).ToHashSet();
        var tenant2Codes = results.Where(r => r.tenantId == fixture.Tenant2Id).Select(r => r.PatientCode).ToHashSet();

        Assert.Contains("PAC-000001", tenant1Codes);
        Assert.Contains("PAC-000001", tenant2Codes);
        Assert.Equal(4, tenant1Codes.Count);
        Assert.Equal(4, tenant2Codes.Count);

        await using var verifyScope = provider.CreateAsyncScope();
        var search = verifyScope.ServiceProvider.GetRequiredService<SearchPatientsHandler>();
        var t1DosSearch = await search.HandleAsync(new TenantExecutionContext(fixture.Tenant1Id, ActorId), new SearchPatientsQuery("Dos"), ct);
        var t2UnoSearch = await search.HandleAsync(new TenantExecutionContext(fixture.Tenant2Id, ActorId), new SearchPatientsQuery("Uno"), ct);

        Assert.Empty(t1DosSearch.Items);
        Assert.Empty(t2UnoSearch.Items);

        // Colliding PatientId UUID across both tenants must remain strictly isolated and independently encrypted
        var collidingId = Guid.CreateVersion7();
        var collidingRecord1Id = Guid.CreateVersion7();
        var collidingRecord2Id = Guid.CreateVersion7();
        var encryptor = new AesGcmFieldEncryptor();
        var key1Bytes = Convert.FromBase64String(fixture.Tenant1KeyBase64);
        var key2Bytes = Convert.FromBase64String(fixture.Tenant2KeyBase64);
        using var k1 = new TenantKeyMaterial(1, key1Bytes);
        using var k2 = new TenantKeyMaterial(1, key2Bytes);

        await using (var db1 = fixture.CreateDbContext(fixture.Tenant1ConnectionString))
        {
            db1.Patients.Add(new Infrastructure.Persistence.Records.PatientRow
            {
                Id = collidingId,
                PatientCode = "PAC-900001",
                GivenNames = "Colision",
                FirstSurname = "TenantUno",
                SearchName = "colision tenantuno",
                BirthDateCipher = encryptor.Encrypt(k1, fixture.Tenant1Id, ClinicalEncryptedFields.PatientRecordType, collidingId, ClinicalEncryptedFields.Patient.BirthDate, ClinicalFieldSerializer.SerializeDateOnly(new DateOnly(1980, 1, 1))),
                CreatedAtUtc = DateTimeOffset.UtcNow,
                CreatedBy = ActorId,
                ConcurrencyStamp = Guid.CreateVersion7()
            });
            db1.ClinicalRecords.Add(new Infrastructure.Persistence.Records.ClinicalRecordRow
            {
                Id = collidingRecord1Id,
                PatientId = collidingId,
                CreatedAtUtc = DateTimeOffset.UtcNow,
                CreatedBy = ActorId
            });
            await db1.SaveChangesAsync(ct);
        }

        await using (var db2 = fixture.CreateDbContext(fixture.Tenant2ConnectionString))
        {
            db2.Patients.Add(new Infrastructure.Persistence.Records.PatientRow
            {
                Id = collidingId,
                PatientCode = "PAC-900001",
                GivenNames = "Colision",
                FirstSurname = "TenantDos",
                SearchName = "colision tenantdos",
                BirthDateCipher = encryptor.Encrypt(k2, fixture.Tenant2Id, ClinicalEncryptedFields.PatientRecordType, collidingId, ClinicalEncryptedFields.Patient.BirthDate, ClinicalFieldSerializer.SerializeDateOnly(new DateOnly(1999, 12, 31))),
                CreatedAtUtc = DateTimeOffset.UtcNow,
                CreatedBy = ActorId,
                ConcurrencyStamp = Guid.CreateVersion7()
            });
            db2.ClinicalRecords.Add(new Infrastructure.Persistence.Records.ClinicalRecordRow
            {
                Id = collidingRecord2Id,
                PatientId = collidingId,
                CreatedAtUtc = DateTimeOffset.UtcNow,
                CreatedBy = ActorId
            });
            await db2.SaveChangesAsync(ct);
        }

        var getHandler = verifyScope.ServiceProvider.GetRequiredService<GetPatientHandler>();
        var pFromT1 = await getHandler.GetByIdAsync(new TenantExecutionContext(fixture.Tenant1Id, ActorId), collidingId, ct);
        var pFromT2 = await getHandler.GetByIdAsync(new TenantExecutionContext(fixture.Tenant2Id, ActorId), collidingId, ct);

        Assert.NotNull(pFromT1);
        Assert.NotNull(pFromT2);
        Assert.Equal("TenantUno", pFromT1.FirstSurname);
        Assert.Equal(new DateOnly(1980, 1, 1), pFromT1.BirthDate);
        Assert.Equal("TenantDos", pFromT2.FirstSurname);
        Assert.Equal(new DateOnly(1999, 12, 31), pFromT2.BirthDate);
    }

    [Fact]
    public async Task TamperedCiphertextWrongKeyAndLogging_FailClosedWithoutLeakingSecretsOrSensitiveData()
    {
        var ct = TestContext.Current.CancellationToken;
        await fixture.ResetClinicalDataAsync(ct);

        const string sensitiveAllergen = "CefotaximaSensible99";
        const string sensitiveEmail = "secreto.clinico@example.test";

        var loggerProvider = new CapturingLoggerProvider();
        using var provider = fixture.BuildServiceProvider(extraLoggerProvider: loggerProvider);

        Guid recordId;
        Guid patientId;
        await using (var scope = provider.CreateAsyncScope())
        {
            var register = scope.ServiceProvider.GetRequiredService<RegisterPatientHandler>();
            var addAllergy = scope.ServiceProvider.GetRequiredService<AddAllergyHandler>();
            var ctx = new TenantExecutionContext(fixture.Tenant1Id, ActorId);

            var created = await register.HandleAsync(
                ctx,
                new RegisterPatientCommand("Rafael", "Molina", null, new DateOnly(1984, 4, 4), Email: sensitiveEmail),
                ct);
            patientId = created.PatientId;
            recordId = created.ClinicalRecordId;

            await addAllergy.HandleAsync(
                ctx,
                new AddAllergyCommand(recordId, sensitiveAllergen, "Edema", AllergySeverity.Severe, ClinicalInformationSource.ProfessionalRecorded),
                ct);
        }

        // Wrong key for Tenant1 (swap key file to Tenant2's key)
        var wrongKeyDir = Path.Combine(Path.GetTempPath(), $"clinical-wrong-key-{Guid.NewGuid():N}");
        Directory.CreateDirectory(wrongKeyDir);
        try
        {
            File.WriteAllText(Path.Combine(wrongKeyDir, $"{fixture.Tenant1Id:D}.v1.key"), fixture.Tenant2KeyBase64);
            using var wrongKeyProvider = fixture.BuildServiceProvider(keysDirectory: wrongKeyDir, extraLoggerProvider: loggerProvider);
            await using var wrongScope = wrongKeyProvider.CreateAsyncScope();
            var getPatient = wrongScope.ServiceProvider.GetRequiredService<GetPatientHandler>();

            var wrongKeyEx = await Assert.ThrowsAsync<ClinicalApplicationException>(() =>
                getPatient.GetByIdAsync(new TenantExecutionContext(fixture.Tenant1Id, ActorId), patientId, ct));
            Assert.Equal(ClinicalErrorCode.CryptographicIntegrityFailure, wrongKeyEx.ErrorCode);
            Assert.DoesNotContain(sensitiveEmail, wrongKeyEx.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(wrongKeyDir, recursive: true);
        }

        // Tamper ciphertext directly in PostgreSQL
        await using (var conn = new NpgsqlConnection(fixture.Tenant1ConnectionString))
        {
            await conn.OpenAsync(ct);
            const string tamperSql = """
                UPDATE clinical.allergies
                SET allergen_cipher = set_byte(allergen_cipher, octet_length(allergen_cipher) - 1, get_byte(allergen_cipher, octet_length(allergen_cipher) - 1) # 255)
                WHERE clinical_record_id = @recordId;
                """;
            await using var cmd = new NpgsqlCommand(tamperSql, conn);
            cmd.Parameters.AddWithValue("recordId", recordId);
            Assert.Equal(1, await cmd.ExecuteNonQueryAsync(ct));
        }

        await using (var verifyScope = provider.CreateAsyncScope())
        {
            var getHistory = verifyScope.ServiceProvider.GetRequiredService<GetClinicalHistoryHandler>();
            var tamperEx = await Assert.ThrowsAsync<ClinicalApplicationException>(() =>
                getHistory.HandleAsync(new TenantExecutionContext(fixture.Tenant1Id, ActorId), new GetClinicalHistoryQuery(recordId), ct));
            Assert.Equal(ClinicalErrorCode.CryptographicIntegrityFailure, tamperEx.ErrorCode);
            Assert.DoesNotContain(sensitiveAllergen, tamperEx.Message, StringComparison.Ordinal);
        }

        // Verify captured logs contain zero sensitive fields, keys, or DSNs
        var allLogs = loggerProvider.DumpMessages();
        Assert.DoesNotContain(sensitiveAllergen, allLogs, StringComparison.Ordinal);
        Assert.DoesNotContain(sensitiveEmail, allLogs, StringComparison.Ordinal);
        Assert.DoesNotContain(fixture.Tenant1KeyBase64, allLogs, StringComparison.Ordinal);
        Assert.DoesNotContain(fixture.Tenant2KeyBase64, allLogs, StringComparison.Ordinal);
        Assert.DoesNotContain("Password=", allLogs, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PersistenceFailureAndCancellation_LogSafelyWithProperSeverity_WithoutLeakingInnerExceptionDetails()
    {
        var ct = TestContext.Current.CancellationToken;
        await fixture.ResetClinicalDataAsync(ct);

        const string sensitiveTriggerMessage = "SYNTH_SENSITIVE_CLINICAL_TOKEN_991";
        const string sensitiveDetail = "Password=SynthDbPass991;CURP=SENSITIVE991";

        Guid recordId;
        var ctx = new TenantExecutionContext(fixture.Tenant1Id, ActorId);
        using (var setupProvider = fixture.BuildServiceProvider())
        await using (var setupScope = setupProvider.CreateAsyncScope())
        {
            var register = setupScope.ServiceProvider.GetRequiredService<RegisterPatientHandler>();
            var declareNoAllergies = setupScope.ServiceProvider.GetRequiredService<Application.Features.ClinicalHistory.DeclareNoKnownAllergies.DeclareNoKnownAllergiesHandler>();

            var created = await register.HandleAsync(
                ctx,
                new RegisterPatientCommand("Elena", "Paredes", null, new DateOnly(1988, 3, 12)),
                ct);
            recordId = created.ClinicalRecordId;
            await declareNoAllergies.HandleAsync(
                ctx,
                new Application.Features.ClinicalHistory.DeclareNoKnownAllergies.DeclareNoKnownAllergiesCommand(recordId),
                ct);
        }

        // Force real PostgreSQL error containing sensitive detail text during allergy insert
        await using (var conn = new NpgsqlConnection(fixture.Tenant1ConnectionString))
        {
            await conn.OpenAsync(ct);
            const string triggerSql = """
                CREATE OR REPLACE FUNCTION clinical.fail_allergy_insert_sensitive() RETURNS trigger AS $$
                BEGIN
                    RAISE EXCEPTION 'SYNTH_SENSITIVE_CLINICAL_TOKEN_991'
                        USING ERRCODE = 'P0001',
                              DETAIL = 'Password=SynthDbPass991;CURP=SENSITIVE991';
                END;
                $$ LANGUAGE plpgsql;
                CREATE TRIGGER trg_fail_allergy_insert_sensitive
                BEFORE INSERT ON clinical.allergies
                FOR EACH ROW EXECUTE FUNCTION clinical.fail_allergy_insert_sensitive();
                """;
            await using var cmd = new NpgsqlCommand(triggerSql, conn);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        try
        {
            var failureLogger = new CapturingLoggerProvider();
            using var provider = fixture.BuildServiceProvider(extraLoggerProvider: failureLogger);
            await using var scope = provider.CreateAsyncScope();
            var addAllergy = scope.ServiceProvider.GetRequiredService<AddAllergyHandler>();

            var thrown = await Assert.ThrowsAsync<ClinicalApplicationException>(() =>
                addAllergy.HandleAsync(
                    ctx,
                    new AddAllergyCommand(recordId, "Aspirina", "Rash", AllergySeverity.Mild, ClinicalInformationSource.ProfessionalRecorded),
                    ct));

            Assert.Equal(ClinicalErrorCode.PersistenceFailure, thrown.ErrorCode);
            Assert.Null(thrown.InnerException);
            Assert.DoesNotContain(sensitiveTriggerMessage, thrown.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("SynthDbPass991", thrown.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("SENSITIVE991", thrown.ToString(), StringComparison.Ordinal);

            var entries = failureLogger.Entries;
            Assert.Contains(entries, e => e.LogLevel == LogLevel.Error);
            Assert.DoesNotContain(entries, e => e.LogLevel == LogLevel.Critical);
            Assert.All(entries, e => Assert.Null(e.Exception));

            var dumped = failureLogger.DumpMessages();
            Assert.DoesNotContain(sensitiveTriggerMessage, dumped, StringComparison.Ordinal);
            Assert.DoesNotContain(sensitiveDetail, dumped, StringComparison.Ordinal);
            Assert.DoesNotContain("SynthDbPass991", dumped, StringComparison.Ordinal);
            Assert.DoesNotContain("SENSITIVE991", dumped, StringComparison.Ordinal);
            Assert.DoesNotContain("Password=", dumped, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(fixture.Tenant1KeyBase64, dumped, StringComparison.Ordinal);

            // Atomic rollback left zero allergies and preserved prior NoKnownAllergies declaration
            var getHistory = scope.ServiceProvider.GetRequiredService<GetClinicalHistoryHandler>();
            var view = await getHistory.HandleAsync(ctx, new GetClinicalHistoryQuery(recordId), ct);
            Assert.Empty(view.Allergies);
            Assert.Equal(AllergyStatus.NoKnownAllergies, view.AllergyStatus);
        }
        finally
        {
            await using var cleanupConn = new NpgsqlConnection(fixture.Tenant1ConnectionString);
            await cleanupConn.OpenAsync(ct);
            const string dropSql = """
                DROP TRIGGER IF EXISTS trg_fail_allergy_insert_sensitive ON clinical.allergies;
                DROP FUNCTION IF EXISTS clinical.fail_allergy_insert_sensitive();
                """;
            await using var dropCmd = new NpgsqlCommand(dropSql, cleanupConn);
            await dropCmd.ExecuteNonQueryAsync(ct);
        }

        // Pre-cancelled operation propagates OperationCanceledException without logging Error/Critical
        var cancelLogger = new CapturingLoggerProvider();
        using var cancelProvider = fixture.BuildServiceProvider(extraLoggerProvider: cancelLogger);
        await using var cancelScope = cancelProvider.CreateAsyncScope();
        var cancelAddAllergy = cancelScope.ServiceProvider.GetRequiredService<AddAllergyHandler>();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            cancelAddAllergy.HandleAsync(
                ctx,
                new AddAllergyCommand(recordId, "Naproxeno", null, null, ClinicalInformationSource.ProfessionalRecorded),
                cts.Token));

        Assert.DoesNotContain(cancelLogger.Entries, e => e.LogLevel >= LogLevel.Error);
    }

    private static bool ContainsSequence(byte[] haystack, byte[] needle) =>
        haystack.AsSpan().IndexOf(needle) >= 0;

    private sealed record CapturedLogEntry(LogLevel LogLevel, string Message, Exception? Exception);

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<CapturedLogEntry> _entries = new();

        public IReadOnlyList<CapturedLogEntry> Entries => _entries.ToArray();

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(_entries);

        public string DumpMessages() => string.Join("\n", _entries.Select(e =>
            e.Exception is null ? e.Message : $"{e.Message} | {e.Exception.GetType().Name}: {e.Exception.Message}"));

        public void Dispose()
        {
        }

        private sealed class CapturingLogger(ConcurrentQueue<CapturedLogEntry> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                entries.Enqueue(new CapturedLogEntry(logLevel, formatter(state, exception), exception));
            }
        }
    }
}
