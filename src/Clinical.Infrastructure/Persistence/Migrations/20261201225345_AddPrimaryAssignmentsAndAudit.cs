using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Clinical.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPrimaryAssignmentsAndAudit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "clinical_audit_events",
                schema: "clinical",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    occurred_at_utc = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    actor_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    actor_role = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    operation = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    resource_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    resource_id = table.Column<Guid>(type: "uuid", nullable: true),
                    outcome = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    reason_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    correlation_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_clinical_audit_events", x => x.id);
                    table.CheckConstraint("ck_clinical_audit_events_actor_non_zero", "actor_account_id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_clinical_audit_events_id_non_zero", "id <> '00000000-0000-0000-0000-000000000000'");
                });

            migrationBuilder.CreateTable(
                name: "primary_specialist_assignments",
                schema: "clinical",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    clinical_record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    specialist_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    assigned_at_utc = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    assigned_by_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ended_at_utc = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    ended_by_account_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_primary_specialist_assignments", x => x.id);
                    table.CheckConstraint("ck_primary_assignments_assigned_by_non_zero", "assigned_by_account_id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_primary_assignments_end_coherence", "(ended_at_utc IS NULL AND ended_by_account_id IS NULL)\nOR\n(\n    ended_at_utc IS NOT NULL\n    AND ended_by_account_id IS NOT NULL\n    AND ended_by_account_id <> '00000000-0000-0000-0000-000000000000'\n    AND ended_at_utc >= assigned_at_utc\n)");
                    table.CheckConstraint("ck_primary_assignments_id_non_zero", "id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_primary_assignments_record_id_non_zero", "clinical_record_id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_primary_assignments_specialist_id_non_zero", "specialist_account_id <> '00000000-0000-0000-0000-000000000000'");
                    table.ForeignKey(
                        name: "fk_primary_assignments_clinical_records_record_id",
                        column: x => x.clinical_record_id,
                        principalSchema: "clinical",
                        principalTable: "clinical_records",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_clinical_audit_events_occurred_at",
                schema: "clinical",
                table: "clinical_audit_events",
                column: "occurred_at_utc");

            migrationBuilder.CreateIndex(
                name: "ix_clinical_audit_events_resource",
                schema: "clinical",
                table: "clinical_audit_events",
                columns: new[] { "resource_type", "resource_id" });

            migrationBuilder.CreateIndex(
                name: "ix_primary_assignments_record_history",
                schema: "clinical",
                table: "primary_specialist_assignments",
                columns: new[] { "clinical_record_id", "assigned_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_primary_assignments_specialist_active",
                schema: "clinical",
                table: "primary_specialist_assignments",
                columns: new[] { "specialist_account_id", "ended_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ux_primary_assignments_active_record",
                schema: "clinical",
                table: "primary_specialist_assignments",
                column: "clinical_record_id",
                unique: true,
                filter: "ended_at_utc IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "clinical_audit_events",
                schema: "clinical");

            migrationBuilder.DropTable(
                name: "primary_specialist_assignments",
                schema: "clinical");
        }
    }
}
