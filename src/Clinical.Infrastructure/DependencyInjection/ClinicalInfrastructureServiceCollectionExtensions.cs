using Clinical.Application.Common;
using Clinical.Application.Features.ClinicalHistory.AddAllergy;
using Clinical.Application.Features.ClinicalHistory.AddMedicalHistoryEntry;
using Clinical.Application.Features.ClinicalHistory.DeclareNoKnownAllergies;
using Clinical.Application.Features.ClinicalHistory.GetClinicalHistory;
using Clinical.Application.Features.ClinicalHistory.RecordBloodType;
using Clinical.Application.Features.Patients.CheckDuplicatePatients;
using Clinical.Application.Features.Patients.GetPatient;
using Clinical.Application.Features.Patients.RegisterPatient;
using Clinical.Application.Features.Patients.SearchPatients;
using Clinical.Application.Features.Patients.UpdatePatientAdministrative;
using Clinical.Application.Features.Tenants.EnsureClinicalTenantReady;
using Clinical.Infrastructure.Multitenancy;
using Clinical.Infrastructure.Persistence;
using Clinical.Infrastructure.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Clinical.Infrastructure.DependencyInjection;

/// <summary>
/// Composition root registration for Clinical application handlers and multitenant persistence.
/// Does not open database connections or run migrations at startup.
/// </summary>
public static class ClinicalInfrastructureServiceCollectionExtensions
{
    public static IServiceCollection AddClinicalCore(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddSingleton(TimeProvider.System);
        ConfigureTenantDatabasesOptions(services, configuration);
        ConfigureTenantEncryptionOptions(services, configuration);

        services.AddSingleton<ITenantDestinationPolicy, StandardCnpgDestinationPolicy>();
        services.AddSingleton<PostgreSqlTlsTrustResolver>();
        services.AddSingleton<ITenantConnectionResolver, FileSystemTenantConnectionResolver>();
        services.AddSingleton<ITenantKeyResolver, FileSystemTenantKeyResolver>();
        services.AddSingleton<AesGcmFieldEncryptor>();
        services.AddSingleton<ClinicalFieldProtector>();
        services.AddSingleton<TenantDatabaseSessionFactory>();

        services.AddScoped<IClinicalTenantPreparer, PostgreSqlClinicalTenantPreparer>();
        services.AddScoped<EnsureClinicalTenantReadyHandler>();

        services.AddScoped<IPatientPersistence, EfPatientPersistence>();
        services.AddScoped<IClinicalHistoryPersistence, EfClinicalHistoryPersistence>();

        services.AddScoped<RegisterPatientHandler>();
        services.AddScoped<CheckDuplicatePatientsHandler>();
        services.AddScoped<SearchPatientsHandler>();
        services.AddScoped<GetPatientHandler>();
        services.AddScoped<UpdatePatientAdministrativeHandler>();

        services.AddScoped<GetClinicalHistoryHandler>();
        services.AddScoped<RecordBloodTypeHandler>();
        services.AddScoped<DeclareNoKnownAllergiesHandler>();
        services.AddScoped<AddAllergyHandler>();
        services.AddScoped<AddMedicalHistoryEntryHandler>();

        return services;
    }

    private static void ConfigureTenantDatabasesOptions(
        IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<TenantDatabasesOptions>(options =>
        {
            const string s = TenantDatabasesOptions.SectionName;
            options.SecretsDirectory = ReadOrDefault(configuration[$"{s}:{nameof(TenantDatabasesOptions.SecretsDirectory)}"], options.SecretsDirectory);
            options.TrustDirectory = ReadOrDefault(configuration[$"{s}:{nameof(TenantDatabasesOptions.TrustDirectory)}"], options.TrustDirectory);
            options.CommonCaFileName = ReadOrDefault(configuration[$"{s}:{nameof(TenantDatabasesOptions.CommonCaFileName)}"], options.CommonCaFileName);
            options.ServiceDnsSuffix = ReadOrDefault(configuration[$"{s}:{nameof(TenantDatabasesOptions.ServiceDnsSuffix)}"], options.ServiceDnsSuffix);

            if (int.TryParse(configuration[$"{s}:{nameof(TenantDatabasesOptions.AllowedPort)}"], out var allowedPort))
            {
                options.AllowedPort = allowedPort;
            }

            if (int.TryParse(configuration[$"{s}:{nameof(TenantDatabasesOptions.PreparationLockTimeoutSeconds)}"], out var lockTimeout))
            {
                options.PreparationLockTimeoutSeconds = lockTimeout;
            }

            ConfigureLegacyTlsExceptionOptions(options.LegacyLabException, configuration, $"{s}:{nameof(TenantDatabasesOptions.LegacyLabException)}");
        });
    }

    private static void ConfigureLegacyTlsExceptionOptions(
        TenantLegacyTlsExceptionOptions legacy,
        IConfiguration configuration,
        string prefix)
    {
        if (bool.TryParse(configuration[$"{prefix}:{nameof(TenantLegacyTlsExceptionOptions.Enabled)}"], out var enabled))
        {
            legacy.Enabled = enabled;
        }

        if (Guid.TryParse(configuration[$"{prefix}:{nameof(TenantLegacyTlsExceptionOptions.TenantId)}"], out var tenantId))
        {
            legacy.TenantId = tenantId;
        }

        legacy.ExpectedHost = ReadOrDefault(configuration[$"{prefix}:{nameof(TenantLegacyTlsExceptionOptions.ExpectedHost)}"], legacy.ExpectedHost);
        legacy.ExpectedInfrastructureResourceRef = ReadOrDefault(
            configuration[$"{prefix}:{nameof(TenantLegacyTlsExceptionOptions.ExpectedInfrastructureResourceRef)}"],
            legacy.ExpectedInfrastructureResourceRef);
        legacy.CaFileName = ReadOrDefault(configuration[$"{prefix}:{nameof(TenantLegacyTlsExceptionOptions.CaFileName)}"], legacy.CaFileName);
    }

    private static void ConfigureTenantEncryptionOptions(
        IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<TenantEncryptionOptions>(options =>
        {
            var keysDirectory = configuration[$"{TenantEncryptionOptions.SectionName}:{nameof(TenantEncryptionOptions.KeysDirectory)}"];
            if (!string.IsNullOrWhiteSpace(keysDirectory))
            {
                options.KeysDirectory = keysDirectory;
            }
        });
    }

    private static string ReadOrDefault(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
}
