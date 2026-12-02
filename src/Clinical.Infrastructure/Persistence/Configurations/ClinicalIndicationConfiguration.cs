using Clinical.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Clinical.Infrastructure.Persistence.Configurations;

internal sealed class ClinicalIndicationConfiguration : IEntityTypeConfiguration<ClinicalIndicationRow>
{
    public void Configure(EntityTypeBuilder<ClinicalIndicationRow> builder)
    {
        builder.ToTable("clinical_indications", table =>
        {
            table.HasCheckConstraint("ck_clinical_indications_id_non_zero", "id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_clinical_indications_encounter_id_non_zero", "encounter_id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_clinical_indications_author_non_zero", "author_account_id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_clinical_indications_cat_cipher_min_len", "octet_length(category_cipher) >= 33");
            table.HasCheckConstraint("ck_clinical_indications_desc_cipher_min_len", "octet_length(description_cipher) >= 33");
        });

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever().IsRequired();
        builder.Property(x => x.EncounterId).HasColumnName("encounter_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.AuthorAccountId).HasColumnName("author_account_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.CategoryCipher).HasColumnName("category_cipher").HasColumnType("bytea").IsRequired();
        builder.Property(x => x.DescriptionCipher).HasColumnName("description_cipher").HasColumnType("bytea").IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamptz").IsRequired();

        builder.HasIndex(x => new { x.EncounterId, x.CreatedAtUtc })
            .HasDatabaseName("ix_clinical_indications_encounter_created");

        builder.HasOne<ClinicalEncounterRow>()
            .WithMany()
            .HasForeignKey(x => x.EncounterId)
            .HasConstraintName("fk_clinical_indications_encounters_id")
            .OnDelete(DeleteBehavior.Restrict);
    }
}
