using System.Globalization;
using System.Text.RegularExpressions;
using Clinical.Domain.Common;

namespace Clinical.Domain.Patients;

/// <summary>
/// Validates and formats clinic-scoped administrative patient codes (<c>PAC-000001</c>).
/// </summary>
public static partial class PatientCode
{
    public const int MaxLength = 24;
    public const string Prefix = "PAC-";

    public static string Format(long sequenceValue)
    {
        if (sequenceValue < 1)
        {
            throw new ClinicalDomainException("INVALID_PATIENT_CODE_SEQUENCE", "Patient code sequence value must be positive.");
        }

        var code = $"{Prefix}{sequenceValue.ToString("D6", CultureInfo.InvariantCulture)}";
        if (code.Length > MaxLength)
        {
            throw new ClinicalDomainException("INVALID_PATIENT_CODE", "Formatted patient code exceeds maximum length.");
        }

        return code;
    }

    public static string Validate(string? value)
    {
        var trimmed = DomainTextValidation.RequireSingleLine(value, MaxLength, "INVALID_PATIENT_CODE", "Patient code");
        if (!PatientCodePattern().IsMatch(trimmed))
        {
            throw new ClinicalDomainException("INVALID_PATIENT_CODE", "Patient code must match PAC- followed by 6 to 19 digits.");
        }

        return trimmed;
    }

    public static bool LooksLikePatientCode(string? value) =>
        !string.IsNullOrWhiteSpace(value) && PatientCodePattern().IsMatch(value.Trim());

    [GeneratedRegex("^PAC-[0-9]{6,19}$", RegexOptions.CultureInvariant)]
    private static partial Regex PatientCodePattern();
}
