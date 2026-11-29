using System.Net.Mail;
using System.Text.RegularExpressions;
using Clinical.Domain.Common;

namespace Clinical.Domain.Patients;

internal static partial class PatientAdministrativeValidation
{
    public const int CurpLength = 18;
    public const int PhoneMaxLength = 32;
    public const int EmailMaxLength = 254;

    public static string? NormalizeOptionalCurp(string? value)
    {
        var normalized = DomainTextValidation.OptionalSingleLine(value, CurpLength, "INVALID_CURP", "CURP");
        if (normalized is null)
        {
            return null;
        }

        var upper = normalized.ToUpperInvariant();
        if (upper.Length != CurpLength || !CurpPattern().IsMatch(upper))
        {
            throw new ClinicalDomainException("INVALID_CURP", "CURP must have a valid 18-character alphanumeric structure.");
        }

        return upper;
    }

    public static string? NormalizeOptionalPhone(string? value)
    {
        var normalized = DomainTextValidation.OptionalSingleLine(value, PhoneMaxLength, "INVALID_PHONE", "Phone");
        if (normalized is null)
        {
            return null;
        }

        var digitCount = CountAndValidatePhoneDigits(normalized);
        if (digitCount is < 7 or > 15)
        {
            throw new ClinicalDomainException("INVALID_PHONE", "Phone must contain between 7 and 15 digits.");
        }

        return normalized;
    }

    public static string? NormalizeOptionalEmail(string? value)
    {
        var normalized = DomainTextValidation.OptionalSingleLine(value, EmailMaxLength, "INVALID_EMAIL", "Email");
        if (normalized is null)
        {
            return null;
        }

        if (normalized.Contains('<', StringComparison.Ordinal)
            || normalized.Contains('>', StringComparison.Ordinal)
            || normalized.Any(char.IsWhiteSpace))
        {
            throw new ClinicalDomainException("INVALID_EMAIL", "Email must be a simple address without display name or whitespace.");
        }

        if (!HasValidEmailFormat(normalized))
        {
            throw new ClinicalDomainException("INVALID_EMAIL", "Email address format is invalid.");
        }

        return normalized;
    }

    private static int CountAndValidatePhoneDigits(string normalized)
    {
        var digitCount = 0;
        for (var i = 0; i < normalized.Length; i++)
        {
            var ch = normalized[i];
            if (char.IsAsciiDigit(ch))
            {
                digitCount++;
                continue;
            }

            if (ch == '+')
            {
                if (i != 0)
                {
                    throw new ClinicalDomainException("INVALID_PHONE", "Phone '+' prefix is only allowed at the beginning.");
                }

                continue;
            }

            if (!IsAllowedPhoneSeparator(ch))
            {
                throw new ClinicalDomainException("INVALID_PHONE", "Phone contains unsupported characters.");
            }
        }

        return digitCount;
    }

    private static bool IsAllowedPhoneSeparator(char ch) => ch is ' ' or '-' or '(' or ')';

    private static bool HasValidEmailFormat(string normalized)
    {
        if (!MailAddress.TryCreate(normalized, out var parsed)
            || !string.Equals(parsed.Address, normalized, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var atIndex = normalized.IndexOf('@', StringComparison.Ordinal);
        if (atIndex <= 0 || atIndex == normalized.Length - 1)
        {
            return false;
        }

        var local = normalized[..atIndex];
        var host = normalized[(atIndex + 1)..];
        return HasValidEmailPartBoundaries(local)
            && host.Contains('.', StringComparison.Ordinal)
            && HasValidEmailPartBoundaries(host);
    }

    private static bool HasValidEmailPartBoundaries(string part) =>
        !part.StartsWith('.') && !part.EndsWith('.') && !part.Contains("..", StringComparison.Ordinal);

    [GeneratedRegex("^[A-Z]{4}[0-9]{6}[A-Z]{6}[0-9A-Z]{2}$", RegexOptions.CultureInvariant)]
    private static partial Regex CurpPattern();
}
