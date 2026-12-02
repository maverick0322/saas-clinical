using Clinical.Domain.Common;

namespace Clinical.Domain.Patients;

/// <summary>
/// Optional administrative address value object for a patient.
/// </summary>
public sealed record PatientAddress
{
    public const int StreetMaxLength = 150;
    public const int ExteriorNumberMaxLength = 30;
    public const int InteriorNumberMaxLength = 30;
    public const int NeighborhoodMaxLength = 100;
    public const int MunicipalityMaxLength = 100;
    public const int StateMaxLength = 100;
    public const int PostalCodeMaxLength = 20;
    public const int CountryMaxLength = 100;

    private PatientAddress(
        string? street,
        string? exteriorNumber,
        string? interiorNumber,
        string? neighborhood,
        string? municipality,
        string? state,
        string? postalCode,
        string? country)
    {
        Street = street;
        ExteriorNumber = exteriorNumber;
        InteriorNumber = interiorNumber;
        Neighborhood = neighborhood;
        Municipality = municipality;
        State = state;
        PostalCode = postalCode;
        Country = country;
    }

    public string? Street { get; }
    public string? ExteriorNumber { get; }
    public string? InteriorNumber { get; }
    public string? Neighborhood { get; }
    public string? Municipality { get; }
    public string? State { get; }
    public string? PostalCode { get; }
    public string? Country { get; }

    public static PatientAddress? Create(
        string? street,
        string? exteriorNumber,
        string? interiorNumber,
        string? neighborhood,
        string? municipality,
        string? state,
        string? postalCode,
        string? country)
    {
        var nStreet = DomainTextValidation.OptionalSingleLine(street, StreetMaxLength, "INVALID_ADDRESS_STREET", "Street");
        var nExt = DomainTextValidation.OptionalSingleLine(exteriorNumber, ExteriorNumberMaxLength, "INVALID_ADDRESS_EXTERIOR_NUMBER", "Exterior number");
        var nInt = DomainTextValidation.OptionalSingleLine(interiorNumber, InteriorNumberMaxLength, "INVALID_ADDRESS_INTERIOR_NUMBER", "Interior number");
        var nNeighborhood = DomainTextValidation.OptionalSingleLine(neighborhood, NeighborhoodMaxLength, "INVALID_ADDRESS_NEIGHBORHOOD", "Neighborhood");
        var nMunicipality = DomainTextValidation.OptionalSingleLine(municipality, MunicipalityMaxLength, "INVALID_ADDRESS_MUNICIPALITY", "Municipality");
        var nState = DomainTextValidation.OptionalSingleLine(state, StateMaxLength, "INVALID_ADDRESS_STATE", "State");
        var nPostalCode = DomainTextValidation.OptionalSingleLine(postalCode, PostalCodeMaxLength, "INVALID_ADDRESS_POSTAL_CODE", "Postal code");
        var nCountry = DomainTextValidation.OptionalSingleLine(country, CountryMaxLength, "INVALID_ADDRESS_COUNTRY", "Country");

        if (nStreet is null
            && nExt is null
            && nInt is null
            && nNeighborhood is null
            && nMunicipality is null
            && nState is null
            && nPostalCode is null
            && nCountry is null)
        {
            return null;
        }

        return new PatientAddress(nStreet, nExt, nInt, nNeighborhood, nMunicipality, nState, nPostalCode, nCountry);
    }
}
