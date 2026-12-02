using Clinical.Domain.Common;

namespace Clinical.Domain.Patients;

/// <summary>
/// Optional initial emergency contact value object for a patient.
/// </summary>
public sealed record EmergencyContact
{
    public const int NameMaxLength = 200;
    public const int RelationshipMaxLength = 80;

    private EmergencyContact(string name, string? relationship, string? phone)
    {
        Name = name;
        Relationship = relationship;
        Phone = phone;
    }

    public string Name { get; }
    public string? Relationship { get; }
    public string? Phone { get; }

    public static EmergencyContact? Create(string? name, string? relationship, string? phone)
    {
        var nName = DomainTextValidation.OptionalSingleLine(name, NameMaxLength, "INVALID_EMERGENCY_CONTACT_NAME", "Emergency contact name");
        var nRelationship = DomainTextValidation.OptionalSingleLine(relationship, RelationshipMaxLength, "INVALID_EMERGENCY_CONTACT_RELATIONSHIP", "Emergency contact relationship");
        var nPhone = PatientAdministrativeValidation.NormalizeOptionalPhone(phone);

        if (nName is null && nRelationship is null && nPhone is null)
        {
            return null;
        }

        if (nName is null)
        {
            throw new ClinicalDomainException(
                "EMERGENCY_CONTACT_NAME_REQUIRED",
                "Emergency contact name is required when relationship or phone is provided.");
        }

        return new EmergencyContact(nName, nRelationship, nPhone);
    }
}
