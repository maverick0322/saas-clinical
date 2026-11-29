using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clinical.Application.Common;
using Clinical.Domain.ClinicalHistory;
using Clinical.Domain.Patients;

namespace Clinical.Infrastructure.Security;

internal static class ClinicalFieldSerializer
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false
    };

    public static byte[] SerializeUtf8(string value) => Encoding.UTF8.GetBytes(value);

    public static string DeserializeUtf8(byte[] bytes) => Encoding.UTF8.GetString(bytes);

    public static byte[] SerializeDateOnly(DateOnly value) =>
        Encoding.UTF8.GetBytes(value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    public static DateOnly DeserializeDateOnly(byte[] bytes)
    {
        var raw = Encoding.UTF8.GetString(bytes);
        if (!DateOnly.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.CryptographicIntegrityFailure,
                "Decrypted date payload is not in expected ISO format.");
        }

        return date;
    }

    public static byte[] SerializeTrueFlag() => "true"u8.ToArray();

    public static bool DeserializeTrueFlag(byte[] bytes)
    {
        var raw = Encoding.UTF8.GetString(bytes);
        if (!string.Equals(raw, "true", StringComparison.Ordinal))
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.CryptographicIntegrityFailure,
                "Decrypted boolean declaration payload is invalid.");
        }

        return true;
    }

    public static byte[] SerializeSex(Sex value) => Encoding.UTF8.GetBytes(value switch
    {
        Sex.Male => "M",
        Sex.Female => "F",
        Sex.Intersex => "I",
        Sex.Unspecified => "U",
        _ => throw new ClinicalApplicationException(ClinicalErrorCode.ValidationFailed, "Unsupported Sex value.")
    });

    public static Sex DeserializeSex(byte[] bytes) => Encoding.UTF8.GetString(bytes) switch
    {
        "M" => Sex.Male,
        "F" => Sex.Female,
        "I" => Sex.Intersex,
        "U" => Sex.Unspecified,
        _ => throw new ClinicalApplicationException(ClinicalErrorCode.CryptographicIntegrityFailure, "Decrypted Sex code is invalid.")
    };

    public static byte[] SerializeMaritalStatus(MaritalStatus value) => Encoding.UTF8.GetBytes(value switch
    {
        MaritalStatus.Single => "SINGLE",
        MaritalStatus.Married => "MARRIED",
        MaritalStatus.Cohabiting => "COHABITING",
        MaritalStatus.Separated => "SEPARATED",
        MaritalStatus.Divorced => "DIVORCED",
        MaritalStatus.Widowed => "WIDOWED",
        MaritalStatus.Other => "OTHER",
        MaritalStatus.Unspecified => "UNSPECIFIED",
        _ => throw new ClinicalApplicationException(ClinicalErrorCode.ValidationFailed, "Unsupported MaritalStatus value.")
    });

    public static MaritalStatus DeserializeMaritalStatus(byte[] bytes) => Encoding.UTF8.GetString(bytes) switch
    {
        "SINGLE" => MaritalStatus.Single,
        "MARRIED" => MaritalStatus.Married,
        "COHABITING" => MaritalStatus.Cohabiting,
        "SEPARATED" => MaritalStatus.Separated,
        "DIVORCED" => MaritalStatus.Divorced,
        "WIDOWED" => MaritalStatus.Widowed,
        "OTHER" => MaritalStatus.Other,
        "UNSPECIFIED" => MaritalStatus.Unspecified,
        _ => throw new ClinicalApplicationException(ClinicalErrorCode.CryptographicIntegrityFailure, "Decrypted MaritalStatus code is invalid.")
    };

    public static byte[] SerializeBloodType(BloodType value) => Encoding.UTF8.GetBytes(value switch
    {
        BloodType.APositive => "A+",
        BloodType.ANegative => "A-",
        BloodType.BPositive => "B+",
        BloodType.BNegative => "B-",
        BloodType.ABPositive => "AB+",
        BloodType.ABNegative => "AB-",
        BloodType.OPositive => "O+",
        BloodType.ONegative => "O-",
        _ => throw new ClinicalApplicationException(ClinicalErrorCode.ValidationFailed, "Unsupported BloodType value.")
    });

    public static BloodType DeserializeBloodType(byte[] bytes) => Encoding.UTF8.GetString(bytes) switch
    {
        "A+" => BloodType.APositive,
        "A-" => BloodType.ANegative,
        "B+" => BloodType.BPositive,
        "B-" => BloodType.BNegative,
        "AB+" => BloodType.ABPositive,
        "AB-" => BloodType.ABNegative,
        "O+" => BloodType.OPositive,
        "O-" => BloodType.ONegative,
        _ => throw new ClinicalApplicationException(ClinicalErrorCode.CryptographicIntegrityFailure, "Decrypted BloodType code is invalid.")
    };

    public static byte[] SerializeAllergySeverity(AllergySeverity value) => Encoding.UTF8.GetBytes(value switch
    {
        AllergySeverity.Mild => "MILD",
        AllergySeverity.Moderate => "MODERATE",
        AllergySeverity.Severe => "SEVERE",
        _ => throw new ClinicalApplicationException(ClinicalErrorCode.ValidationFailed, "Unsupported AllergySeverity value.")
    });

    public static AllergySeverity DeserializeAllergySeverity(byte[] bytes) => Encoding.UTF8.GetString(bytes) switch
    {
        "MILD" => AllergySeverity.Mild,
        "MODERATE" => AllergySeverity.Moderate,
        "SEVERE" => AllergySeverity.Severe,
        _ => throw new ClinicalApplicationException(ClinicalErrorCode.CryptographicIntegrityFailure, "Decrypted AllergySeverity code is invalid.")
    };

    public static byte[] SerializeInformationSource(ClinicalInformationSource value) => Encoding.UTF8.GetBytes(value switch
    {
        ClinicalInformationSource.PatientOrRepresentativeDeclared => "DECLARED",
        ClinicalInformationSource.ProfessionalRecorded => "PROFESSIONAL",
        _ => throw new ClinicalApplicationException(ClinicalErrorCode.ValidationFailed, "Unsupported ClinicalInformationSource value.")
    });

    public static ClinicalInformationSource DeserializeInformationSource(byte[] bytes) => Encoding.UTF8.GetString(bytes) switch
    {
        "DECLARED" => ClinicalInformationSource.PatientOrRepresentativeDeclared,
        "PROFESSIONAL" => ClinicalInformationSource.ProfessionalRecorded,
        _ => throw new ClinicalApplicationException(ClinicalErrorCode.CryptographicIntegrityFailure, "Decrypted ClinicalInformationSource code is invalid.")
    };

    public static byte[] SerializeMedicalHistoryCategory(MedicalHistoryCategory value) => Encoding.UTF8.GetBytes(value switch
    {
        MedicalHistoryCategory.PersonalPathological => "PERSONAL_PATHOLOGICAL",
        MedicalHistoryCategory.PersonalNonPathological => "PERSONAL_NON_PATHOLOGICAL",
        MedicalHistoryCategory.Surgical => "SURGICAL",
        MedicalHistoryCategory.Family => "FAMILY",
        MedicalHistoryCategory.UsualMedication => "USUAL_MEDICATION",
        _ => throw new ClinicalApplicationException(ClinicalErrorCode.ValidationFailed, "Unsupported MedicalHistoryCategory value.")
    });

    public static MedicalHistoryCategory DeserializeMedicalHistoryCategory(byte[] bytes) => Encoding.UTF8.GetString(bytes) switch
    {
        "PERSONAL_PATHOLOGICAL" => MedicalHistoryCategory.PersonalPathological,
        "PERSONAL_NON_PATHOLOGICAL" => MedicalHistoryCategory.PersonalNonPathological,
        "SURGICAL" => MedicalHistoryCategory.Surgical,
        "FAMILY" => MedicalHistoryCategory.Family,
        "USUAL_MEDICATION" => MedicalHistoryCategory.UsualMedication,
        _ => throw new ClinicalApplicationException(ClinicalErrorCode.CryptographicIntegrityFailure, "Decrypted MedicalHistoryCategory code is invalid.")
    };

    public static byte[] SerializeAddress(PatientAddress address)
    {
        var payload = new AddressPayload(
            address.Street,
            address.ExteriorNumber,
            address.InteriorNumber,
            address.Neighborhood,
            address.Municipality,
            address.State,
            address.PostalCode,
            address.Country);

        return JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
    }

    public static PatientAddress DeserializeAddress(byte[] bytes)
    {
        AddressPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<AddressPayload>(bytes, JsonOptions);
        }
        catch (JsonException)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.CryptographicIntegrityFailure,
                "Decrypted address payload is invalid JSON.");
        }

        if (payload is null)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.CryptographicIntegrityFailure,
                "Decrypted address payload cannot be null.");
        }

        return PatientAddress.Create(
            payload.Street,
            payload.ExteriorNumber,
            payload.InteriorNumber,
            payload.Neighborhood,
            payload.Municipality,
            payload.State,
            payload.PostalCode,
            payload.Country)
            ?? throw new ClinicalApplicationException(
                ClinicalErrorCode.CryptographicIntegrityFailure,
                "Decrypted address payload contained no valid fields.");
    }

    public static byte[] SerializeEmergencyContact(EmergencyContact contact)
    {
        var payload = new EmergencyContactPayload(contact.Name, contact.Relationship, contact.Phone);
        return JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
    }

    public static EmergencyContact DeserializeEmergencyContact(byte[] bytes)
    {
        EmergencyContactPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<EmergencyContactPayload>(bytes, JsonOptions);
        }
        catch (JsonException)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.CryptographicIntegrityFailure,
                "Decrypted emergency contact payload is invalid JSON.");
        }

        if (payload is null)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.CryptographicIntegrityFailure,
                "Decrypted emergency contact payload cannot be null.");
        }

        return EmergencyContact.Create(payload.Name, payload.Relationship, payload.Phone)
            ?? throw new ClinicalApplicationException(
                ClinicalErrorCode.CryptographicIntegrityFailure,
                "Decrypted emergency contact payload contained no valid fields.");
    }

    private sealed record AddressPayload(
        string? Street,
        string? ExteriorNumber,
        string? InteriorNumber,
        string? Neighborhood,
        string? Municipality,
        string? State,
        string? PostalCode,
        string? Country);

    private sealed record EmergencyContactPayload(
        string? Name,
        string? Relationship,
        string? Phone);
}
