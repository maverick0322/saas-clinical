using Clinical.Application.Common;
using Clinical.Application.Features.ClinicalHistory.AddAllergy;
using Clinical.Application.Features.Patients.RegisterPatient;
using Clinical.Domain.ClinicalHistory;
using Clinical.Infrastructure.Persistence;
using Clinical.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Clinical.IntegrationTests;

[Collection(MultiTenantPostgreSqlCollection.CollectionName)]
public sealed class MigrationAndSchemaIntegrationTests(MultiTenantPostgreSqlFixture fixture)
{
    [Fact]
    public async Task InitialMigration_AppliesCleanlyIsIdempotentHasNoPendingChangesAndZeroSeedClinicalData()
    {
        var ct = TestContext.Current.CancellationToken;
        await fixture.ResetClinicalDataAsync(ct);

        foreach (var (connectionString, expectedTenantId) in new[]
        {
            (fixture.Tenant1ConnectionString, fixture.Tenant1Id),
            (fixture.Tenant2ConnectionString, fixture.Tenant2Id)
        })
        {
            await using var dbContext = fixture.CreateDbContext(connectionString);

            Assert.False(dbContext.Database.HasPendingModelChanges());

            var appliedMigrations = (await dbContext.Database.GetAppliedMigrationsAsync(ct)).ToList();
            Assert.Equal(5, appliedMigrations.Count);
            Assert.Contains("InitialClinicalSchema", appliedMigrations[0], StringComparison.Ordinal);
            Assert.Contains("ExtendTenantMetadataForPreparation", appliedMigrations[1], StringComparison.Ordinal);
            Assert.Contains("AddPrimaryAssignmentsAndAudit", appliedMigrations[2], StringComparison.Ordinal);
            Assert.Contains("AddClinicalCareModel", appliedMigrations[3], StringComparison.Ordinal);
            Assert.Contains("AddEncounterAppointmentUniqueness", appliedMigrations[4], StringComparison.Ordinal);

            // Idempotent re-application
            await dbContext.Database.MigrateAsync(ct);

            var metadata = await dbContext.TenantMetadata.SingleAsync(ct);
            Assert.Equal(1, metadata.SingletonId);
            Assert.Equal(expectedTenantId, metadata.TenantId);
            Assert.NotNull(metadata.InfrastructureResourceRef);
            Assert.NotNull(metadata.InitialProvisioningOperationId);
            Assert.NotNull(metadata.InitialProvisioningRequestId);
            Assert.Equal(1u, metadata.EncryptionKeyVersion);
            Assert.NotNull(metadata.EncryptionKeyFingerprint);
            Assert.Equal(32, metadata.EncryptionKeyFingerprint!.Length);

            Assert.Equal(0, await dbContext.Patients.CountAsync(ct));
            Assert.Equal(0, await dbContext.ClinicalRecords.CountAsync(ct));
            Assert.Equal(0, await dbContext.ClinicalHistories.CountAsync(ct));
            Assert.Equal(0, await dbContext.Allergies.CountAsync(ct));
            Assert.Equal(0, await dbContext.MedicalHistoryEntries.CountAsync(ct));
        }
    }

    [Fact]
    public async Task Constraints_EnforceForeignKeyUniqueClinicalRecordUnderConcurrencyAndDeleteRestrict()
    {
        var ct = TestContext.Current.CancellationToken;
        await fixture.ResetClinicalDataAsync(ct);

        var actorId = Guid.Parse("33333333-3333-7333-8333-333333333333");

        // 1. FK rejects non-existent patient
        await using (var db = fixture.CreateDbContext(fixture.Tenant1ConnectionString))
        {
            db.ClinicalRecords.Add(new ClinicalRecordRow
            {
                Id = Guid.CreateVersion7(),
                PatientId = Guid.CreateVersion7(),
                CreatedAtUtc = DateTimeOffset.UtcNow,
                CreatedBy = actorId
            });

            var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(ct));
            var pgEx = Assert.IsType<PostgresException>(ex.InnerException);
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, pgEx.SqlState);
        }

        // 2. Concurrent second clinical record for the same patient fails UNIQUE constraint
        using var provider = fixture.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var registerHandler = scope.ServiceProvider.GetRequiredService<RegisterPatientHandler>();
        var context = new TenantExecutionContext(fixture.Tenant1Id, actorId);

        var patient = await registerHandler.HandleAsync(
            context,
            new RegisterPatientCommand("Elena", "Morales", null, new DateOnly(1991, 6, 20)),
            ct);

        using var barrier = new CountdownEvent(2);
        var insertTasks = Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
        {
            await using var concurrentDb = fixture.CreateDbContext(fixture.Tenant1ConnectionString);
            concurrentDb.ClinicalRecords.Add(new ClinicalRecordRow
            {
                Id = Guid.CreateVersion7(),
                PatientId = patient.PatientId,
                CreatedAtUtc = DateTimeOffset.UtcNow,
                CreatedBy = actorId
            });

            barrier.Signal();
            barrier.Wait(ct);

            await concurrentDb.SaveChangesAsync(ct);
        }, ct)).ToArray();

        await Assert.ThrowsAsync<DbUpdateException>(() => Task.WhenAll(insertTasks));

        await using (var verifyDb = fixture.CreateDbContext(fixture.Tenant1ConnectionString))
        {
            Assert.Equal(1, await verifyDb.ClinicalRecords.CountAsync(r => r.PatientId == patient.PatientId, ct));
        }

        // 3. Delete restrict prevents deleting Patient with ClinicalRecord and ClinicalHistory with Allergy
        var allergyHandler = scope.ServiceProvider.GetRequiredService<AddAllergyHandler>();
        await allergyHandler.HandleAsync(
            context,
            new AddAllergyCommand(
                patient.ClinicalRecordId,
                "Latex",
                null,
                AllergySeverity.Mild,
                ClinicalInformationSource.PatientOrRepresentativeDeclared),
            ct);

        await using (var deletePatientDb = fixture.CreateDbContext(fixture.Tenant1ConnectionString))
        {
            var row = await deletePatientDb.Patients.SingleAsync(p => p.Id == patient.PatientId, ct);
            deletePatientDb.Patients.Remove(row);
            var ex = await Assert.ThrowsAsync<DbUpdateException>(() => deletePatientDb.SaveChangesAsync(ct));
            var pgEx = Assert.IsType<PostgresException>(ex.InnerException);
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, pgEx.SqlState);
        }

        await using (var deleteHistoryDb = fixture.CreateDbContext(fixture.Tenant1ConnectionString))
        {
            var row = await deleteHistoryDb.ClinicalHistories.SingleAsync(h => h.ClinicalRecordId == patient.ClinicalRecordId, ct);
            deleteHistoryDb.ClinicalHistories.Remove(row);
            var ex = await Assert.ThrowsAsync<DbUpdateException>(() => deleteHistoryDb.SaveChangesAsync(ct));
            var pgEx = Assert.IsType<PostgresException>(ex.InnerException);
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, pgEx.SqlState);
        }
    }
}
