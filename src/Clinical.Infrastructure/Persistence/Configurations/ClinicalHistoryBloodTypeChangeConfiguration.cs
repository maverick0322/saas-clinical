using Clinical.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Clinical.Infrastructure.Persistence.Configurations;

internal sealed class ClinicalHistoryBloodTypeChangeConfiguration : IEntityTypeConfiguration<ClinicalHistoryBloodTypeChangeRow>
{
    public void Configure(EntityTypeBuilder<ClinicalHistoryBloodTypeChangeRow> builder)
    {
        builder.ToTable("clinical_history_blood_type_changes", table =>
        {
            table.HasCheckConstraint("ck_blood_type_changes_id_non_zero", "id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_blood_type_changes_record_id_non_zero", "clinical_record_id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_blood_type_changes_actor_non_zero", "changed_by_account_id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_blood_type_changes_prev_cipher_min_len", "previous_blood_type_cipher IS NULL OR octet_length(previous_blood_type_cipher) >= 33");
            table.HasCheckConstraint("ck_blood_type_changes_new_cipher_min_len", "new_blood_type_cipher IS NULL OR octet_length(new_blood_type_cipher) >= 33");
            table.HasCheckConstraint("ck_blood_type_changes_prev_source_cipher_min_len", "previous_source_cipher IS NULL OR octet_length(previous_source_cipher) >= 33");
            table.HasCheckConstraint("ck_blood_type_changes_source_cipher_min_len", "octet_length(source_cipher) >= 33");
            table.HasCheckConstraint("ck_blood_type_changes_reason_cipher_min_len", "reason_cipher IS NULL OR octet_length(reason_cipher) >= 33");
        });

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever().IsRequired();
        builder.Property(x => x.ClinicalRecordId).HasColumnName("clinical_record_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.PreviousBloodTypeCipher).HasColumnName("previous_blood_type_cipher").HasColumnType("bytea");
        builder.Property(x => x.NewBloodTypeCipher).HasColumnName("new_blood_type_cipher").HasColumnType("bytea");
        builder.Property(x => x.PreviousSourceCipher).HasColumnName("previous_source_cipher").HasColumnType("bytea");
        builder.Property(x => x.SourceCipher).HasColumnName("source_cipher").HasColumnType("bytea").IsRequired();
        builder.Property(x => x.ReasonCipher).HasColumnName("reason_cipher").HasColumnType("bytea");
        builder.Property(x => x.ChangedAtUtc).HasColumnName("changed_at_utc").HasColumnType("timestamptz").IsRequired();
        builder.Property(x => x.ChangedByAccountId).HasColumnName("changed_by_account_id").HasColumnType("uuid").IsRequired();

        builder.HasIndex(x => new { x.ClinicalRecordId, x.ChangedAtUtc })
            .HasDatabaseName("ix_blood_type_changes_record_history");

        builder.HasOne<ClinicalHistoryRow>()
            .WithMany()
            .HasForeignKey(x => x.ClinicalRecordId)
            .HasConstraintName("fk_blood_type_changes_clinical_histories_record_id")
            .OnDelete(DeleteBehavior.Restrict);
    }
}
