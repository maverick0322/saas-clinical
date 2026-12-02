using Clinical.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Clinical.Infrastructure.Persistence.Configurations;

internal sealed class PatientPreparationConfiguration : IEntityTypeConfiguration<PatientPreparationRow>
{
    public void Configure(EntityTypeBuilder<PatientPreparationRow> builder)
    {
        builder.ToTable("patient_preparations", table =>
        {
            table.HasCheckConstraint("ck_patient_preparations_id_non_zero", "id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_patient_preparations_record_id_non_zero", "clinical_record_id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_patient_preparations_encounter_non_zero", "encounter_id IS NULL OR encounter_id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_patient_preparations_created_by_non_zero", "created_by_account_id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_patient_preparations_reviewed_by_non_zero", "reviewed_by_account_id IS NULL OR reviewed_by_account_id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_patient_preparations_concurrency_non_zero", "concurrency_stamp <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_patient_preparations_notes_cipher_min_len", "preliminary_notes_cipher IS NULL OR octet_length(preliminary_notes_cipher) >= 33");
            table.HasCheckConstraint("ck_patient_preparations_measurements_cipher_min_len", "octet_length(measurements_cipher) >= 33");
            table.HasCheckConstraint("ck_patient_preparations_status_valid", "status IN ('PENDIENTE_REVISION', 'REVISADA')");
            table.HasCheckConstraint("ck_patient_preparations_status_coherence", "(status = 'PENDIENTE_REVISION' AND encounter_id IS NULL AND reviewed_at_utc IS NULL AND reviewed_by_account_id IS NULL) OR (status = 'REVISADA' AND encounter_id IS NOT NULL AND reviewed_at_utc IS NOT NULL AND reviewed_by_account_id IS NOT NULL AND reviewed_at_utc >= created_at_utc)");
        });

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever().IsRequired();
        builder.Property(x => x.ClinicalRecordId).HasColumnName("clinical_record_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.EncounterId).HasColumnName("encounter_id").HasColumnType("uuid");
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(32).IsRequired();
        builder.Property(x => x.PreliminaryNotesCipher).HasColumnName("preliminary_notes_cipher").HasColumnType("bytea");
        builder.Property(x => x.MeasurementsCipher).HasColumnName("measurements_cipher").HasColumnType("bytea").IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamptz").IsRequired();
        builder.Property(x => x.CreatedByAccountId).HasColumnName("created_by_account_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("timestamptz");
        builder.Property(x => x.UpdatedByAccountId).HasColumnName("updated_by_account_id").HasColumnType("uuid");
        builder.Property(x => x.ReviewedAtUtc).HasColumnName("reviewed_at_utc").HasColumnType("timestamptz");
        builder.Property(x => x.ReviewedByAccountId).HasColumnName("reviewed_by_account_id").HasColumnType("uuid");
        builder.Property(x => x.ConcurrencyStamp).HasColumnName("concurrency_stamp").HasColumnType("uuid").ValueGeneratedNever().IsConcurrencyToken().IsRequired();

        builder.HasIndex(x => new { x.ClinicalRecordId, x.CreatedAtUtc })
            .HasDatabaseName("ix_patient_preparations_record_created");

        builder.HasIndex(x => x.EncounterId)
            .HasDatabaseName("ux_patient_preparations_encounter_id")
            .IsUnique()
            .HasFilter("encounter_id IS NOT NULL");

        builder.HasOne<ClinicalRecordRow>()
            .WithMany()
            .HasForeignKey(x => x.ClinicalRecordId)
            .HasConstraintName("fk_patient_preparations_clinical_records_record_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<ClinicalEncounterRow>()
            .WithMany()
            .HasForeignKey(x => new { x.EncounterId, x.ClinicalRecordId })
            .HasPrincipalKey(x => new { x.Id, x.ClinicalRecordId })
            .HasConstraintName("fk_patient_preparations_encounters_same_record")
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class PatientPreparationAddendumConfiguration : IEntityTypeConfiguration<PatientPreparationAddendumRow>
{
    public void Configure(EntityTypeBuilder<PatientPreparationAddendumRow> builder)
    {
        builder.ToTable("patient_preparation_addenda", table =>
        {
            table.HasCheckConstraint("ck_prep_addenda_id_non_zero", "id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_prep_addenda_prep_id_non_zero", "patient_preparation_id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_prep_addenda_author_non_zero", "author_account_id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_prep_addenda_reason_cipher_min_len", "octet_length(reason_cipher) >= 33");
            table.HasCheckConstraint("ck_prep_addenda_content_cipher_min_len", "octet_length(content_cipher) >= 33");
        });

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever().IsRequired();
        builder.Property(x => x.PatientPreparationId).HasColumnName("patient_preparation_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.AuthorAccountId).HasColumnName("author_account_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamptz").IsRequired();
        builder.Property(x => x.ReasonCipher).HasColumnName("reason_cipher").HasColumnType("bytea").IsRequired();
        builder.Property(x => x.ContentCipher).HasColumnName("content_cipher").HasColumnType("bytea").IsRequired();

        builder.HasIndex(x => new { x.PatientPreparationId, x.CreatedAtUtc })
            .HasDatabaseName("ix_patient_preparation_addenda_prep_created");

        builder.HasOne<PatientPreparationRow>()
            .WithMany()
            .HasForeignKey(x => x.PatientPreparationId)
            .HasConstraintName("fk_patient_preparation_addenda_preparations_id")
            .OnDelete(DeleteBehavior.Restrict);
    }
}
