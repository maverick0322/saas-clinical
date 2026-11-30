using Clinical.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Clinical.Infrastructure.Persistence.Configurations;

internal sealed class TenantMetadataConfiguration : IEntityTypeConfiguration<TenantMetadataRow>
{
    public void Configure(EntityTypeBuilder<TenantMetadataRow> builder)
    {
        builder.ToTable("tenant_metadata", table =>
        {
            table.HasCheckConstraint("ck_tenant_metadata_singleton", "singleton_id = 1");
            table.HasCheckConstraint(
                "ck_tenant_metadata_tenant_id_non_zero",
                "tenant_id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint(
                "ck_tenant_metadata_evidence_coherence",
                """
                (
                    infrastructure_resource_ref IS NULL
                    AND initial_provisioning_operation_id IS NULL
                    AND initial_provisioning_request_id IS NULL
                    AND encryption_key_version IS NULL
                    AND encryption_key_fingerprint IS NULL
                )
                OR
                (
                    infrastructure_resource_ref IS NOT NULL
                    AND char_length(btrim(infrastructure_resource_ref)) BETWEEN 1 AND 128
                    AND initial_provisioning_operation_id IS NOT NULL
                    AND initial_provisioning_operation_id <> '00000000-0000-0000-0000-000000000000'
                    AND initial_provisioning_request_id IS NOT NULL
                    AND char_length(btrim(initial_provisioning_request_id)) BETWEEN 1 AND 64
                    AND encryption_key_version IS NOT NULL
                    AND encryption_key_version >= 1
                    AND encryption_key_version <= 4294967295
                    AND encryption_key_fingerprint IS NOT NULL
                    AND octet_length(encryption_key_fingerprint) = 32
                )
                """);
        });

        builder.HasKey(x => x.SingletonId);

        builder.Property(x => x.SingletonId)
            .HasColumnName("singleton_id")
            .HasColumnType("smallint")
            .ValueGeneratedNever()
            .IsRequired();

        builder.Property(x => x.TenantId)
            .HasColumnName("tenant_id")
            .HasColumnType("uuid")
            .IsRequired();

        builder.Property(x => x.InitializedAtUtc)
            .HasColumnName("initialized_at_utc")
            .HasColumnType("timestamptz")
            .IsRequired();

        builder.Property(x => x.InfrastructureResourceRef)
            .HasColumnName("infrastructure_resource_ref")
            .HasColumnType("character varying(128)")
            .HasMaxLength(128);

        builder.Property(x => x.InitialProvisioningOperationId)
            .HasColumnName("initial_provisioning_operation_id")
            .HasColumnType("uuid");

        builder.Property(x => x.InitialProvisioningRequestId)
            .HasColumnName("initial_provisioning_request_id")
            .HasColumnType("character varying(64)")
            .HasMaxLength(64);

        builder.Property(x => x.EncryptionKeyVersion)
            .HasColumnName("encryption_key_version")
            .HasColumnType("bigint")
            .HasConversion(
                v => v.HasValue ? (long?)v.Value : null,
                v => v.HasValue ? (uint?)checked((uint)v.Value) : null);

        builder.Property(x => x.EncryptionKeyFingerprint)
            .HasColumnName("encryption_key_fingerprint")
            .HasColumnType("bytea");
    }
}
