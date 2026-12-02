using System.Globalization;
using Clinical.Domain.Common;

namespace Clinical.Application.Common;

public readonly record struct ClinicalGmt6DateRange(
    DateTimeOffset? FromUtc,
    DateTimeOffset? ToExclusiveUtc,
    string? NormalizedFromDateGmt6,
    string? NormalizedToDateGmt6);

public static class ClinicalGmt6DateFilter
{
    private static readonly TimeSpan Gmt6Offset = TimeSpan.FromHours(-6);

    public static ClinicalGmt6DateRange ParseRange(string? fromDateGmt6, string? toDateGmt6)
    {
        var fromDate = ParseOptionalDate(fromDateGmt6, "fromDateGmt6");
        var toDate = ParseOptionalDate(toDateGmt6, "toDateGmt6");

        if (fromDate.HasValue && toDate.HasValue && fromDate.Value > toDate.Value)
        {
            throw new ClinicalApplicationException(
                ClinicalErrorCode.ValidationFailed,
                "fromDateGmt6 cannot be later than toDateGmt6.",
                "CLINICAL_INVALID_DATE_RANGE");
        }

        DateTimeOffset? fromUtc = fromDate.HasValue
            ? new DateTimeOffset(fromDate.Value.ToDateTime(TimeOnly.MinValue), Gmt6Offset).ToUniversalTime()
            : null;
        DateTimeOffset? toExclusiveUtc = toDate.HasValue
            ? new DateTimeOffset(toDate.Value.AddDays(1).ToDateTime(TimeOnly.MinValue), Gmt6Offset).ToUniversalTime()
            : null;

        return new ClinicalGmt6DateRange(
            fromUtc,
            toExclusiveUtc,
            fromDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            toDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }

    public static string FormatIsoGmt6(DateTimeOffset utcInstant)
    {
        var gmt6 = utcInstant.ToOffset(Gmt6Offset);
        return gmt6.ToString("yyyy-MM-dd'T'HH:mm:ss'-06:00'", CultureInfo.InvariantCulture);
    }

    private static DateOnly? ParseOptionalDate(string? value, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (DateOnly.TryParseExact(value.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            return parsed;
        }

        throw new ClinicalApplicationException(
            ClinicalErrorCode.ValidationFailed,
            $"{fieldName} must use strict yyyy-MM-dd format.",
            "CLINICAL_INVALID_DATE_RANGE");
    }
}
