using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Clinical.Infrastructure.Persistence;

internal sealed class ClinicalDbContextFactory : IDesignTimeDbContextFactory<ClinicalDbContext>
{
    private const string DesignTimeFallbackConnectionString =
        "Host=localhost;Port=5432;Database=clinical;Username=clinical_owner";

    public ClinicalDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__ClinicalDesign");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            connectionString = DesignTimeFallbackConnectionString;
        }

        var optionsBuilder = new DbContextOptionsBuilder<ClinicalDbContext>();
        optionsBuilder.UseNpgsql(
            connectionString,
            npgsqlOptions => npgsqlOptions.MigrationsHistoryTable(
                ClinicalDbContext.MigrationsHistoryTableName,
                ClinicalDbContext.SchemaName));

        return new ClinicalDbContext(optionsBuilder.Options);
    }
}
