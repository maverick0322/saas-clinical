using Clinical.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Clinical.Infrastructure.Persistence.Configurations;

internal sealed class AllergyConfiguration : IEntityTypeConfiguration<AllergyRow>
{
    public void Configure(EntityTypeBuilder<AllergyRow> builder)
    {
        builder.ToTable("allergies", table =>
        {
            table.HasCheckConstraint("ck_allergies_id_non_zero", "id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_allergies_record_id_non_zero", "clinical_record_id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_allergies_allergen_cipher_min_len", "octet_length(allergen_cipher) >= 33");
            table.HasCheckConstraint("ck_allergies_reaction_cipher_min_len", "reaction_cipher IS NULL OR octet_length(reaction_cipher) >= 33");
            table.HasCheckConstraint("ck_allergies_severity_cipher_min_len", "severity_cipher IS NULL OR octet_length(severity_cipher) >= 33");
            table.HasCheckConstraint("ck_allergies_source_cipher_min_len", "octet_length(source_cipher) >= 33");
            table.HasCheckConstraint("ck_allergies_recorded_by_non_zero", "recorded_by <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_allergies_supersedes_non_zero", "supersedes_id IS NULL OR supersedes_id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_allergies_superseded_by_id_non_zero", "superseded_by_id IS NULL OR superseded_by_id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_allergies_superseded_by_non_zero", "superseded_by IS NULL OR superseded_by <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_allergies_no_self_reference", "(supersedes_id IS NULL OR supersedes_id <> id) AND (superseded_by_id IS NULL OR superseded_by_id <> id)");
            table.HasCheckConstraint("ck_allergies_superseded_coherence", "(superseded_by_id IS NULL AND superseded_at_utc IS NULL AND superseded_by IS NULL) OR (superseded_by_id IS NOT NULL AND superseded_at_utc IS NOT NULL AND superseded_by IS NOT NULL AND superseded_at_utc >= recorded_at_utc)");
            table.HasCheckConstraint("ck_allergies_correction_reason_cipher_min_len", "correction_reason_cipher IS NULL OR octet_length(correction_reason_cipher) >= 33");
        });

        builder.HasKey(x => x.Id);
        builder.HasAlternateKey(x => new { x.Id, x.ClinicalRecordId })
            .HasName("ak_allergies_id_record_id");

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
            .HasDatabaseName("ix_allergies_clinical_record_id");

        builder.Property(x => x.AllergenCipher).HasColumnName("allergen_cipher").HasColumnType("bytea").IsRequired();
        builder.Property(x => x.ReactionCipher).HasColumnName("reaction_cipher").HasColumnType("bytea");
        builder.Property(x => x.SeverityCipher).HasColumnName("severity_cipher").HasColumnType("bytea");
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
            .HasDatabaseName("ix_allergies_record_current");

        builder.HasIndex(x => x.SupersedesId)
            .HasDatabaseName("ux_allergies_supersedes_id")
            .IsUnique()
            .HasFilter("supersedes_id IS NOT NULL");

        builder.HasOne<ClinicalHistoryRow>()
            .WithMany()
            .HasForeignKey(x => x.ClinicalRecordId)
            .HasConstraintName("fk_allergies_clinical_histories_clinical_record_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<AllergyRow>()
            .WithMany()
            .HasForeignKey(x => new { x.SupersedesId, x.ClinicalRecordId })
            .HasPrincipalKey(x => new { x.Id, x.ClinicalRecordId })
            .HasConstraintName("fk_allergies_supersedes_same_record")
            .OnDelete(DeleteBehavior.Restrict);
    }
}
