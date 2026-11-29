using Clinical.Domain.ClinicalHistory;
using Clinical.Domain.Common;
using Xunit;

namespace Clinical.UnitTests;

public sealed class ClinicalHistoryDomainTests
{
    private static readonly DateTimeOffset FixedUtcNow = new(2026, 11, 28, 18, 0, 0, TimeSpan.Zero);
    private static readonly Guid RecordId = Guid.Parse("01936000-0000-7000-8000-000000000100");
    private static readonly Guid ActorId = Guid.Parse("11111111-1111-7111-8111-111111111111");

    [Fact]
    public void BloodType_CanBeRecordedEditedAndClearedBackToUnknown_WithTraceability()
    {
        var history = ClinicalHistory.Create(RecordId, FixedUtcNow, ActorId, Guid.CreateVersion7());
        Assert.Null(history.BloodType);
        Assert.Equal(AllergyStatus.Unknown, history.ResolveAllergyStatus(0));

        var t1 = FixedUtcNow.AddMinutes(5);
        var stamp1 = Guid.CreateVersion7();
        history.RecordBloodType(BloodType.OPositive, t1, ActorId, stamp1);
        Assert.Equal(BloodType.OPositive, history.BloodType);
        Assert.Equal(t1, history.BloodTypeRecordedAt);
        Assert.Equal(ActorId, history.BloodTypeRecordedBy);
        Assert.Equal(stamp1, history.ConcurrencyStamp);

        var t2 = FixedUtcNow.AddMinutes(10);
        var secondActor = Guid.Parse("22222222-2222-7222-8222-222222222222");
        history.RecordBloodType(null, t2, secondActor, Guid.CreateVersion7());
        Assert.Null(history.BloodType);
        Assert.Equal(t2, history.BloodTypeRecordedAt);
        Assert.Equal(secondActor, history.BloodTypeRecordedBy);
    }

    [Fact]
    public void AllergyDeclaration_CoexistsWithZeroAllergies_AndInvalidatesWhenAllergyRecorded()
    {
        var history = ClinicalHistory.Create(RecordId, FixedUtcNow, ActorId, Guid.CreateVersion7());
        history.DeclareNoKnownAllergies(existingAllergyCount: 0, FixedUtcNow.AddMinutes(1), ActorId, Guid.CreateVersion7());

        Assert.True(history.NoKnownAllergies);
        Assert.Equal(AllergyStatus.NoKnownAllergies, history.ResolveAllergyStatus(0));

        var beforeTouchStamp = history.ConcurrencyStamp;
        history.TouchForNewAllergy(FixedUtcNow.AddMinutes(2), ActorId, Guid.CreateVersion7());

        Assert.Null(history.NoKnownAllergies);
        Assert.Null(history.NoKnownAllergiesRecordedAt);
        Assert.Null(history.NoKnownAllergiesRecordedBy);
        Assert.NotEqual(beforeTouchStamp, history.ConcurrencyStamp);
        Assert.Equal(AllergyStatus.HasRecordedAllergies, history.ResolveAllergyStatus(1));
    }

    [Fact]
    public void DeclareNoKnownAllergies_WhenAllergiesExist_ThrowsBusinessViolation()
    {
        var history = ClinicalHistory.Create(RecordId, FixedUtcNow, ActorId, Guid.CreateVersion7());

        var ex = Assert.Throws<ClinicalDomainException>(() =>
            history.DeclareNoKnownAllergies(existingAllergyCount: 1, FixedUtcNow.AddMinutes(1), ActorId, Guid.CreateVersion7()));

        Assert.Equal("ALLERGIES_ALREADY_RECORDED", ex.Code);
    }

    [Fact]
    public void Rehydrate_NoKnownAllergiesFalseOrMissingTraceability_IsRejected()
    {
        Assert.Throws<ClinicalDomainException>(() =>
            ClinicalHistory.Rehydrate(
                RecordId,
                null,
                null,
                null,
                false,
                FixedUtcNow,
                ActorId,
                FixedUtcNow,
                ActorId,
                null,
                null,
                Guid.CreateVersion7()));

        Assert.Throws<ClinicalDomainException>(() =>
            ClinicalHistory.Rehydrate(
                RecordId,
                null,
                null,
                null,
                true,
                null,
                null,
                FixedUtcNow,
                ActorId,
                null,
                null,
                Guid.CreateVersion7()));
    }

    [Fact]
    public void AllergyAndMedicalHistoryEntry_ValidateAllCategoriesAndSources()
    {
        var allergy = Allergy.Create(
            Guid.CreateVersion7(),
            RecordId,
            "Penicilina",
            "Urticaria\r\ngeneralizada",
            null,
            ClinicalInformationSource.PatientOrRepresentativeDeclared,
            FixedUtcNow,
            ActorId);

        Assert.Equal("Urticaria\ngeneralizada", allergy.Reaction);
        Assert.Null(allergy.Severity);

        foreach (var category in Enum.GetValues<MedicalHistoryCategory>())
        {
            var entry = MedicalHistoryEntry.Create(
                Guid.CreateVersion7(),
                RecordId,
                category,
                $"Entrada de prueba {category}",
                ClinicalInformationSource.ProfessionalRecorded,
                FixedUtcNow,
                ActorId);

            Assert.Equal(category, entry.Category);
        }

        Assert.Throws<ClinicalDomainException>(() =>
            Allergy.Create(
                Guid.CreateVersion7(),
                RecordId,
                "   ",
                null,
                AllergySeverity.Mild,
                ClinicalInformationSource.ProfessionalRecorded,
                FixedUtcNow,
                ActorId));

        Assert.Throws<ClinicalDomainException>(() =>
            MedicalHistoryEntry.Create(
                Guid.CreateVersion7(),
                RecordId,
                MedicalHistoryCategory.Surgical,
                "Texto\u0000inválido",
                ClinicalInformationSource.ProfessionalRecorded,
                FixedUtcNow,
                ActorId));
    }
}
