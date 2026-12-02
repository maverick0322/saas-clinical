using Clinical.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Clinical.Infrastructure.Persistence.Configurations;

internal sealed class ClinicalHistoryConfiguration : IEntityTypeConfiguration<ClinicalHistoryRow>
{
    public void Configure(EntityTypeBuilder<ClinicalHistoryRow> builder)
    {
        builder.ToTable("clinical_histories", table =>
        {
            table.HasCheckConstraint(
                "ck_clinical_histories_record_id_non_zero",
                "clinical_record_id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint(
                "ck_clinical_histories_blood_type_cipher_min_len",
                "blood_type_cipher IS NULL OR octet_length(blood_type_cipher) >= 33");
            table.HasCheckConstraint(
                "ck_clinical_histories_blood_type_source_cipher_min_len",
                "blood_type_source_cipher IS NULL OR octet_length(blood_type_source_cipher) >= 33");
            table.HasCheckConstraint(
                "ck_clinical_histories_blood_type_trace_pair",
                "(blood_type_recorded_at_utc IS NULL) = (blood_type_recorded_by IS NULL)");
            table.HasCheckConstraint(
                "ck_clinical_histories_blood_type_actor_non_zero",
                "blood_type_recorded_by IS NULL OR blood_type_recorded_by <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint(
                "ck_clinical_histories_no_known_allergies_cipher_min_len",
                "no_known_allergies_cipher IS NULL OR octet_length(no_known_allergies_cipher) >= 33");
            table.HasCheckConstraint(
                "ck_clinical_histories_no_known_allergies_trace_triple",
                "(no_known_allergies_cipher IS NULL) = (no_known_allergies_recorded_at_utc IS NULL) AND (no_known_allergies_recorded_at_utc IS NULL) = (no_known_allergies_recorded_by IS NULL)");
            table.HasCheckConstraint(
                "ck_clinical_histories_no_known_allergies_actor_non_zero",
                "no_known_allergies_recorded_by IS NULL OR no_known_allergies_recorded_by <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint(
                "ck_clinical_histories_created_by_non_zero",
                "created_by <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint(
                "ck_clinical_histories_updated_pair",
                "(updated_at_utc IS NULL) = (updated_by IS NULL)");
            table.HasCheckConstraint(
                "ck_clinical_histories_updated_at_order",
                "updated_at_utc IS NULL OR updated_at_utc >= created_at_utc");
            table.HasCheckConstraint(
                "ck_clinical_histories_updated_by_non_zero",
                "updated_by IS NULL OR updated_by <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint(
                "ck_clinical_histories_concurrency_stamp_non_zero",
                "concurrency_stamp <> '00000000-0000-0000-0000-000000000000'");
        });

        builder.HasKey(x => x.ClinicalRecordId);

        builder.Property(x => x.ClinicalRecordId)
            .HasColumnName("clinical_record_id")
            .HasColumnType("uuid")
            .ValueGeneratedNever()
            .IsRequired();

        builder.Property(x => x.BloodTypeCipher).HasColumnName("blood_type_cipher").HasColumnType("bytea");
        builder.Property(x => x.BloodTypeSourceCipher).HasColumnName("blood_type_source_cipher").HasColumnType("bytea");
        builder.Property(x => x.BloodTypeRecordedAtUtc).HasColumnName("blood_type_recorded_at_utc").HasColumnType("timestamptz");
        builder.Property(x => x.BloodTypeRecordedBy).HasColumnName("blood_type_recorded_by").HasColumnType("uuid");
        builder.Property(x => x.NoKnownAllergiesCipher).HasColumnName("no_known_allergies_cipher").HasColumnType("bytea");
        builder.Property(x => x.NoKnownAllergiesRecordedAtUtc).HasColumnName("no_known_allergies_recorded_at_utc").HasColumnType("timestamptz");
        builder.Property(x => x.NoKnownAllergiesRecordedBy).HasColumnName("no_known_allergies_recorded_by").HasColumnType("uuid");

        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamptz").IsRequired();
        builder.Property(x => x.CreatedBy).HasColumnName("created_by").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("timestamptz");
        builder.Property(x => x.UpdatedBy).HasColumnName("updated_by").HasColumnType("uuid");

        builder.Property(x => x.ConcurrencyStamp)
            .HasColumnName("concurrency_stamp")
            .HasColumnType("uuid")
            .ValueGeneratedNever()
            .IsConcurrencyToken()
            .IsRequired();

        builder.HasOne<ClinicalRecordRow>()
            .WithOne()
            .HasForeignKey<ClinicalHistoryRow>(x => x.ClinicalRecordId)
            .HasConstraintName("fk_clinical_histories_clinical_records_clinical_record_id")
            .OnDelete(DeleteBehavior.Restrict);
    }
}
