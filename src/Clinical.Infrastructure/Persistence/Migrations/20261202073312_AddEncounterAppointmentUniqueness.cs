using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Clinical.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddEncounterAppointmentUniqueness : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_clinical_encounters_completed_ended",
                schema: "clinical",
                table: "clinical_encounters",
                column: "ended_at_utc",
                filter: "status = 'FINALIZADA'");

            migrationBuilder.CreateIndex(
                name: "ux_clinical_encounters_appointment_id",
                schema: "clinical",
                table: "clinical_encounters",
                column: "appointment_id",
                unique: true,
                filter: "appointment_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_clinical_encounters_appointment_non_zero",
                schema: "clinical",
                table: "clinical_encounters",
                sql: "appointment_id IS NULL OR appointment_id <> '00000000-0000-0000-0000-000000000000'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_clinical_encounters_completed_ended",
                schema: "clinical",
                table: "clinical_encounters");

            migrationBuilder.DropIndex(
                name: "ux_clinical_encounters_appointment_id",
                schema: "clinical",
                table: "clinical_encounters");

            migrationBuilder.DropCheckConstraint(
                name: "ck_clinical_encounters_appointment_non_zero",
                schema: "clinical",
                table: "clinical_encounters");
        }
    }
}
