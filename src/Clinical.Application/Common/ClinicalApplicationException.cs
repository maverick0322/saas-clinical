namespace Clinical.Application.Common;

/// <summary>
/// Controlled application/infrastructure error without sensitive data, DSNs, or raw keys.
/// </summary>
public sealed class ClinicalApplicationException : Exception
{
    public ClinicalApplicationException(ClinicalErrorCode errorCode, string message)
        : base(message)
    {
        ErrorCode = errorCode;
    }

    public ClinicalApplicationException(ClinicalErrorCode errorCode, string message, Exception innerException)
        : base(message, innerException)
    {
        ErrorCode = errorCode;
    }

    public ClinicalErrorCode ErrorCode { get; }
}
