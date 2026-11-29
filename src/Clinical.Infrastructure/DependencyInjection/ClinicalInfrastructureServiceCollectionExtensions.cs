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
        services.Configure<TenantDatabasesOptions>(options =>
        {
            var secretsDirectory = configuration[$"{TenantDatabasesOptions.SectionName}:{nameof(TenantDatabasesOptions.SecretsDirectory)}"];
            if (!string.IsNullOrWhiteSpace(secretsDirectory))
            {
                options.SecretsDirectory = secretsDirectory;
            }
        });
        services.Configure<TenantEncryptionOptions>(options =>
        {
            var keysDirectory = configuration[$"{TenantEncryptionOptions.SectionName}:{nameof(TenantEncryptionOptions.KeysDirectory)}"];
            if (!string.IsNullOrWhiteSpace(keysDirectory))
            {
                options.KeysDirectory = keysDirectory;
            }
        });

        services.AddSingleton<ITenantConnectionResolver, FileSystemTenantConnectionResolver>();
        services.AddSingleton<ITenantKeyResolver, FileSystemTenantKeyResolver>();
        services.AddSingleton<AesGcmFieldEncryptor>();
        services.AddSingleton<ClinicalFieldProtector>();
        services.AddSingleton<TenantDatabaseSessionFactory>();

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
}
