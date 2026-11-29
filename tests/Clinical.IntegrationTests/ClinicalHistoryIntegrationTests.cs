using Clinical.Application.Common;
using Clinical.Application.Features.ClinicalHistory.AddAllergy;
using Clinical.Application.Features.ClinicalHistory.AddMedicalHistoryEntry;
using Clinical.Application.Features.ClinicalHistory.DeclareNoKnownAllergies;
using Clinical.Application.Features.ClinicalHistory.GetClinicalHistory;
using Clinical.Application.Features.ClinicalHistory.RecordBloodType;
using Clinical.Application.Features.Patients.RegisterPatient;
using Clinical.Domain.ClinicalHistory;
using Clinical.Domain.Common;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Clinical.IntegrationTests;

[Collection(MultiTenantPostgreSqlCollection.CollectionName)]
public sealed class ClinicalHistoryIntegrationTests(MultiTenantPostgreSqlFixture fixture)
{
    private static readonly Guid Actor1 = Guid.Parse("55555555-5555-7555-8555-555555555551");
    private static readonly Guid Actor2 = Guid.Parse("55555555-5555-7555-8555-555555555552");

    [Fact]
    public async Task ClinicalHistory_BloodTypeAllergyLifecycleAndAllFiveCategories_WorkEndToEnd()
    {
        var ct = TestContext.Current.CancellationToken;
        await fixture.ResetClinicalDataAsync(ct);

        using var provider = fixture.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var register = scope.ServiceProvider.GetRequiredService<RegisterPatientHandler>();
        var getHistory = scope.ServiceProvider.GetRequiredService<GetClinicalHistoryHandler>();
        var recordBlood = scope.ServiceProvider.GetRequiredService<RecordBloodTypeHandler>();
        var declareNoAllergies = scope.ServiceProvider.GetRequiredService<DeclareNoKnownAllergiesHandler>();
        var addAllergy = scope.ServiceProvider.GetRequiredService<AddAllergyHandler>();
        var addEntry = scope.ServiceProvider.GetRequiredService<AddMedicalHistoryEntryHandler>();

        var ctx1 = new TenantExecutionContext(fixture.Tenant1Id, Actor1);
        var ctx2 = new TenantExecutionContext(fixture.Tenant1Id, Actor2);

        var patient = await register.HandleAsync(
            ctx1,
            new RegisterPatientCommand("Valeria", "Navarro", null, new DateOnly(1996, 10, 8)),
            ct);

        // Initial state: no ClinicalHistory row yet -> Unknown
        var initial = await getHistory.HandleAsync(ctx1, new GetClinicalHistoryQuery(patient.ClinicalRecordId), ct);
        Assert.False(initial.Exists);
        Assert.Null(initial.BloodType);
        Assert.Equal(AllergyStatus.Unknown, initial.AllergyStatus);

        // Record blood type, edit it, and return it to unknown
        var b1 = await recordBlood.HandleAsync(ctx1, new RecordBloodTypeCommand(patient.ClinicalRecordId, BloodType.ABNegative), ct);
        Assert.Equal(BloodType.ABNegative, b1.BloodType);
        Assert.Equal(Actor1, b1.RecordedBy);

        var b2 = await recordBlood.HandleAsync(ctx2, new RecordBloodTypeCommand(patient.ClinicalRecordId, BloodType.OPositive, b1.ConcurrencyStamp), ct);
        Assert.Equal(BloodType.OPositive, b2.BloodType);
        Assert.Equal(Actor2, b2.RecordedBy);

        var b3 = await recordBlood.HandleAsync(ctx1, new RecordBloodTypeCommand(patient.ClinicalRecordId, null, b2.ConcurrencyStamp), ct);
        Assert.Null(b3.BloodType);
        Assert.Equal(Actor1, b3.RecordedBy);

        // Declare no known allergies
        var declared = await declareNoAllergies.HandleAsync(
            ctx1,
            new DeclareNoKnownAllergiesCommand(patient.ClinicalRecordId, b3.ConcurrencyStamp),
            ct);
        Assert.Equal(AllergyStatus.NoKnownAllergies, declared.AllergyStatus);

        // Recording an allergy invalidates the declaration atomically
        var allergy = await addAllergy.HandleAsync(
            ctx2,
            new AddAllergyCommand(
                patient.ClinicalRecordId,
                "Ibuprofeno",
                "Broncoespasmo leve",
                AllergySeverity.Moderate,
                ClinicalInformationSource.PatientOrRepresentativeDeclared,
                declared.ConcurrencyStamp),
            ct);
        Assert.Equal(AllergyStatus.HasRecordedAllergies, allergy.AllergyStatus);

        // Attempting to declare no known allergies while allergies exist fails
        var ex = await Assert.ThrowsAsync<ClinicalDomainException>(() =>
            declareNoAllergies.HandleAsync(
                ctx1,
                new DeclareNoKnownAllergiesCommand(patient.ClinicalRecordId, allergy.HistoryConcurrencyStamp),
                ct));
        Assert.Equal("ALLERGIES_ALREADY_RECORDED", ex.Code);

        // Add medical history entries across all 5 categories and both sources
        await addEntry.HandleAsync(ctx1, new AddMedicalHistoryEntryCommand(patient.ClinicalRecordId, MedicalHistoryCategory.PersonalPathological, "Asma infantil", ClinicalInformationSource.PatientOrRepresentativeDeclared), ct);
        await addEntry.HandleAsync(ctx1, new AddMedicalHistoryEntryCommand(patient.ClinicalRecordId, MedicalHistoryCategory.PersonalNonPathological, "No fumador", ClinicalInformationSource.PatientOrRepresentativeDeclared), ct);
        await addEntry.HandleAsync(ctx2, new AddMedicalHistoryEntryCommand(patient.ClinicalRecordId, MedicalHistoryCategory.Surgical, "Colecistectomía 2019", ClinicalInformationSource.ProfessionalRecorded), ct);
        await addEntry.HandleAsync(ctx2, new AddMedicalHistoryEntryCommand(patient.ClinicalRecordId, MedicalHistoryCategory.Family, "Diabetes materna", ClinicalInformationSource.PatientOrRepresentativeDeclared), ct);
        await addEntry.HandleAsync(ctx2, new AddMedicalHistoryEntryCommand(patient.ClinicalRecordId, MedicalHistoryCategory.UsualMedication, "Salbutamol PRN", ClinicalInformationSource.ProfessionalRecorded), ct);

        var finalView = await getHistory.HandleAsync(ctx1, new GetClinicalHistoryQuery(patient.ClinicalRecordId), ct);
        Assert.True(finalView.Exists);
        Assert.Null(finalView.BloodType);
        Assert.Equal(Actor1, finalView.BloodTypeRecordedBy);
        Assert.Equal(AllergyStatus.HasRecordedAllergies, finalView.AllergyStatus);
        Assert.Null(finalView.NoKnownAllergies);
        Assert.Single(finalView.Allergies);
        Assert.Equal(5, finalView.MedicalHistoryEntries.Count);
        Assert.Equal(5, finalView.MedicalHistoryEntries.Select(e => e.Category).Distinct().Count());
    }

