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
            .HasDatabaseName("ix_medical_history_entries_clinical_record_id");

        builder.Property(x => x.CategoryCipher).HasColumnName("category_cipher").HasColumnType("bytea").IsRequired();
        builder.Property(x => x.DescriptionCipher).HasColumnName("description_cipher").HasColumnType("bytea").IsRequired();
        builder.Property(x => x.SourceCipher).HasColumnName("source_cipher").HasColumnType("bytea").IsRequired();
        builder.Property(x => x.RecordedAtUtc).HasColumnName("recorded_at_utc").HasColumnType("timestamptz").IsRequired();
        builder.Property(x => x.RecordedBy).HasColumnName("recorded_by").HasColumnType("uuid").IsRequired();

        builder.HasOne<ClinicalHistoryRow>()
            .WithMany()
            .HasForeignKey(x => x.ClinicalRecordId)
            .HasConstraintName("fk_medical_history_entries_clinical_histories_clinical_record_id")
            .OnDelete(DeleteBehavior.Restrict);
    }
}
