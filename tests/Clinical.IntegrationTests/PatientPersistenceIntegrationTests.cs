using Clinical.Application.Common;
using Clinical.Application.Features.ClinicalHistory.RecordBloodType;
using Clinical.Application.Features.Patients.CheckDuplicatePatients;
using Clinical.Application.Features.Patients.GetPatient;
using Clinical.Application.Features.Patients.RegisterPatient;
using Clinical.Application.Features.Patients.SearchPatients;
using Clinical.Application.Features.Patients.UpdatePatientAdministrative;
using Clinical.Domain.ClinicalHistory;
using Clinical.Domain.Patients;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Clinical.IntegrationTests;

[Collection(MultiTenantPostgreSqlCollection.CollectionName)]
public sealed class PatientPersistenceIntegrationTests(MultiTenantPostgreSqlFixture fixture)
{
    private static readonly Guid ActorId = Guid.Parse("44444444-4444-7444-8444-444444444444");

    [Fact]
    public async Task RegisterPatient_CreatesPatientAndClinicalRecordAtomically_AndRollsBackBothOnFailure()
    {
        var ct = TestContext.Current.CancellationToken;
        await fixture.ResetClinicalDataAsync(ct);

        using var provider = fixture.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var registerHandler = scope.ServiceProvider.GetRequiredService<RegisterPatientHandler>();
        var context = new TenantExecutionContext(fixture.Tenant1Id, ActorId);

        var created = await registerHandler.HandleAsync(
            context,
            new RegisterPatientCommand(
                "Ana Sofía",
                "Torres",
                null,
                new DateOnly(1993, 9, 12),
                Phone: "+52 55 4433-2211"),
            ct);

        await using (var db = fixture.CreateDbContext(fixture.Tenant1ConnectionString))
        {
            Assert.Equal(1, await db.Patients.CountAsync(ct));
            Assert.Equal(1, await db.ClinicalRecords.CountAsync(ct));
            Assert.Equal(0, await db.ClinicalHistories.CountAsync(ct));

            var record = await db.ClinicalRecords.SingleAsync(ct);
            Assert.Equal(created.PatientId, record.PatientId);
            Assert.Equal(created.ClinicalRecordId, record.Id);
        }

        // Reset and force a real PostgreSQL failure during clinical_records insertion
        await fixture.ResetClinicalDataAsync(ct);

        await using (var conn = new NpgsqlConnection(fixture.Tenant1ConnectionString))
        {
            await conn.OpenAsync(ct);
            const string createTriggerSql = """
                CREATE OR REPLACE FUNCTION clinical.fail_clinical_record_insert() RETURNS trigger AS $$
                BEGIN
                    RAISE EXCEPTION 'forced_clinical_record_failure' USING ERRCODE = 'P0001';
                END;
                $$ LANGUAGE plpgsql;
                CREATE TRIGGER trg_fail_clinical_record_insert
                BEFORE INSERT ON clinical.clinical_records
                FOR EACH ROW EXECUTE FUNCTION clinical.fail_clinical_record_insert();
                """;
            await using var cmd = new NpgsqlCommand(createTriggerSql, conn);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        try
        {
            var ex = await Assert.ThrowsAsync<ClinicalApplicationException>(() =>
                registerHandler.HandleAsync(
                    context,
                    new RegisterPatientCommand("Paciente", "Rollback", null, new DateOnly(1980, 1, 1)),
                    ct));
            Assert.Equal(ClinicalErrorCode.PersistenceFailure, ex.ErrorCode);

            await using var verifyDb = fixture.CreateDbContext(fixture.Tenant1ConnectionString);
            Assert.Equal(0, await verifyDb.Patients.CountAsync(ct));
            Assert.Equal(0, await verifyDb.ClinicalRecords.CountAsync(ct));
        }
        finally
        {
            await using var cleanupConn = new NpgsqlConnection(fixture.Tenant1ConnectionString);
            await cleanupConn.OpenAsync(ct);
            const string dropTriggerSql = """
                DROP TRIGGER IF EXISTS trg_fail_clinical_record_insert ON clinical.clinical_records;
                DROP FUNCTION IF EXISTS clinical.fail_clinical_record_insert();
                """;
            await using var dropCmd = new NpgsqlCommand(dropTriggerSql, cleanupConn);
            await dropCmd.ExecuteNonQueryAsync(ct);
        }
    }

    [Fact]
    public async Task RegisterPatient_ConcurrentRegistrationsProduceUniqueCodesPerTenant_AndAllowSameCodeAcrossTenants()
    {
        var ct = TestContext.Current.CancellationToken;
        await fixture.ResetClinicalDataAsync(ct);

        using var provider = fixture.BuildServiceProvider();
        using var barrier = new CountdownEvent(10);

        var tasks = Enumerable.Range(1, 10).Select(i => Task.Run(async () =>
        {
            await using var scope = provider.CreateAsyncScope();
            var handler = scope.ServiceProvider.GetRequiredService<RegisterPatientHandler>();
            var ctx = new TenantExecutionContext(fixture.Tenant1Id, ActorId);

            barrier.Signal();
            barrier.Wait(ct);

            return await handler.HandleAsync(
                ctx,
                new RegisterPatientCommand($"Paciente {i}", "Concurrencia", null, new DateOnly(1990, 1, i)),
                ct);
        }, ct)).ToArray();

        var results = await Task.WhenAll(tasks);

        Assert.Equal(10, results.Select(r => r.PatientId).Distinct().Count());
        Assert.Equal(10, results.Select(r => r.PatientCode).Distinct().Count());
        Assert.All(results, r => Assert.StartsWith("PAC-", r.PatientCode, StringComparison.Ordinal));

        await using var t2Scope = provider.CreateAsyncScope();
        var t2Handler = t2Scope.ServiceProvider.GetRequiredService<RegisterPatientHandler>();
        var t2Result = await t2Handler.HandleAsync(
            new TenantExecutionContext(fixture.Tenant2Id, ActorId),
            new RegisterPatientCommand("Paciente", "TenantDos", null, new DateOnly(1990, 1, 1)),
            ct);

        Assert.Equal("PAC-000001", t2Result.PatientCode);
        Assert.Contains(results, r => r.PatientCode == "PAC-000001");
    }

    [Fact]
    public async Task SearchAndDuplicateCheck_NormalizeAccentsEscapeWildcardsProjectBirthYearAndNeverBlockRegistration()
    {
        var ct = TestContext.Current.CancellationToken;
        await fixture.ResetClinicalDataAsync(ct);

        using var provider = fixture.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var register = scope.ServiceProvider.GetRequiredService<RegisterPatientHandler>();
        var search = scope.ServiceProvider.GetRequiredService<SearchPatientsHandler>();
        var duplicates = scope.ServiceProvider.GetRequiredService<CheckDuplicatePatientsHandler>();
        var ctx = new TenantExecutionContext(fixture.Tenant1Id, ActorId);

        var p1 = await register.HandleAsync(ctx, new RegisterPatientCommand("José Ángel", "Peña", "Cruz", new DateOnly(1985, 3, 10)), ct);
        await register.HandleAsync(ctx, new RegisterPatientCommand("José Ángel", "Peña", "Cruz", new DateOnly(1999, 11, 20)), ct);
        await register.HandleAsync(ctx, new RegisterPatientCommand("María", "López", "Gómez", new DateOnly(1992, 7, 4)), ct);

        // Exact code lookup
        var byCode = await search.HandleAsync(ctx, new SearchPatientsQuery(p1.PatientCode), ct);
        Assert.Single(byCode.Items);
        Assert.Equal(p1.PatientId, byCode.Items[0].PatientId);
        Assert.Equal(1985, byCode.Items[0].BirthYear);

        // Accent-insensitive and surname-order-independent search
        var byTokens = await search.HandleAsync(ctx, new SearchPatientsQuery("cruz pena jose"), ct);
        Assert.Equal(2, byTokens.TotalCount);
        Assert.All(byTokens.Items, item => Assert.Equal("José Ángel Peña Cruz", item.FullName));

        // Escaped SQL LIKE wildcards must not match all rows
        var wildcardSearch = await search.HandleAsync(ctx, new SearchPatientsQuery("%_\\"), ct);
        Assert.Empty(wildcardSearch.Items);
        Assert.Equal(0, wildcardSearch.TotalCount);

        // Duplicate warning matches only exact birth date
        var dupResult = await duplicates.HandleAsync(
            ctx,
            new CheckDuplicatePatientsQuery("Jose Angel", "Pena", "Cruz", new DateOnly(1985, 3, 10)),
            ct);
        Assert.True(dupResult.HasPossibleDuplicates);
        Assert.False(dupResult.IsInconclusive);
        var match = Assert.Single(dupResult.Matches);
        Assert.Equal(p1.PatientId, match.PatientId);

        // Duplicate warning does NOT block registration of another person with same name and birth date
        var p4 = await register.HandleAsync(ctx, new RegisterPatientCommand("José Ángel", "Peña", "Cruz", new DateOnly(1985, 3, 10)), ct);
        Assert.NotEqual(p1.PatientId, p4.PatientId);

        // Bounded candidate evaluation marks inconclusive when candidates exceed MaxCandidates
        var inconclusive = await duplicates.HandleAsync(
            ctx,
            new CheckDuplicatePatientsQuery("Jose Angel", "Pena", "Cruz", new DateOnly(1970, 1, 1), MaxCandidates: 1),
            ct);
        Assert.True(inconclusive.IsInconclusive);
    }

    [Fact]
    public async Task UpdateAdministrative_PreservesCodeRecordHistoryAndUnchangedCiphertexts_AndDetectsConcurrencyConflict()
    {
        var ct = TestContext.Current.CancellationToken;
        await fixture.ResetClinicalDataAsync(ct);

        using var provider = fixture.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var register = scope.ServiceProvider.GetRequiredService<RegisterPatientHandler>();
        var getPatient = scope.ServiceProvider.GetRequiredService<GetPatientHandler>();
        var update = scope.ServiceProvider.GetRequiredService<UpdatePatientAdministrativeHandler>();
        var recordBlood = scope.ServiceProvider.GetRequiredService<RecordBloodTypeHandler>();
        var ctx = new TenantExecutionContext(fixture.Tenant1Id, ActorId);

        var created = await register.HandleAsync(
            ctx,
            new RegisterPatientCommand(
                "Diego",
                "Vargas",
                null,
                new DateOnly(1987, 5, 19),
                Curp: "VARD870519HDFRRG01",
                Phone: "5511112222",
                Occupation: "Contador"),
            ct);

        var bloodResult = await recordBlood.HandleAsync(
            ctx,
            new RecordBloodTypeCommand(created.ClinicalRecordId, BloodType.APositive),
            ct);

        byte[] initialBirthCipher;
        byte[] initialCurpCipher;
        byte[] initialPhoneCipher;
        await using (var db = fixture.CreateDbContext(fixture.Tenant1ConnectionString))
        {
            var row = await db.Patients.AsNoTracking().SingleAsync(p => p.Id == created.PatientId, ct);
            initialBirthCipher = row.BirthDateCipher;
            initialCurpCipher = row.CurpCipher!;
            initialPhoneCipher = row.PhoneCipher!;
        }

        var updated = await update.HandleAsync(
            ctx,
            new UpdatePatientAdministrativeCommand(
                created.PatientId,
                created.ConcurrencyStamp,
                "Diego Armando",
                "Vargas",
                "Solís",
                new DateOnly(1987, 5, 19),
                Curp: "VARD870519HDFRRG01",
                Phone: "5599998888",
                Occupation: "Auditor"),
            ct);

        Assert.Equal(created.PatientCode, updated.PatientCode);
        Assert.Equal(created.ClinicalRecordId, updated.ClinicalRecordId);
        Assert.Equal("Diego Armando Vargas Solís", updated.FullName);
        Assert.Equal("5599998888", updated.Phone);
        Assert.NotEqual(created.ConcurrencyStamp, updated.ConcurrencyStamp);

        // Unchanged sensitive fields keep existing ciphertext; changed field gets new ciphertext; history untouched
        await using (var db = fixture.CreateDbContext(fixture.Tenant1ConnectionString))
        {
            var row = await db.Patients.AsNoTracking().SingleAsync(p => p.Id == created.PatientId, ct);
            Assert.Equal(initialBirthCipher, row.BirthDateCipher);
            Assert.Equal(initialCurpCipher, row.CurpCipher);
            Assert.NotEqual(initialPhoneCipher, row.PhoneCipher);

            var historyRow = await db.ClinicalHistories.AsNoTracking().SingleAsync(h => h.ClinicalRecordId == created.ClinicalRecordId, ct);
            Assert.Equal(bloodResult.ConcurrencyStamp, historyRow.ConcurrencyStamp);
        }

        // Stale concurrency stamp fails
        var conflict = await Assert.ThrowsAsync<ClinicalApplicationException>(() =>
            update.HandleAsync(
                ctx,
                new UpdatePatientAdministrativeCommand(
                    created.PatientId,
                    created.ConcurrencyStamp,
                    "Diego",
                    "Vargas",
                    null,
                    new DateOnly(1987, 5, 19)),
                ct));
        Assert.Equal(ClinicalErrorCode.ConcurrencyConflict, conflict.ErrorCode);

        var loaded = await getPatient.GetByCodeAsync(ctx, created.PatientCode, ct);
        Assert.NotNull(loaded);
        Assert.Equal("Diego Armando Vargas Solís", loaded.FullName);
    }
}
