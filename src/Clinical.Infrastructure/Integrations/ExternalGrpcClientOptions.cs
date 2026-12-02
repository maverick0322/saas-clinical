namespace Clinical.Infrastructure.Integrations;

public sealed class PlatformGrpcClientOptions
{
    public const string SectionName = "Platform";
    public const int DefaultTimeoutSeconds = 3;

    public string GrpcAddress { get; set; } = string.Empty;

    public string ServerCaCertificatePath { get; set; } = string.Empty;

    public string InternalServiceKeyFilePath { get; set; } = string.Empty;

    public int TimeoutSeconds { get; set; } = DefaultTimeoutSeconds;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(GrpcAddress);
}

public sealed class IdentityGrpcClientOptions
{
    public const string SectionName = "Identity";
    public const int DefaultTimeoutSeconds = 3;
    public const int MinimumServiceKeyBytes = 32;

    public string GrpcAddress { get; set; } = string.Empty;

    public string ServerCaCertificatePath { get; set; } = string.Empty;

    public string InternalServiceKeyFilePath { get; set; } = string.Empty;

    public int TimeoutSeconds { get; set; } = DefaultTimeoutSeconds;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(GrpcAddress);
}

public sealed class AgendaGrpcClientOptions
{
    public const string SectionName = "Agenda";
    public const int DefaultTimeoutSeconds = 3;
    public const int MinimumServiceKeyBytes = 32;

    public string GrpcAddress { get; set; } = string.Empty;

    public string ServerCaCertificatePath { get; set; } = string.Empty;

    public string InternalServiceKeyFilePath { get; set; } = string.Empty;

    public int TimeoutSeconds { get; set; } = DefaultTimeoutSeconds;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(GrpcAddress);
}
