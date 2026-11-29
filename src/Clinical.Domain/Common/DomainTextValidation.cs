namespace Clinical.Domain.Common;

internal static class DomainTextValidation
{
    public static string RequireSingleLine(string? value, int maxLength, string code, string fieldLabel)
    {
        var normalized = OptionalSingleLine(value, maxLength, code, fieldLabel);
        if (normalized is null)
        {
            throw new ClinicalDomainException(code, $"{fieldLabel} is required.");
        }

        return normalized;
    }

    public static string? OptionalSingleLine(string? value, int maxLength, string code, string fieldLabel)
    {
        if (value is null)
        {
            return null;
        }

        var trimmed = value.Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        if (trimmed.Length > maxLength)
        {
            throw new ClinicalDomainException(code, $"{fieldLabel} exceeds maximum length of {maxLength}.");
        }

        foreach (var ch in trimmed)
        {
            if (char.IsControl(ch))
            {
                throw new ClinicalDomainException(code, $"{fieldLabel} contains invalid control characters.");
            }
        }

        return trimmed;
    }

    public static string RequireMultiLine(string? value, int maxLength, string code, string fieldLabel)
    {
        var normalized = OptionalMultiLine(value, maxLength, code, fieldLabel);
        if (normalized is null)
        {
            throw new ClinicalDomainException(code, $"{fieldLabel} is required.");
        }

        return normalized;
    }

    public static string? OptionalMultiLine(string? value, int maxLength, string code, string fieldLabel)
    {
        if (value is null)
        {
            return null;
        }

        var normalizedLineEndings = value
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');

        var trimmed = normalizedLineEndings.Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        if (trimmed.Length > maxLength)
        {
            throw new ClinicalDomainException(code, $"{fieldLabel} exceeds maximum length of {maxLength}.");
        }

        foreach (var ch in trimmed)
        {
            if (char.IsControl(ch) && ch != '\n')
            {
                throw new ClinicalDomainException(code, $"{fieldLabel} contains invalid control characters.");
            }
        }

        return trimmed;
    }

    public static Guid RequireNonEmptyGuid(Guid value, string code, string fieldLabel)
    {
        if (value == Guid.Empty)
        {
            throw new ClinicalDomainException(code, $"{fieldLabel} cannot be empty.");
        }

        return value;
    }
}
