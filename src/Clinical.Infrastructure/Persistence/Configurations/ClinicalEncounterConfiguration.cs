using Clinical.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Clinical.Infrastructure.Persistence.Configurations;

internal sealed class ClinicalEncounterConfiguration : IEntityTypeConfiguration<ClinicalEncounterRow>
{
    public void Configure(EntityTypeBuilder<ClinicalEncounterRow> builder)
    {
        builder.ToTable("clinical_encounters", table =>
        {
            table.HasCheckConstraint("ck_clinical_encounters_id_non_zero", "id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_clinical_encounters_record_id_non_zero", "clinical_record_id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_clinical_encounters_specialist_non_zero", "specialist_account_id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_clinical_encounters_concurrency_non_zero", "concurrency_stamp <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_clinical_encounters_reason_cipher_min_len", "octet_length(reason_cipher) >= 33");
            table.HasCheckConstraint("ck_clinical_encounters_status_valid", "status IN ('EN_CURSO', 'FINALIZADA')");
            table.HasCheckConstraint("ck_clinical_encounters_end_coherence", "(status = 'EN_CURSO' AND ended_at_utc IS NULL) OR (status = 'FINALIZADA' AND ended_at_utc IS NOT NULL AND ended_at_utc >= started_at_utc)");
            table.HasCheckConstraint("ck_clinical_encounters_appointment_non_zero", "appointment_id IS NULL OR appointment_id <> '00000000-0000-0000-0000-000000000000'");
        });

        builder.HasKey(x => x.Id);
        builder.HasAlternateKey(x => new { x.Id, x.ClinicalRecordId })
            .HasName("ak_clinical_encounters_id_record_id");

        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever().IsRequired();
        builder.Property(x => x.ClinicalRecordId).HasColumnName("clinical_record_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.SpecialistAccountId).HasColumnName("specialist_account_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.AppointmentId).HasColumnName("appointment_id").HasColumnType("uuid");
        builder.Property(x => x.ReasonCipher).HasColumnName("reason_cipher").HasColumnType("bytea").IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(24).IsRequired();
        builder.Property(x => x.StartedAtUtc).HasColumnName("started_at_utc").HasColumnType("timestamptz").IsRequired();
        builder.Property(x => x.EndedAtUtc).HasColumnName("ended_at_utc").HasColumnType("timestamptz");
        builder.Property(x => x.ConcurrencyStamp).HasColumnName("concurrency_stamp").HasColumnType("uuid").ValueGeneratedNever().IsConcurrencyToken().IsRequired();

        builder.HasIndex(x => new { x.ClinicalRecordId, x.StartedAtUtc })
            .HasDatabaseName("ix_clinical_encounters_record_started");

        builder.HasIndex(x => new { x.SpecialistAccountId, x.Status, x.EndedAtUtc })
            .HasDatabaseName("ix_clinical_encounters_specialist_status");

        builder.HasIndex(x => x.AppointmentId)
            .HasDatabaseName("ux_clinical_encounters_appointment_id")
            .IsUnique()
            .HasFilter("appointment_id IS NOT NULL");

        builder.HasIndex(x => x.EndedAtUtc)
            .HasDatabaseName("ix_clinical_encounters_completed_ended")
            .HasFilter("status = 'FINALIZADA'");

        builder.HasOne<ClinicalRecordRow>()
            .WithMany()
            .HasForeignKey(x => x.ClinicalRecordId)
            .HasConstraintName("fk_clinical_encounters_clinical_records_record_id")
            .OnDelete(DeleteBehavior.Restrict);
    }
}
