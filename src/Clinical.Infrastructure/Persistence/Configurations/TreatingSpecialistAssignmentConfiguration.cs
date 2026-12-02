using Clinical.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Clinical.Infrastructure.Persistence.Configurations;

internal sealed class TreatingSpecialistAssignmentConfiguration : IEntityTypeConfiguration<TreatingSpecialistAssignmentRow>
{
    public void Configure(EntityTypeBuilder<TreatingSpecialistAssignmentRow> builder)
    {
        builder.ToTable("treating_specialist_assignments", table =>
        {
            table.HasCheckConstraint(
                "ck_treating_assignments_id_non_zero",
                "id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint(
                "ck_treating_assignments_record_id_non_zero",
                "clinical_record_id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint(
                "ck_treating_assignments_specialist_id_non_zero",
                "specialist_account_id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint(
                "ck_treating_assignments_assigned_by_non_zero",
                "assigned_by_account_id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint(
                "ck_treating_assignments_end_coherence",
                """
                (ended_at_utc IS NULL AND ended_by_account_id IS NULL)
                OR
                (
                    ended_at_utc IS NOT NULL
                    AND ended_by_account_id IS NOT NULL
                    AND ended_by_account_id <> '00000000-0000-0000-0000-000000000000'
                    AND ended_at_utc >= assigned_at_utc
                )
                """);
        });

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id)
            .HasColumnName("id")
            .HasColumnType("uuid")
            .ValueGeneratedNever()
            .IsRequired();

        builder.Property(x => x.ClinicalRecordId)
            .HasColumnName("clinical_record_id")
            .HasColumnType("uuid")
            .IsRequired();

        builder.Property(x => x.SpecialistAccountId)
            .HasColumnName("specialist_account_id")
            .HasColumnType("uuid")
            .IsRequired();

        builder.Property(x => x.AssignedAtUtc)
            .HasColumnName("assigned_at_utc")
            .HasColumnType("timestamptz")
            .IsRequired();

        builder.Property(x => x.AssignedByAccountId)
            .HasColumnName("assigned_by_account_id")
            .HasColumnType("uuid")
            .IsRequired();

        builder.Property(x => x.EndedAtUtc)
            .HasColumnName("ended_at_utc")
            .HasColumnType("timestamptz");

        builder.Property(x => x.EndedByAccountId)
            .HasColumnName("ended_by_account_id")
            .HasColumnType("uuid");

        builder.HasOne<ClinicalRecordRow>()
            .WithMany()
            .HasForeignKey(x => x.ClinicalRecordId)
            .HasConstraintName("fk_treating_assignments_clinical_records_record_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.ClinicalRecordId, x.SpecialistAccountId })
            .HasDatabaseName("ux_treating_assignments_active_record_specialist")
            .IsUnique()
            .HasFilter("ended_at_utc IS NULL");

        builder.HasIndex(x => new { x.ClinicalRecordId, x.AssignedAtUtc })
            .HasDatabaseName("ix_treating_assignments_record_history");

        builder.HasIndex(x => new { x.SpecialistAccountId, x.EndedAtUtc })
            .HasDatabaseName("ix_treating_assignments_specialist_active");
    }
}
