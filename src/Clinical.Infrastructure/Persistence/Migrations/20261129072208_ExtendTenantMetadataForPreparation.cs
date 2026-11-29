using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Clinical.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ExtendTenantMetadataForPreparation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte[]>(
                name: "encryption_key_fingerprint",
                schema: "clinical",
                table: "tenant_metadata",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "encryption_key_version",
                schema: "clinical",
                table: "tenant_metadata",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "infrastructure_resource_ref",
                schema: "clinical",
                table: "tenant_metadata",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "initial_provisioning_operation_id",
                schema: "clinical",
                table: "tenant_metadata",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "initial_provisioning_request_id",
                schema: "clinical",
                table: "tenant_metadata",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_tenant_metadata_evidence_coherence",
                schema: "clinical",
                table: "tenant_metadata",
                sql: "(\n    infrastructure_resource_ref IS NULL\n    AND initial_provisioning_operation_id IS NULL\n    AND initial_provisioning_request_id IS NULL\n    AND encryption_key_version IS NULL\n    AND encryption_key_fingerprint IS NULL\n)\nOR\n(\n    infrastructure_resource_ref IS NOT NULL\n    AND char_length(btrim(infrastructure_resource_ref)) BETWEEN 1 AND 128\n    AND initial_provisioning_operation_id IS NOT NULL\n    AND initial_provisioning_operation_id <> '00000000-0000-0000-0000-000000000000'\n    AND initial_provisioning_request_id IS NOT NULL\n    AND char_length(btrim(initial_provisioning_request_id)) BETWEEN 1 AND 64\n    AND encryption_key_version IS NOT NULL\n    AND encryption_key_version >= 1\n    AND encryption_key_version <= 4294967295\n    AND encryption_key_fingerprint IS NOT NULL\n    AND octet_length(encryption_key_fingerprint) = 32\n)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_tenant_metadata_evidence_coherence",
                schema: "clinical",
                table: "tenant_metadata");

            migrationBuilder.DropColumn(
                name: "encryption_key_fingerprint",
                schema: "clinical",
                table: "tenant_metadata");

            migrationBuilder.DropColumn(
                name: "encryption_key_version",
                schema: "clinical",
                table: "tenant_metadata");

            migrationBuilder.DropColumn(
                name: "infrastructure_resource_ref",
                schema: "clinical",
                table: "tenant_metadata");

            migrationBuilder.DropColumn(
                name: "initial_provisioning_operation_id",
                schema: "clinical",
                table: "tenant_metadata");

            migrationBuilder.DropColumn(
                name: "initial_provisioning_request_id",
                schema: "clinical",
                table: "tenant_metadata");
        }
    }
}
