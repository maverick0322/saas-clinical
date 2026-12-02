namespace Clinical.Application.Common;

/// <summary>
/// Controlled application/infrastructure error without sensitive data, DSNs, or raw keys.
/// </summary>
public sealed class ClinicalApplicationException : Exception
{
    public ClinicalApplicationException(
        ClinicalErrorCode errorCode,
        string message,
        string? stableErrorCode = null)
        : base(message)
    {
        ErrorCode = errorCode;
        StableErrorCode = stableErrorCode;
    }

    public ClinicalApplicationException(
        ClinicalErrorCode errorCode,
        string message,
        Exception innerException,
        string? stableErrorCode = null)
        : base(message, innerException)
    {
        ErrorCode = errorCode;
        StableErrorCode = stableErrorCode;
    }

    public ClinicalErrorCode ErrorCode { get; }

    public string? StableErrorCode { get; }
}
