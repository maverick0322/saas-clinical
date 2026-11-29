namespace Clinical.Domain.Common;

/// <summary>
/// Represents a clinical domain invariant or validation violation with a controlled error code.
/// </summary>
public sealed class ClinicalDomainException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
