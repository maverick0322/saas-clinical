using Clinical.Application.Authorization;
using Clinical.Domain.ClinicalHistory;
using Clinical.Domain.ClinicalRecords;
using Clinical.Domain.Common;
using Clinical.Domain.Encounters;
using Clinical.Domain.Indications;
using Clinical.Domain.Notes;
using Clinical.Domain.Preparations;
using Xunit;

namespace Clinical.UnitTests;

public sealed class ClinicalCareDomainTests
{
    [Fact]
    public void TreatingSpecialistAssignment_CreateAndEnd_EnforcesInvariants()
    {
        var now = DateTimeOffset.UtcNow;
        var treating = TreatingSpecialistAssignment.Create(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), now, Guid.NewGuid());

        Assert.True(treating.IsActive);
        treating.End(now.AddMinutes(15), Guid.NewGuid());
        Assert.False(treating.IsActive);

        Assert.Throws<ClinicalDomainException>(() => treating.End(now.AddMinutes(20), Guid.NewGuid()));
        Assert.Throws<ClinicalDomainException>(() =>
            TreatingSpecialistAssignment.Rehydrate(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), now, Guid.NewGuid(), now.AddMinutes(1), null));
    }

    [Fact]
    public void AuthorizationPolicy_GrantsAccessViaPrimaryOrTreating_AndPreservesOnOtherBasis()
    {
        var specA = Guid.NewGuid();
        var specB = Guid.NewGuid();
        var aux = Guid.NewGuid();

        var ctxSpecA = new ClinicalAuthorizationContext(
            Guid.NewGuid(), specA, ClinicalOrgRole.Especialista, true, true, false, true, new HashSet<Guid>(), "c1");
        var ctxAux = new ClinicalAuthorizationContext(
            Guid.NewGuid(), aux, ClinicalOrgRole.Auxiliar, false, true, false, false, new HashSet<Guid> { specB }, "c2");

        var activeSet = new HashSet<Guid> { specA, specB };
        Assert.True(ClinicalAuthorizationPolicy.HasResourceAccess(ctxSpecA, activeSet));
        Assert.True(ClinicalAuthorizationPolicy.HasResourceAccess(ctxAux, activeSet));
        Assert.True(ClinicalAuthorizationPolicy.CanReadAssignmentHistory(ctxSpecA, activeSet));
        Assert.False(ClinicalAuthorizationPolicy.CanReadAssignmentHistory(ctxAux, activeSet));

        var withoutSpecA = new HashSet<Guid> { specB };
        Assert.False(ClinicalAuthorizationPolicy.HasResourceAccess(ctxSpecA, withoutSpecA));
        Assert.True(ClinicalAuthorizationPolicy.HasResourceAccess(ctxAux, withoutSpecA));
    }

    [Fact]
    public void PreparationMeasurements_Validates9OptionalFieldsCoherenceAndBmi()
    {
        var valid = new PreparationMeasurements(
            WeightKg: 70m,
            HeightCm: 175m,
            TemperatureCelsius: 36.6m,
            SystolicBloodPressureMmHg: 120,
            DiastolicBloodPressureMmHg: 80,
            HeartRateBpm: 72,
            RespiratoryRateRpm: 16,
            OxygenSaturationPercent: 98.5m,
            CapillaryGlucoseMgDl: 95m).Validate();

        Assert.Equal(22.86m, valid.Bmi);

        var empty = new PreparationMeasurements().Validate();
        Assert.Null(empty.Bmi);

        // Incomplete BP
        Assert.Throws<ClinicalDomainException>(() =>
            new PreparationMeasurements(SystolicBloodPressureMmHg: 120).Validate());
        // Systolic <= Diastolic
        Assert.Throws<ClinicalDomainException>(() =>
            new PreparationMeasurements(SystolicBloodPressureMmHg: 80, DiastolicBloodPressureMmHg: 80).Validate());
        // Impossible zero weight
        Assert.Throws<ClinicalDomainException>(() =>
            new PreparationMeasurements(WeightKg: 0m).Validate());
    }

    [Fact]
    public void PatientPreparation_LifecycleAndAddendum_EnforceImmutabilityAfterReview()
    {
        var now = DateTimeOffset.UtcNow;
        var prep = PatientPreparation.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "Paciente en ayuno",
            new PreparationMeasurements(WeightKg: 65m, HeightCm: 165m),
            now,
            Guid.NewGuid(),
            Guid.NewGuid());

        Assert.Equal(PreparationStatus.PendingReview, prep.Status);

        prep.UpdatePreliminary("Actualizado", new PreparationMeasurements(WeightKg: 66m, HeightCm: 165m), now.AddMinutes(5), Guid.NewGuid(), Guid.NewGuid());
        Assert.Equal("Actualizado", prep.PreliminaryNotes);

        var encId = Guid.NewGuid();
        prep.MarkReviewedAndLink(encId, now.AddMinutes(10), Guid.NewGuid(), Guid.NewGuid());
        Assert.Equal(PreparationStatus.Reviewed, prep.Status);
        Assert.Equal(encId, prep.EncounterId);

        Assert.Throws<ClinicalDomainException>(() =>
            prep.UpdatePreliminary("No permitido", null, now.AddMinutes(15), Guid.NewGuid(), Guid.NewGuid()));
        Assert.Throws<ClinicalDomainException>(() =>
            prep.MarkReviewedAndLink(Guid.NewGuid(), now.AddMinutes(15), Guid.NewGuid(), Guid.NewGuid()));

        var addendum = PatientPreparationAddendum.Create(
            Guid.NewGuid(), prep.Id, Guid.NewGuid(), now.AddMinutes(20), "Corrección peso", "Peso verificado 66.5 kg");
        Assert.Equal(prep.Id, addendum.PatientPreparationId);
    }

    [Fact]
    public void EncounterAndSoapNoteAndIndication_EnforceLifecycleAndAuthorRules()
    {
        var now = DateTimeOffset.UtcNow;
        var specId = Guid.NewGuid();
        var otherSpec = Guid.NewGuid();

        // AppointmentId empty rejected, valid non-empty AppointmentId accepted
        Assert.Throws<ClinicalDomainException>(() =>
            ClinicalEncounter.Start(Guid.NewGuid(), Guid.NewGuid(), specId, Guid.Empty, "Motivo", now, Guid.NewGuid()));
        var linkedEnc = ClinicalEncounter.Start(Guid.NewGuid(), Guid.NewGuid(), specId, Guid.NewGuid(), "Con cita", now, Guid.NewGuid());
        Assert.NotNull(linkedEnc.AppointmentId);

        var enc = ClinicalEncounter.Start(Guid.NewGuid(), Guid.NewGuid(), specId, null, "Control general", now, Guid.NewGuid());
        Assert.Equal(EncounterStatus.InProgress, enc.Status);

        // Non-author cannot finalize
        Assert.Throws<ClinicalDomainException>(() => enc.Finalize(now.AddMinutes(10), otherSpec, Guid.NewGuid()));
        enc.Finalize(now.AddMinutes(10), specId, Guid.NewGuid());
        Assert.Equal(EncounterStatus.Completed, enc.Status);
        Assert.Throws<ClinicalDomainException>(() => enc.Finalize(now.AddMinutes(15), specId, Guid.NewGuid()));

        // Flexible SOAP note: empty draft allowed, but closing empty draft rejected
        var note = ClinicalNote.CreateDraft(Guid.NewGuid(), enc.Id, specId, null, null, null, null, now.AddMinutes(12), Guid.NewGuid());
        Assert.Throws<ClinicalDomainException>(() => note.Close(now.AddMinutes(13), specId, Guid.NewGuid()));

        note.UpdateDraft(null, "TA 120/80", null, "Continuar manejo", now.AddMinutes(14), specId, Guid.NewGuid());
        Assert.Throws<ClinicalDomainException>(() => note.Close(now.AddMinutes(15), otherSpec, Guid.NewGuid()));
        note.Close(now.AddMinutes(15), specId, Guid.NewGuid());
        Assert.Equal(ClinicalNoteStatus.Closed, note.Status);

        // Closed note is immutable
        Assert.Throws<ClinicalDomainException>(() => note.UpdateDraft("x", null, null, null, now.AddMinutes(16), specId, Guid.NewGuid()));

        var addendum = ClinicalNoteAddendum.Create(Guid.NewGuid(), note.Id, specId, now.AddMinutes(20), "Aclaración", "Se agrega indicación de control en 2 semanas");
        Assert.Equal(note.Id, addendum.ClinicalNoteId);

        var ind = ClinicalIndication.Create(Guid.NewGuid(), enc.Id, specId, IndicationCategory.FollowUp, "Control en 14 días", now);
        Assert.Equal(IndicationCategory.FollowUp, ind.Category);
    }

    [Fact]
    public void ClinicalHistoryCorrections_PreserveSupersedingLinks()
    {
        var now = DateTimeOffset.UtcNow;
        var recordId = Guid.NewGuid();
        var actor = Guid.NewGuid();

        var original = Allergy.Create(Guid.NewGuid(), recordId, "Penicilina", "Rash", AllergySeverity.Moderate, ClinicalInformationSource.PatientOrRepresentativeDeclared, now, actor);
        var replacement = Allergy.CreateCorrection(Guid.NewGuid(), recordId, original.Id, "Penicilina G", "Urticaria", AllergySeverity.Severe, ClinicalInformationSource.ProfessionalRecorded, "Precisión clínica", now.AddMinutes(5), actor);
        original.MarkSuperseded(replacement.Id, now.AddMinutes(5), actor);

        Assert.False(original.IsCurrent);
        Assert.Equal(replacement.Id, original.SupersededById);
        Assert.True(replacement.IsCurrent);
        Assert.Equal(original.Id, replacement.SupersedesId);
    }

    [Fact]
    public void BloodTypeChange_TracksPreviousAndNewSource_AndRejectsInvalidEnums()
    {
        var now = DateTimeOffset.UtcNow;
        var recordId = Guid.NewGuid();
        var actor = Guid.NewGuid();

        var initial = ClinicalHistoryBloodTypeChange.Create(
            Guid.NewGuid(),
            recordId,
            previousBloodType: null,
            newBloodType: BloodType.OPositive,
            previousSource: null,
            source: ClinicalInformationSource.PatientOrRepresentativeDeclared,
            reason: null,
            utcNow: now,
            changedByAccountId: actor);

        Assert.Null(initial.PreviousBloodType);
        Assert.Null(initial.PreviousSource);
        Assert.Null(initial.Reason);

        var correction = ClinicalHistoryBloodTypeChange.Create(
            Guid.NewGuid(),
            recordId,
            previousBloodType: BloodType.OPositive,
            newBloodType: BloodType.APositive,
            previousSource: ClinicalInformationSource.PatientOrRepresentativeDeclared,
            source: ClinicalInformationSource.ProfessionalRecorded,
            reason: "Laboratorio",
            utcNow: now.AddMinutes(1),
            changedByAccountId: actor);

        Assert.Equal(ClinicalInformationSource.PatientOrRepresentativeDeclared, correction.PreviousSource);
        Assert.Equal(ClinicalInformationSource.ProfessionalRecorded, correction.Source);

        Assert.Throws<ClinicalDomainException>(() => ClinicalHistoryBloodTypeChange.Create(
            Guid.NewGuid(),
            recordId,
            BloodType.OPositive,
            null,
            ClinicalInformationSource.ProfessionalRecorded,
            ClinicalInformationSource.PatientOrRepresentativeDeclared,
            null,
            now.AddMinutes(2),
            actor));

        Assert.Throws<ClinicalDomainException>(() => ClinicalHistory.Rehydrate(
            recordId,
            BloodType.OPositive,
            now,
            actor,
            null,
            null,
            null,
            now,
            actor,
            null,
            null,
            Guid.NewGuid(),
            (ClinicalInformationSource)999));
    }
}
