namespace Clinical.Domain.Common;

/// <summary>
/// Provides UTC normalization and fixed GMT-6 clinic calendar semantics.
/// </summary>
public static class ClinicalClock
{
    public static readonly TimeSpan ClinicUtcOffset = TimeSpan.FromHours(-6);

    public static DateTimeOffset NormalizeUtc(DateTimeOffset value) => value.ToUniversalTime();

    public static DateOnly TodayInClinicTime(DateTimeOffset utcNow) =>
        DateOnly.FromDateTime(utcNow.ToUniversalTime().ToOffset(ClinicUtcOffset).DateTime);
}
