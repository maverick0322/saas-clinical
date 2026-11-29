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
    }
}
