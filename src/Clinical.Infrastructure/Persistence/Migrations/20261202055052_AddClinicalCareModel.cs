using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Clinical.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddClinicalCareModel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte[]>(
                name: "correction_reason_cipher",
                schema: "clinical",
                table: "medical_history_entries",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_professional_source",
                schema: "clinical",
                table: "medical_history_entries",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "superseded_at_utc",
                schema: "clinical",
                table: "medical_history_entries",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "superseded_by",
                schema: "clinical",
                table: "medical_history_entries",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "superseded_by_id",
                schema: "clinical",
                table: "medical_history_entries",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "supersedes_id",
                schema: "clinical",
                table: "medical_history_entries",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "blood_type_source_cipher",
                schema: "clinical",
                table: "clinical_histories",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "correction_reason_cipher",
                schema: "clinical",
                table: "allergies",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_professional_source",
                schema: "clinical",
                table: "allergies",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "superseded_at_utc",
                schema: "clinical",
                table: "allergies",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "superseded_by",
                schema: "clinical",
                table: "allergies",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "superseded_by_id",
                schema: "clinical",
                table: "allergies",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "supersedes_id",
                schema: "clinical",
                table: "allergies",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddUniqueConstraint(
                name: "ak_medical_history_entries_id_record_id",
                schema: "clinical",
                table: "medical_history_entries",
                columns: new[] { "id", "clinical_record_id" });

            migrationBuilder.AddUniqueConstraint(
                name: "ak_allergies_id_record_id",
                schema: "clinical",
                table: "allergies",
                columns: new[] { "id", "clinical_record_id" });

            migrationBuilder.CreateTable(
                name: "clinical_encounters",
                schema: "clinical",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    clinical_record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    specialist_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    appointment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reason_cipher = table.Column<byte[]>(type: "bytea", nullable: false),
                    status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    started_at_utc = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    ended_at_utc = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    concurrency_stamp = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_clinical_encounters", x => x.id);
                    table.UniqueConstraint("ak_clinical_encounters_id_record_id", x => new { x.id, x.clinical_record_id });
                    table.CheckConstraint("ck_clinical_encounters_concurrency_non_zero", "concurrency_stamp <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_clinical_encounters_end_coherence", "(status = 'EN_CURSO' AND ended_at_utc IS NULL) OR (status = 'FINALIZADA' AND ended_at_utc IS NOT NULL AND ended_at_utc >= started_at_utc)");
                    table.CheckConstraint("ck_clinical_encounters_id_non_zero", "id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_clinical_encounters_reason_cipher_min_len", "octet_length(reason_cipher) >= 33");
                    table.CheckConstraint("ck_clinical_encounters_record_id_non_zero", "clinical_record_id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_clinical_encounters_specialist_non_zero", "specialist_account_id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_clinical_encounters_status_valid", "status IN ('EN_CURSO', 'FINALIZADA')");
                    table.ForeignKey(
                        name: "fk_clinical_encounters_clinical_records_record_id",
                        column: x => x.clinical_record_id,
                        principalSchema: "clinical",
                        principalTable: "clinical_records",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "clinical_history_blood_type_changes",
                schema: "clinical",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    clinical_record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    previous_blood_type_cipher = table.Column<byte[]>(type: "bytea", nullable: true),
                    new_blood_type_cipher = table.Column<byte[]>(type: "bytea", nullable: true),
                    previous_source_cipher = table.Column<byte[]>(type: "bytea", nullable: true),
                    source_cipher = table.Column<byte[]>(type: "bytea", nullable: false),
                    reason_cipher = table.Column<byte[]>(type: "bytea", nullable: true),
                    changed_at_utc = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    changed_by_account_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_clinical_history_blood_type_changes", x => x.id);
                    table.CheckConstraint("ck_blood_type_changes_actor_non_zero", "changed_by_account_id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_blood_type_changes_id_non_zero", "id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_blood_type_changes_new_cipher_min_len", "new_blood_type_cipher IS NULL OR octet_length(new_blood_type_cipher) >= 33");
                    table.CheckConstraint("ck_blood_type_changes_prev_cipher_min_len", "previous_blood_type_cipher IS NULL OR octet_length(previous_blood_type_cipher) >= 33");
                    table.CheckConstraint("ck_blood_type_changes_prev_source_cipher_min_len", "previous_source_cipher IS NULL OR octet_length(previous_source_cipher) >= 33");
                    table.CheckConstraint("ck_blood_type_changes_reason_cipher_min_len", "reason_cipher IS NULL OR octet_length(reason_cipher) >= 33");
                    table.CheckConstraint("ck_blood_type_changes_record_id_non_zero", "clinical_record_id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_blood_type_changes_source_cipher_min_len", "octet_length(source_cipher) >= 33");
                    table.ForeignKey(
                        name: "fk_blood_type_changes_clinical_histories_record_id",
                        column: x => x.clinical_record_id,
                        principalSchema: "clinical",
                        principalTable: "clinical_histories",
                        principalColumn: "clinical_record_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "treating_specialist_assignments",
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
                    table.PrimaryKey("PK_treating_specialist_assignments", x => x.id);
                    table.CheckConstraint("ck_treating_assignments_assigned_by_non_zero", "assigned_by_account_id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_treating_assignments_end_coherence", "(ended_at_utc IS NULL AND ended_by_account_id IS NULL)\nOR\n(\n    ended_at_utc IS NOT NULL\n    AND ended_by_account_id IS NOT NULL\n    AND ended_by_account_id <> '00000000-0000-0000-0000-000000000000'\n    AND ended_at_utc >= assigned_at_utc\n)");
                    table.CheckConstraint("ck_treating_assignments_id_non_zero", "id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_treating_assignments_record_id_non_zero", "clinical_record_id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_treating_assignments_specialist_id_non_zero", "specialist_account_id <> '00000000-0000-0000-0000-000000000000'");
                    table.ForeignKey(
                        name: "fk_treating_assignments_clinical_records_record_id",
                        column: x => x.clinical_record_id,
                        principalSchema: "clinical",
                        principalTable: "clinical_records",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "clinical_indications",
                schema: "clinical",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    encounter_id = table.Column<Guid>(type: "uuid", nullable: false),
                    author_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    category_cipher = table.Column<byte[]>(type: "bytea", nullable: false),
                    description_cipher = table.Column<byte[]>(type: "bytea", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_clinical_indications", x => x.id);
                    table.CheckConstraint("ck_clinical_indications_author_non_zero", "author_account_id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_clinical_indications_cat_cipher_min_len", "octet_length(category_cipher) >= 33");
                    table.CheckConstraint("ck_clinical_indications_desc_cipher_min_len", "octet_length(description_cipher) >= 33");
                    table.CheckConstraint("ck_clinical_indications_encounter_id_non_zero", "encounter_id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_clinical_indications_id_non_zero", "id <> '00000000-0000-0000-0000-000000000000'");
                    table.ForeignKey(
                        name: "fk_clinical_indications_encounters_id",
                        column: x => x.encounter_id,
                        principalSchema: "clinical",
                        principalTable: "clinical_encounters",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "clinical_notes",
                schema: "clinical",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    encounter_id = table.Column<Guid>(type: "uuid", nullable: false),
                    author_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    subjective_cipher = table.Column<byte[]>(type: "bytea", nullable: true),
                    objective_cipher = table.Column<byte[]>(type: "bytea", nullable: true),
                    assessment_cipher = table.Column<byte[]>(type: "bytea", nullable: true),
                    plan_cipher = table.Column<byte[]>(type: "bytea", nullable: true),
                    status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    closed_at_utc = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    concurrency_stamp = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_clinical_notes", x => x.id);
                    table.CheckConstraint("ck_clinical_notes_assess_cipher_min_len", "assessment_cipher IS NULL OR octet_length(assessment_cipher) >= 33");
                    table.CheckConstraint("ck_clinical_notes_author_non_zero", "author_account_id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_clinical_notes_closed_coherence", "(status = 'BORRADOR' AND closed_at_utc IS NULL) OR (status = 'CERRADA' AND closed_at_utc IS NOT NULL AND closed_at_utc >= created_at_utc)");
                    table.CheckConstraint("ck_clinical_notes_concurrency_non_zero", "concurrency_stamp <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_clinical_notes_encounter_id_non_zero", "encounter_id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_clinical_notes_id_non_zero", "id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_clinical_notes_obj_cipher_min_len", "objective_cipher IS NULL OR octet_length(objective_cipher) >= 33");
                    table.CheckConstraint("ck_clinical_notes_plan_cipher_min_len", "plan_cipher IS NULL OR octet_length(plan_cipher) >= 33");
                    table.CheckConstraint("ck_clinical_notes_status_valid", "status IN ('BORRADOR', 'CERRADA')");
                    table.CheckConstraint("ck_clinical_notes_subj_cipher_min_len", "subjective_cipher IS NULL OR octet_length(subjective_cipher) >= 33");
                    table.ForeignKey(
                        name: "fk_clinical_notes_clinical_encounters_encounter_id",
                        column: x => x.encounter_id,
                        principalSchema: "clinical",
                        principalTable: "clinical_encounters",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "patient_preparations",
                schema: "clinical",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    clinical_record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    encounter_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    preliminary_notes_cipher = table.Column<byte[]>(type: "bytea", nullable: true),
                    measurements_cipher = table.Column<byte[]>(type: "bytea", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    created_by_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    updated_by_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reviewed_at_utc = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    reviewed_by_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    concurrency_stamp = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_patient_preparations", x => x.id);
                    table.CheckConstraint("ck_patient_preparations_concurrency_non_zero", "concurrency_stamp <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_patient_preparations_created_by_non_zero", "created_by_account_id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_patient_preparations_encounter_non_zero", "encounter_id IS NULL OR encounter_id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_patient_preparations_id_non_zero", "id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_patient_preparations_measurements_cipher_min_len", "octet_length(measurements_cipher) >= 33");
                    table.CheckConstraint("ck_patient_preparations_notes_cipher_min_len", "preliminary_notes_cipher IS NULL OR octet_length(preliminary_notes_cipher) >= 33");
                    table.CheckConstraint("ck_patient_preparations_record_id_non_zero", "clinical_record_id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_patient_preparations_reviewed_by_non_zero", "reviewed_by_account_id IS NULL OR reviewed_by_account_id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_patient_preparations_status_coherence", "(status = 'PENDIENTE_REVISION' AND encounter_id IS NULL AND reviewed_at_utc IS NULL AND reviewed_by_account_id IS NULL) OR (status = 'REVISADA' AND encounter_id IS NOT NULL AND reviewed_at_utc IS NOT NULL AND reviewed_by_account_id IS NOT NULL AND reviewed_at_utc >= created_at_utc)");
                    table.CheckConstraint("ck_patient_preparations_status_valid", "status IN ('PENDIENTE_REVISION', 'REVISADA')");
                    table.ForeignKey(
                        name: "fk_patient_preparations_clinical_records_record_id",
                        column: x => x.clinical_record_id,
                        principalSchema: "clinical",
                        principalTable: "clinical_records",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_patient_preparations_encounters_same_record",
                        columns: x => new { x.encounter_id, x.clinical_record_id },
                        principalSchema: "clinical",
                        principalTable: "clinical_encounters",
                        principalColumns: new[] { "id", "clinical_record_id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "clinical_note_addenda",
                schema: "clinical",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    clinical_note_id = table.Column<Guid>(type: "uuid", nullable: false),
                    author_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    reason_cipher = table.Column<byte[]>(type: "bytea", nullable: false),
                    content_cipher = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_clinical_note_addenda", x => x.id);
                    table.CheckConstraint("ck_note_addenda_author_non_zero", "author_account_id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_note_addenda_content_cipher_min_len", "octet_length(content_cipher) >= 33");
                    table.CheckConstraint("ck_note_addenda_id_non_zero", "id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_note_addenda_note_id_non_zero", "clinical_note_id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_note_addenda_reason_cipher_min_len", "octet_length(reason_cipher) >= 33");
                    table.ForeignKey(
                        name: "fk_clinical_note_addenda_notes_id",
                        column: x => x.clinical_note_id,
                        principalSchema: "clinical",
                        principalTable: "clinical_notes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "patient_preparation_addenda",
                schema: "clinical",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_preparation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    author_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    reason_cipher = table.Column<byte[]>(type: "bytea", nullable: false),
                    content_cipher = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_patient_preparation_addenda", x => x.id);
                    table.CheckConstraint("ck_prep_addenda_author_non_zero", "author_account_id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_prep_addenda_content_cipher_min_len", "octet_length(content_cipher) >= 33");
                    table.CheckConstraint("ck_prep_addenda_id_non_zero", "id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_prep_addenda_prep_id_non_zero", "patient_preparation_id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_prep_addenda_reason_cipher_min_len", "octet_length(reason_cipher) >= 33");
                    table.ForeignKey(
                        name: "fk_patient_preparation_addenda_preparations_id",
                        column: x => x.patient_preparation_id,
                        principalSchema: "clinical",
                        principalTable: "patient_preparations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_medical_history_entries_record_current",
                schema: "clinical",
                table: "medical_history_entries",
                columns: new[] { "clinical_record_id", "superseded_at_utc" });

            migrationBuilder.CreateIndex(
                name: "IX_medical_history_entries_supersedes_id_clinical_record_id",
                schema: "clinical",
                table: "medical_history_entries",
                columns: new[] { "supersedes_id", "clinical_record_id" });

            migrationBuilder.CreateIndex(
                name: "ux_medical_history_entries_supersedes_id",
                schema: "clinical",
                table: "medical_history_entries",
                column: "supersedes_id",
                unique: true,
                filter: "supersedes_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_medical_history_entries_correction_reason_cipher_min_len",
                schema: "clinical",
                table: "medical_history_entries",
                sql: "correction_reason_cipher IS NULL OR octet_length(correction_reason_cipher) >= 33");

            migrationBuilder.AddCheckConstraint(
                name: "ck_medical_history_entries_no_self_reference",
                schema: "clinical",
                table: "medical_history_entries",
                sql: "(supersedes_id IS NULL OR supersedes_id <> id) AND (superseded_by_id IS NULL OR superseded_by_id <> id)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_medical_history_entries_superseded_by_id_non_zero",
                schema: "clinical",
                table: "medical_history_entries",
                sql: "superseded_by_id IS NULL OR superseded_by_id <> '00000000-0000-0000-0000-000000000000'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_medical_history_entries_superseded_by_non_zero",
                schema: "clinical",
                table: "medical_history_entries",
                sql: "superseded_by IS NULL OR superseded_by <> '00000000-0000-0000-0000-000000000000'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_medical_history_entries_superseded_coherence",
                schema: "clinical",
                table: "medical_history_entries",
                sql: "(superseded_by_id IS NULL AND superseded_at_utc IS NULL AND superseded_by IS NULL) OR (superseded_by_id IS NOT NULL AND superseded_at_utc IS NOT NULL AND superseded_by IS NOT NULL AND superseded_at_utc >= recorded_at_utc)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_medical_history_entries_supersedes_non_zero",
                schema: "clinical",
                table: "medical_history_entries",
                sql: "supersedes_id IS NULL OR supersedes_id <> '00000000-0000-0000-0000-000000000000'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_clinical_histories_blood_type_source_cipher_min_len",
                schema: "clinical",
                table: "clinical_histories",
                sql: "blood_type_source_cipher IS NULL OR octet_length(blood_type_source_cipher) >= 33");

            migrationBuilder.CreateIndex(
                name: "ix_allergies_record_current",
                schema: "clinical",
                table: "allergies",
                columns: new[] { "clinical_record_id", "superseded_at_utc" });

            migrationBuilder.CreateIndex(
                name: "IX_allergies_supersedes_id_clinical_record_id",
                schema: "clinical",
                table: "allergies",
                columns: new[] { "supersedes_id", "clinical_record_id" });

            migrationBuilder.CreateIndex(
                name: "ux_allergies_supersedes_id",
                schema: "clinical",
                table: "allergies",
                column: "supersedes_id",
                unique: true,
                filter: "supersedes_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_allergies_correction_reason_cipher_min_len",
                schema: "clinical",
                table: "allergies",
                sql: "correction_reason_cipher IS NULL OR octet_length(correction_reason_cipher) >= 33");

            migrationBuilder.AddCheckConstraint(
                name: "ck_allergies_no_self_reference",
                schema: "clinical",
                table: "allergies",
                sql: "(supersedes_id IS NULL OR supersedes_id <> id) AND (superseded_by_id IS NULL OR superseded_by_id <> id)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_allergies_superseded_by_id_non_zero",
                schema: "clinical",
                table: "allergies",
                sql: "superseded_by_id IS NULL OR superseded_by_id <> '00000000-0000-0000-0000-000000000000'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_allergies_superseded_by_non_zero",
                schema: "clinical",
                table: "allergies",
                sql: "superseded_by IS NULL OR superseded_by <> '00000000-0000-0000-0000-000000000000'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_allergies_superseded_coherence",
                schema: "clinical",
                table: "allergies",
                sql: "(superseded_by_id IS NULL AND superseded_at_utc IS NULL AND superseded_by IS NULL) OR (superseded_by_id IS NOT NULL AND superseded_at_utc IS NOT NULL AND superseded_by IS NOT NULL AND superseded_at_utc >= recorded_at_utc)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_allergies_supersedes_non_zero",
                schema: "clinical",
                table: "allergies",
                sql: "supersedes_id IS NULL OR supersedes_id <> '00000000-0000-0000-0000-000000000000'");

            migrationBuilder.CreateIndex(
                name: "ix_clinical_encounters_record_started",
                schema: "clinical",
                table: "clinical_encounters",
                columns: new[] { "clinical_record_id", "started_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_clinical_encounters_specialist_status",
                schema: "clinical",
                table: "clinical_encounters",
                columns: new[] { "specialist_account_id", "status", "ended_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_blood_type_changes_record_history",
                schema: "clinical",
                table: "clinical_history_blood_type_changes",
                columns: new[] { "clinical_record_id", "changed_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_clinical_indications_encounter_created",
                schema: "clinical",
                table: "clinical_indications",
                columns: new[] { "encounter_id", "created_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_clinical_note_addenda_note_created",
                schema: "clinical",
                table: "clinical_note_addenda",
                columns: new[] { "clinical_note_id", "created_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_clinical_notes_author_status",
                schema: "clinical",
                table: "clinical_notes",
                columns: new[] { "author_account_id", "status", "created_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_clinical_notes_encounter_created",
                schema: "clinical",
                table: "clinical_notes",
                columns: new[] { "encounter_id", "created_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_patient_preparation_addenda_prep_created",
                schema: "clinical",
                table: "patient_preparation_addenda",
                columns: new[] { "patient_preparation_id", "created_at_utc" });

            migrationBuilder.CreateIndex(
                name: "IX_patient_preparations_encounter_id_clinical_record_id",
                schema: "clinical",
                table: "patient_preparations",
                columns: new[] { "encounter_id", "clinical_record_id" });

            migrationBuilder.CreateIndex(
                name: "ix_patient_preparations_record_created",
                schema: "clinical",
                table: "patient_preparations",
                columns: new[] { "clinical_record_id", "created_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ux_patient_preparations_encounter_id",
                schema: "clinical",
                table: "patient_preparations",
                column: "encounter_id",
                unique: true,
                filter: "encounter_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_treating_assignments_record_history",
                schema: "clinical",
                table: "treating_specialist_assignments",
                columns: new[] { "clinical_record_id", "assigned_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_treating_assignments_specialist_active",
                schema: "clinical",
                table: "treating_specialist_assignments",
                columns: new[] { "specialist_account_id", "ended_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ux_treating_assignments_active_record_specialist",
                schema: "clinical",
                table: "treating_specialist_assignments",
                columns: new[] { "clinical_record_id", "specialist_account_id" },
                unique: true,
                filter: "ended_at_utc IS NULL");

            migrationBuilder.AddForeignKey(
                name: "fk_allergies_supersedes_same_record",
                schema: "clinical",
                table: "allergies",
                columns: new[] { "supersedes_id", "clinical_record_id" },
                principalSchema: "clinical",
                principalTable: "allergies",
                principalColumns: new[] { "id", "clinical_record_id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_medical_history_entries_supersedes_same_record",
                schema: "clinical",
                table: "medical_history_entries",
                columns: new[] { "supersedes_id", "clinical_record_id" },
                principalSchema: "clinical",
                principalTable: "medical_history_entries",
                principalColumns: new[] { "id", "clinical_record_id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_allergies_supersedes_same_record",
                schema: "clinical",
                table: "allergies");

            migrationBuilder.DropForeignKey(
                name: "fk_medical_history_entries_supersedes_same_record",
                schema: "clinical",
                table: "medical_history_entries");

            migrationBuilder.DropTable(
                name: "clinical_history_blood_type_changes",
                schema: "clinical");

            migrationBuilder.DropTable(
                name: "clinical_indications",
                schema: "clinical");

            migrationBuilder.DropTable(
                name: "clinical_note_addenda",
                schema: "clinical");

            migrationBuilder.DropTable(
                name: "patient_preparation_addenda",
                schema: "clinical");

            migrationBuilder.DropTable(
                name: "treating_specialist_assignments",
                schema: "clinical");

            migrationBuilder.DropTable(
                name: "clinical_notes",
                schema: "clinical");

            migrationBuilder.DropTable(
                name: "patient_preparations",
                schema: "clinical");

            migrationBuilder.DropTable(
                name: "clinical_encounters",
                schema: "clinical");

            migrationBuilder.DropUniqueConstraint(
                name: "ak_medical_history_entries_id_record_id",
                schema: "clinical",
                table: "medical_history_entries");

            migrationBuilder.DropIndex(
                name: "ix_medical_history_entries_record_current",
                schema: "clinical",
                table: "medical_history_entries");

            migrationBuilder.DropIndex(
                name: "IX_medical_history_entries_supersedes_id_clinical_record_id",
                schema: "clinical",
                table: "medical_history_entries");

            migrationBuilder.DropIndex(
                name: "ux_medical_history_entries_supersedes_id",
                schema: "clinical",
                table: "medical_history_entries");

            migrationBuilder.DropCheckConstraint(
                name: "ck_medical_history_entries_correction_reason_cipher_min_len",
                schema: "clinical",
                table: "medical_history_entries");

            migrationBuilder.DropCheckConstraint(
                name: "ck_medical_history_entries_no_self_reference",
                schema: "clinical",
                table: "medical_history_entries");

            migrationBuilder.DropCheckConstraint(
                name: "ck_medical_history_entries_superseded_by_id_non_zero",
                schema: "clinical",
                table: "medical_history_entries");

            migrationBuilder.DropCheckConstraint(
                name: "ck_medical_history_entries_superseded_by_non_zero",
                schema: "clinical",
                table: "medical_history_entries");

            migrationBuilder.DropCheckConstraint(
                name: "ck_medical_history_entries_superseded_coherence",
                schema: "clinical",
                table: "medical_history_entries");

            migrationBuilder.DropCheckConstraint(
                name: "ck_medical_history_entries_supersedes_non_zero",
                schema: "clinical",
                table: "medical_history_entries");

            migrationBuilder.DropCheckConstraint(
                name: "ck_clinical_histories_blood_type_source_cipher_min_len",
                schema: "clinical",
                table: "clinical_histories");

            migrationBuilder.DropUniqueConstraint(
                name: "ak_allergies_id_record_id",
                schema: "clinical",
                table: "allergies");

            migrationBuilder.DropIndex(
                name: "ix_allergies_record_current",
                schema: "clinical",
                table: "allergies");

            migrationBuilder.DropIndex(
                name: "IX_allergies_supersedes_id_clinical_record_id",
                schema: "clinical",
                table: "allergies");

            migrationBuilder.DropIndex(
                name: "ux_allergies_supersedes_id",
                schema: "clinical",
                table: "allergies");

            migrationBuilder.DropCheckConstraint(
                name: "ck_allergies_correction_reason_cipher_min_len",
                schema: "clinical",
                table: "allergies");

            migrationBuilder.DropCheckConstraint(
                name: "ck_allergies_no_self_reference",
                schema: "clinical",
                table: "allergies");

            migrationBuilder.DropCheckConstraint(
                name: "ck_allergies_superseded_by_id_non_zero",
                schema: "clinical",
                table: "allergies");

            migrationBuilder.DropCheckConstraint(
                name: "ck_allergies_superseded_by_non_zero",
                schema: "clinical",
                table: "allergies");

            migrationBuilder.DropCheckConstraint(
                name: "ck_allergies_superseded_coherence",
                schema: "clinical",
                table: "allergies");

            migrationBuilder.DropCheckConstraint(
                name: "ck_allergies_supersedes_non_zero",
                schema: "clinical",
                table: "allergies");

            migrationBuilder.DropColumn(
                name: "correction_reason_cipher",
                schema: "clinical",
                table: "medical_history_entries");

            migrationBuilder.DropColumn(
                name: "is_professional_source",
                schema: "clinical",
                table: "medical_history_entries");

            migrationBuilder.DropColumn(
                name: "superseded_at_utc",
                schema: "clinical",
                table: "medical_history_entries");

            migrationBuilder.DropColumn(
                name: "superseded_by",
                schema: "clinical",
                table: "medical_history_entries");

            migrationBuilder.DropColumn(
                name: "superseded_by_id",
                schema: "clinical",
                table: "medical_history_entries");

            migrationBuilder.DropColumn(
                name: "supersedes_id",
                schema: "clinical",
                table: "medical_history_entries");

            migrationBuilder.DropColumn(
                name: "blood_type_source_cipher",
                schema: "clinical",
                table: "clinical_histories");

            migrationBuilder.DropColumn(
                name: "correction_reason_cipher",
                schema: "clinical",
                table: "allergies");

            migrationBuilder.DropColumn(
                name: "is_professional_source",
                schema: "clinical",
                table: "allergies");

            migrationBuilder.DropColumn(
                name: "superseded_at_utc",
                schema: "clinical",
                table: "allergies");

            migrationBuilder.DropColumn(
                name: "superseded_by",
                schema: "clinical",
                table: "allergies");

            migrationBuilder.DropColumn(
                name: "superseded_by_id",
                schema: "clinical",
                table: "allergies");

            migrationBuilder.DropColumn(
                name: "supersedes_id",
                schema: "clinical",
                table: "allergies");
        }
    }
}