    [Fact]
    public async Task DeclareNoKnownAllergiesAndAddAllergy_ConcurrentWithSameStamp_CannotLeaveContradictoryState()
    {
        var ct = TestContext.Current.CancellationToken;
        await fixture.ResetClinicalDataAsync(ct);

        using var provider = fixture.BuildServiceProvider();
        await using var setupScope = provider.CreateAsyncScope();
        var register = setupScope.ServiceProvider.GetRequiredService<RegisterPatientHandler>();
        var recordBlood = setupScope.ServiceProvider.GetRequiredService<RecordBloodTypeHandler>();
        var getHistory = setupScope.ServiceProvider.GetRequiredService<GetClinicalHistoryHandler>();

        var ctx = new TenantExecutionContext(fixture.Tenant1Id, Actor1);
        var patient = await register.HandleAsync(
            ctx,
            new RegisterPatientCommand("Mateo", "Ríos", null, new DateOnly(1989, 2, 14)),
            ct);
        var initialHistory = await recordBlood.HandleAsync(ctx, new RecordBloodTypeCommand(patient.ClinicalRecordId, BloodType.ONegative), ct);

        using var barrier = new CountdownEvent(2);
        var declareTask = Task.Run<Exception?>(async () =>
        {
            await using var scope = provider.CreateAsyncScope();
            var handler = scope.ServiceProvider.GetRequiredService<DeclareNoKnownAllergiesHandler>();
            barrier.Signal();
            barrier.Wait(ct);
            try
            {
                await handler.HandleAsync(ctx, new DeclareNoKnownAllergiesCommand(patient.ClinicalRecordId, initialHistory.ConcurrencyStamp), ct);
                return null;
            }
            catch (Exception ex) when (ex is ClinicalApplicationException or ClinicalDomainException)
            {
                return ex;
            }
        }, ct);

        var allergyTask = Task.Run<Exception?>(async () =>
        {
            await using var scope = provider.CreateAsyncScope();
            var handler = scope.ServiceProvider.GetRequiredService<AddAllergyHandler>();
            barrier.Signal();
            barrier.Wait(ct);
            try
            {
                await handler.HandleAsync(
                    ctx,
                    new AddAllergyCommand(
                        patient.ClinicalRecordId,
                        "Penicilina",
                        null,
                        AllergySeverity.Severe,
                        ClinicalInformationSource.ProfessionalRecorded,
                        initialHistory.ConcurrencyStamp),
                    ct);
                return null;
            }
            catch (Exception ex) when (ex is ClinicalApplicationException or ClinicalDomainException)
            {
                return ex;
            }
        }, ct);

        var outcomes = await Task.WhenAll(declareTask, allergyTask);
        Assert.Equal(1, outcomes.Count(ex => ex is null));
        Assert.Equal(1, outcomes.Count(ex => ex is not null));

        var view = await getHistory.HandleAsync(ctx, new GetClinicalHistoryQuery(patient.ClinicalRecordId), ct);
        Assert.False(view.NoKnownAllergies == true && view.Allergies.Count > 0);
    }
}
