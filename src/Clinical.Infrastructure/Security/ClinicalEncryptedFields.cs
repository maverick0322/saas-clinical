namespace Clinical.Infrastructure.Security;

/// <summary>
/// Stable ASCII identifiers used inside AAD for encrypted columns.
/// Must not change across property renames without format migration.
/// </summary>
internal static class ClinicalEncryptedFields
{
    public const string PatientRecordType = "patient";
    public const string ClinicalHistoryRecordType = "clinical_history";
    public const string ClinicalHistoryBloodTypeChangeRecordType = "clinical_history_blood_type_change";
    public const string AllergyRecordType = "allergy";
    public const string MedicalHistoryEntryRecordType = "medical_history_entry";
    public const string PatientPreparationRecordType = "patient_preparation";
    public const string PatientPreparationAddendumRecordType = "patient_preparation_addendum";
    public const string ClinicalEncounterRecordType = "clinical_encounter";
    public const string ClinicalNoteRecordType = "clinical_note";
    public const string ClinicalNoteAddendumRecordType = "clinical_note_addendum";
    public const string ClinicalIndicationRecordType = "clinical_indication";

    public static class Patient
    {
        public const string BirthDate = "birth_date";
        public const string Curp = "curp";
        public const string Sex = "sex";
        public const string Gender = "gender";
        public const string MaritalStatus = "marital_status";
        public const string Occupation = "occupation";
        public const string Phone = "phone";
        public const string Email = "email";
        public const string Address = "address";
        public const string EmergencyContact = "emergency_contact";
    }

    public static class ClinicalHistory
    {
        public const string BloodType = "blood_type";
        public const string BloodTypeSource = "blood_type_source";
        public const string NoKnownAllergies = "no_known_allergies";
    }

    public static class ClinicalHistoryBloodTypeChange
    {
        public const string PreviousBloodType = "previous_blood_type";
        public const string NewBloodType = "new_blood_type";
        public const string PreviousSource = "previous_source";
        public const string Source = "source";
        public const string Reason = "reason";
    }

    public static class Allergy
    {
        public const string Allergen = "allergen";
        public const string Reaction = "reaction";
        public const string Severity = "severity";
        public const string Source = "source";
        public const string CorrectionReason = "correction_reason";
    }

    public static class MedicalHistoryEntry
    {
        public const string Category = "category";
        public const string Description = "description";
        public const string Source = "source";
        public const string CorrectionReason = "correction_reason";
    }

    public static class PatientPreparation
    {
        public const string PreliminaryNotes = "preliminary_notes";
        public const string Measurements = "measurements";
    }

    public static class PatientPreparationAddendum
    {
        public const string Reason = "reason";
        public const string Content = "content";
    }

    public static class ClinicalEncounter
    {
        public const string Reason = "reason";
    }

    public static class ClinicalNote
    {
        public const string Subjective = "subjective";
        public const string Objective = "objective";
        public const string Assessment = "assessment";
        public const string Plan = "plan";
    }

    public static class ClinicalNoteAddendum
    {
        public const string Reason = "reason";
        public const string Content = "content";
    }

    public static class ClinicalIndication
    {
        public const string Category = "category";
        public const string Description = "description";
    }
}
