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

        var digitCount = 0;
        for (var i = 0; i < normalized.Length; i++)
        {
            var ch = normalized[i];
            if (ch is >= '0' and <= '9')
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

            if (ch is ' ' or '-' or '(' or ')')
            {
                continue;
            }

            throw new ClinicalDomainException("INVALID_PHONE", "Phone contains unsupported characters.");
        }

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

        if (!MailAddress.TryCreate(normalized, out var parsed)
            || !string.Equals(parsed.Address, normalized, StringComparison.OrdinalIgnoreCase))
        {
            throw new ClinicalDomainException("INVALID_EMAIL", "Email address format is invalid.");
        }

        var atIndex = normalized.IndexOf('@', StringComparison.Ordinal);
        if (atIndex <= 0 || atIndex == normalized.Length - 1)
        {
            throw new ClinicalDomainException("INVALID_EMAIL", "Email address format is invalid.");
        }

        var local = normalized[..atIndex];
        var host = normalized[(atIndex + 1)..];
        if (local.StartsWith('.') || local.EndsWith('.') || local.Contains("..", StringComparison.Ordinal)
            || !host.Contains('.', StringComparison.Ordinal) || host.StartsWith('.') || host.EndsWith('.') || host.Contains("..", StringComparison.Ordinal))
        {
            throw new ClinicalDomainException("INVALID_EMAIL", "Email address format is invalid.");
        }

        return normalized;
    }

    [GeneratedRegex("^[A-Z]{4}[0-9]{6}[A-Z]{6}[0-9A-Z]{2}$", RegexOptions.CultureInvariant)]
    private static partial Regex CurpPattern();
}
