using Clinical.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Clinical.Infrastructure.Persistence.Configurations;

internal sealed class ClinicalAuditEventConfiguration : IEntityTypeConfiguration<ClinicalAuditEventRow>
{
    public void Configure(EntityTypeBuilder<ClinicalAuditEventRow> builder)
    {
        builder.ToTable("clinical_audit_events", table =>
        {
            table.HasCheckConstraint(
                "ck_clinical_audit_events_id_non_zero",
                "id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint(
                "ck_clinical_audit_events_actor_non_zero",
                "actor_account_id <> '00000000-0000-0000-0000-000000000000'");
        });

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id)
            .HasColumnName("id")
            .HasColumnType("uuid")
            .ValueGeneratedNever()
            .IsRequired();

        builder.Property(x => x.OccurredAtUtc)
            .HasColumnName("occurred_at_utc")
            .HasColumnType("timestamptz")
            .IsRequired();

        builder.Property(x => x.ActorAccountId)
            .HasColumnName("actor_account_id")
            .HasColumnType("uuid")
            .IsRequired();

        builder.Property(x => x.ActorRole)
            .HasColumnName("actor_role")
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(x => x.Operation)
            .HasColumnName("operation")
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(x => x.ResourceType)
            .HasColumnName("resource_type")
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(x => x.ResourceId)
            .HasColumnName("resource_id")
            .HasColumnType("uuid");

        builder.Property(x => x.Outcome)
            .HasColumnName("outcome")
            .HasMaxLength(24)
            .IsRequired();

        builder.Property(x => x.ReasonCode)
            .HasColumnName("reason_code")
            .HasMaxLength(64);

        builder.Property(x => x.CorrelationId)
            .HasColumnName("correlation_id")
            .HasMaxLength(64);

        builder.HasIndex(x => x.OccurredAtUtc)
            .HasDatabaseName("ix_clinical_audit_events_occurred_at");

        builder.HasIndex(x => new { x.ResourceType, x.ResourceId })
            .HasDatabaseName("ix_clinical_audit_events_resource");
    }
}
