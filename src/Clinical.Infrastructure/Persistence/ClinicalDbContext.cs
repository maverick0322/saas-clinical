using Clinical.Infrastructure.Persistence.Configurations;
using Clinical.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;

namespace Clinical.Infrastructure.Persistence;

internal sealed class ClinicalDbContext(DbContextOptions<ClinicalDbContext> options) : DbContext(options)
{
    public const string SchemaName = "clinical";
    public const string MigrationsHistoryTableName = "__ef_migrations_history";
    public const string PatientCodeSequenceName = "patient_code_seq";

    public DbSet<TenantMetadataRow> TenantMetadata => Set<TenantMetadataRow>();
    public DbSet<PatientRow> Patients => Set<PatientRow>();
    public DbSet<ClinicalRecordRow> ClinicalRecords => Set<ClinicalRecordRow>();
    public DbSet<ClinicalHistoryRow> ClinicalHistories => Set<ClinicalHistoryRow>();
    public DbSet<AllergyRow> Allergies => Set<AllergyRow>();
    public DbSet<MedicalHistoryEntryRow> MedicalHistoryEntries => Set<MedicalHistoryEntryRow>();
    public DbSet<PrimarySpecialistAssignmentRow> PrimarySpecialistAssignments => Set<PrimarySpecialistAssignmentRow>();
    public DbSet<ClinicalAuditEventRow> ClinicalAuditEvents => Set<ClinicalAuditEventRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(SchemaName);

        modelBuilder.HasSequence<long>(PatientCodeSequenceName, SchemaName)
            .StartsAt(1)
            .IncrementsBy(1)
            .HasMin(1)
            .IsCyclic(false);

        modelBuilder.ApplyConfiguration(new TenantMetadataConfiguration());
        modelBuilder.ApplyConfiguration(new PatientConfiguration());
        modelBuilder.ApplyConfiguration(new ClinicalRecordConfiguration());
        modelBuilder.ApplyConfiguration(new ClinicalHistoryConfiguration());
        modelBuilder.ApplyConfiguration(new AllergyConfiguration());
        modelBuilder.ApplyConfiguration(new MedicalHistoryEntryConfiguration());
        modelBuilder.ApplyConfiguration(new PrimarySpecialistAssignmentConfiguration());
        modelBuilder.ApplyConfiguration(new ClinicalAuditEventConfiguration());
    }
}
