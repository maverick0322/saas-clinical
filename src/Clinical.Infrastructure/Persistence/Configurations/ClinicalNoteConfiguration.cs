using Clinical.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Clinical.Infrastructure.Persistence.Configurations;

internal sealed class ClinicalNoteConfiguration : IEntityTypeConfiguration<ClinicalNoteRow>
{
    public void Configure(EntityTypeBuilder<ClinicalNoteRow> builder)
    {
        builder.ToTable("clinical_notes", table =>
        {
            table.HasCheckConstraint("ck_clinical_notes_id_non_zero", "id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_clinical_notes_encounter_id_non_zero", "encounter_id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_clinical_notes_author_non_zero", "author_account_id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_clinical_notes_concurrency_non_zero", "concurrency_stamp <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_clinical_notes_status_valid", "status IN ('BORRADOR', 'CERRADA')");
            table.HasCheckConstraint("ck_clinical_notes_closed_coherence", "(status = 'BORRADOR' AND closed_at_utc IS NULL) OR (status = 'CERRADA' AND closed_at_utc IS NOT NULL AND closed_at_utc >= created_at_utc)");
            table.HasCheckConstraint("ck_clinical_notes_subj_cipher_min_len", "subjective_cipher IS NULL OR octet_length(subjective_cipher) >= 33");
            table.HasCheckConstraint("ck_clinical_notes_obj_cipher_min_len", "objective_cipher IS NULL OR octet_length(objective_cipher) >= 33");
            table.HasCheckConstraint("ck_clinical_notes_assess_cipher_min_len", "assessment_cipher IS NULL OR octet_length(assessment_cipher) >= 33");
            table.HasCheckConstraint("ck_clinical_notes_plan_cipher_min_len", "plan_cipher IS NULL OR octet_length(plan_cipher) >= 33");
        });

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever().IsRequired();
        builder.Property(x => x.EncounterId).HasColumnName("encounter_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.AuthorAccountId).HasColumnName("author_account_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.SubjectiveCipher).HasColumnName("subjective_cipher").HasColumnType("bytea");
        builder.Property(x => x.ObjectiveCipher).HasColumnName("objective_cipher").HasColumnType("bytea");
        builder.Property(x => x.AssessmentCipher).HasColumnName("assessment_cipher").HasColumnType("bytea");
        builder.Property(x => x.PlanCipher).HasColumnName("plan_cipher").HasColumnType("bytea");
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(24).IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamptz").IsRequired();
        builder.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("timestamptz");
        builder.Property(x => x.ClosedAtUtc).HasColumnName("closed_at_utc").HasColumnType("timestamptz");
        builder.Property(x => x.ConcurrencyStamp).HasColumnName("concurrency_stamp").HasColumnType("uuid").ValueGeneratedNever().IsConcurrencyToken().IsRequired();

        builder.HasIndex(x => new { x.EncounterId, x.CreatedAtUtc })
            .HasDatabaseName("ix_clinical_notes_encounter_created");

        builder.HasIndex(x => new { x.AuthorAccountId, x.Status, x.CreatedAtUtc })
            .HasDatabaseName("ix_clinical_notes_author_status");

        builder.HasOne<ClinicalEncounterRow>()
            .WithMany()
            .HasForeignKey(x => x.EncounterId)
            .HasConstraintName("fk_clinical_notes_clinical_encounters_encounter_id")
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ClinicalNoteAddendumConfiguration : IEntityTypeConfiguration<ClinicalNoteAddendumRow>
{
    public void Configure(EntityTypeBuilder<ClinicalNoteAddendumRow> builder)
    {
        builder.ToTable("clinical_note_addenda", table =>
        {
            table.HasCheckConstraint("ck_note_addenda_id_non_zero", "id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_note_addenda_note_id_non_zero", "clinical_note_id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_note_addenda_author_non_zero", "author_account_id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_note_addenda_reason_cipher_min_len", "octet_length(reason_cipher) >= 33");
            table.HasCheckConstraint("ck_note_addenda_content_cipher_min_len", "octet_length(content_cipher) >= 33");
        });

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid").ValueGeneratedNever().IsRequired();
        builder.Property(x => x.ClinicalNoteId).HasColumnName("clinical_note_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.AuthorAccountId).HasColumnName("author_account_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamptz").IsRequired();
        builder.Property(x => x.ReasonCipher).HasColumnName("reason_cipher").HasColumnType("bytea").IsRequired();
        builder.Property(x => x.ContentCipher).HasColumnName("content_cipher").HasColumnType("bytea").IsRequired();

        builder.HasIndex(x => new { x.ClinicalNoteId, x.CreatedAtUtc })
            .HasDatabaseName("ix_clinical_note_addenda_note_created");

        builder.HasOne<ClinicalNoteRow>()
            .WithMany()
            .HasForeignKey(x => x.ClinicalNoteId)
            .HasConstraintName("fk_clinical_note_addenda_notes_id")
            .OnDelete(DeleteBehavior.Restrict);
    }
}
