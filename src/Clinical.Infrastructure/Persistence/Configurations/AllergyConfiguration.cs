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

        builder.HasIndex(x => x.ClinicalRecordId)
            .HasDatabaseName("ix_allergies_clinical_record_id");

        builder.Property(x => x.AllergenCipher).HasColumnName("allergen_cipher").HasColumnType("bytea").IsRequired();
        builder.Property(x => x.ReactionCipher).HasColumnName("reaction_cipher").HasColumnType("bytea");
        builder.Property(x => x.SeverityCipher).HasColumnName("severity_cipher").HasColumnType("bytea");
        builder.Property(x => x.SourceCipher).HasColumnName("source_cipher").HasColumnType("bytea").IsRequired();
        builder.Property(x => x.RecordedAtUtc).HasColumnName("recorded_at_utc").HasColumnType("timestamptz").IsRequired();
        builder.Property(x => x.RecordedBy).HasColumnName("recorded_by").HasColumnType("uuid").IsRequired();

        builder.HasOne<ClinicalHistoryRow>()
            .WithMany()
            .HasForeignKey(x => x.ClinicalRecordId)
            .HasConstraintName("fk_allergies_clinical_histories_clinical_record_id")
            .OnDelete(DeleteBehavior.Restrict);
    }
}
