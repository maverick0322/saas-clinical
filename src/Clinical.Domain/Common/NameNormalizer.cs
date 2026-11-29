using System.Globalization;
using System.Text;

namespace Clinical.Domain.Common;

/// <summary>
/// Derives full patient names and accent-insensitive normalized search strings.
/// </summary>
public static class NameNormalizer
{
    public static string BuildFullName(string givenNames, string? firstSurname, string? secondSurname)
    {
        var parts = new List<string>(3) { givenNames.Trim() };
        if (!string.IsNullOrWhiteSpace(firstSurname))
        {
            parts.Add(firstSurname.Trim());
        }

        if (!string.IsNullOrWhiteSpace(secondSurname))
        {
            parts.Add(secondSurname.Trim());
        }

        return string.Join(' ', parts);
    }

    public static string BuildSearchName(string givenNames, string? firstSurname, string? secondSurname) =>
        NormalizeForSearch(BuildFullName(givenNames, firstSurname, secondSurname));

    public static string NormalizeForSearch(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var decomposed = value.Trim().Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        var previousWasSpace = false;

        foreach (var ch in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (category == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsWhiteSpace(ch))
            {
                if (!previousWasSpace && builder.Length > 0)
                {
                    builder.Append(' ');
                    previousWasSpace = true;
                }

                continue;
            }

            builder.Append(char.ToLowerInvariant(ch));
            previousWasSpace = false;
        }

        if (builder.Length > 0 && builder[^1] == ' ')
        {
            builder.Length--;
        }

        return builder.ToString().Normalize(NormalizationForm.FormC);
    }

    public static IReadOnlyList<string> TokenizeSearchQuery(string? query)
    {
        var normalized = NormalizeForSearch(query);
        if (normalized.Length == 0)
        {
            return [];
        }

        return normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}
