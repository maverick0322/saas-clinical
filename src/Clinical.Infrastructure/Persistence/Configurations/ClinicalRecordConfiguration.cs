using Clinical.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Clinical.Infrastructure.Persistence.Configurations;

internal sealed class ClinicalRecordConfiguration : IEntityTypeConfiguration<ClinicalRecordRow>
{
    public void Configure(EntityTypeBuilder<ClinicalRecordRow> builder)
    {
        builder.ToTable("clinical_records", table =>
        {
            table.HasCheckConstraint("ck_clinical_records_id_non_zero", "id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_clinical_records_patient_id_non_zero", "patient_id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_clinical_records_created_by_non_zero", "created_by <> '00000000-0000-0000-0000-000000000000'");
        });

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id)
            .HasColumnName("id")
            .HasColumnType("uuid")
            .ValueGeneratedNever()
            .IsRequired();

        builder.Property(x => x.PatientId)
            .HasColumnName("patient_id")
            .HasColumnType("uuid")
            .IsRequired();

        builder.HasIndex(x => x.PatientId)
            .IsUnique()
            .HasDatabaseName("ux_clinical_records_patient_id");

        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamptz").IsRequired();
        builder.Property(x => x.CreatedBy).HasColumnName("created_by").HasColumnType("uuid").IsRequired();

        builder.HasOne<PatientRow>()
            .WithOne()
            .HasForeignKey<ClinicalRecordRow>(x => x.PatientId)
            .HasConstraintName("fk_clinical_records_patients_patient_id")
            .OnDelete(DeleteBehavior.Restrict);
    }
}
