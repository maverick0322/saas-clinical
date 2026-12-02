namespace Clinical.Domain.ClinicalHistory;

/// <summary>
/// Derived allergy summary state for a clinical history; never persisted redundantly.
/// </summary>
public enum AllergyStatus
{
    Unknown = 0,
    NoKnownAllergies = 1,
    HasRecordedAllergies = 2
}
