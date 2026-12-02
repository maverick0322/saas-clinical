using Clinical.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Clinical.Infrastructure.Persistence.Configurations;

internal sealed class MedicalHistoryEntryConfiguration : IEntityTypeConfiguration<MedicalHistoryEntryRow>
{
    public void Configure(EntityTypeBuilder<MedicalHistoryEntryRow> builder)
    {
        builder.ToTable("medical_history_entries", table =>
        {
            table.HasCheckConstraint("ck_medical_history_entries_id_non_zero", "id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_medical_history_entries_record_id_non_zero", "clinical_record_id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_medical_history_entries_category_cipher_min_len", "octet_length(category_cipher) >= 33");
            table.HasCheckConstraint("ck_medical_history_entries_description_cipher_min_len", "octet_length(description_cipher) >= 33");
            table.HasCheckConstraint("ck_medical_history_entries_source_cipher_min_len", "octet_length(source_cipher) >= 33");
            table.HasCheckConstraint("ck_medical_history_entries_recorded_by_non_zero", "recorded_by <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_medical_history_entries_supersedes_non_zero", "supersedes_id IS NULL OR supersedes_id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_medical_history_entries_superseded_by_id_non_zero", "superseded_by_id IS NULL OR superseded_by_id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_medical_history_entries_superseded_by_non_zero", "superseded_by IS NULL OR superseded_by <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_medical_history_entries_no_self_reference", "(supersedes_id IS NULL OR supersedes_id <> id) AND (superseded_by_id IS NULL OR superseded_by_id <> id)");
            table.HasCheckConstraint("ck_medical_history_entries_superseded_coherence", "(superseded_by_id IS NULL AND superseded_at_utc IS NULL AND superseded_by IS NULL) OR (superseded_by_id IS NOT NULL AND superseded_at_utc IS NOT NULL AND superseded_by IS NOT NULL AND superseded_at_utc >= recorded_at_utc)");
            table.HasCheckConstraint("ck_medical_history_entries_correction_reason_cipher_min_len", "correction_reason_cipher IS NULL OR octet_length(correction_reason_cipher) >= 33");
        });

        builder.HasKey(x => x.Id);
        builder.HasAlternateKey(x => new { x.Id, x.ClinicalRecordId })
            .HasName("ak_medical_history_entries_id_record_id");

        builder.Property(x => x.Id)
            .HasColumnName("id")
            .HasColumnType("uuid")
            .ValueGeneratedNever()
            .IsRequired();

        builder.Property(x => x.ClinicalRecordId)
            .HasColumnName("clinical_record_id")
            .HasColumnType("uuid")
            .IsRequired();

        builder.HasIndex(x => x.ClinicalRecordId)
            .HasDatabaseName("ix_medical_history_entries_clinical_record_id");

        builder.Property(x => x.CategoryCipher).HasColumnName("category_cipher").HasColumnType("bytea").IsRequired();
        builder.Property(x => x.DescriptionCipher).HasColumnName("description_cipher").HasColumnType("bytea").IsRequired();
        builder.Property(x => x.SourceCipher).HasColumnName("source_cipher").HasColumnType("bytea").IsRequired();
        builder.Property(x => x.IsProfessionalSource).HasColumnName("is_professional_source").HasColumnType("boolean").HasDefaultValue(false).IsRequired();
        builder.Property(x => x.RecordedAtUtc).HasColumnName("recorded_at_utc").HasColumnType("timestamptz").IsRequired();
        builder.Property(x => x.RecordedBy).HasColumnName("recorded_by").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.SupersedesId).HasColumnName("supersedes_id").HasColumnType("uuid");
        builder.Property(x => x.SupersededById).HasColumnName("superseded_by_id").HasColumnType("uuid");
        builder.Property(x => x.SupersededAtUtc).HasColumnName("superseded_at_utc").HasColumnType("timestamptz");
        builder.Property(x => x.SupersededBy).HasColumnName("superseded_by").HasColumnType("uuid");
        builder.Property(x => x.CorrectionReasonCipher).HasColumnName("correction_reason_cipher").HasColumnType("bytea");

        builder.HasIndex(x => new { x.ClinicalRecordId, x.SupersededAtUtc })
            .HasDatabaseName("ix_medical_history_entries_record_current");

        builder.HasIndex(x => x.SupersedesId)
            .HasDatabaseName("ux_medical_history_entries_supersedes_id")
            .IsUnique()
            .HasFilter("supersedes_id IS NOT NULL");

        builder.HasOne<ClinicalHistoryRow>()
            .WithMany()
            .HasForeignKey(x => x.ClinicalRecordId)
            .HasConstraintName("fk_medical_history_entries_clinical_histories_clinical_record_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<MedicalHistoryEntryRow>()
            .WithMany()
            .HasForeignKey(x => new { x.SupersedesId, x.ClinicalRecordId })
            .HasPrincipalKey(x => new { x.Id, x.ClinicalRecordId })
            .HasConstraintName("fk_medical_history_entries_supersedes_same_record")
            .OnDelete(DeleteBehavior.Restrict);
    }
}
