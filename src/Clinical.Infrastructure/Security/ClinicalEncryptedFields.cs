namespace Clinical.Infrastructure.Security;

/// <summary>
/// Stable ASCII identifiers used inside AAD for encrypted columns.
/// Must not change across property renames without format migration.
/// </summary>
internal static class ClinicalEncryptedFields
{
    public const string PatientRecordType = "patient";
    public const string ClinicalHistoryRecordType = "clinical_history";
    public const string AllergyRecordType = "allergy";
    public const string MedicalHistoryEntryRecordType = "medical_history_entry";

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
        public const string NoKnownAllergies = "no_known_allergies";
    }

    public static class Allergy
    {
        public const string Allergen = "allergen";
        public const string Reaction = "reaction";
        public const string Severity = "severity";
        public const string Source = "source";
    }

    public static class MedicalHistoryEntry
    {
        public const string Category = "category";
        public const string Description = "description";
        public const string Source = "source";
    }
}
