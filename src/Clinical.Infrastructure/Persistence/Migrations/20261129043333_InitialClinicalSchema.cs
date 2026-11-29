using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Clinical.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialClinicalSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "clinical");

            migrationBuilder.CreateSequence(
                name: "patient_code_seq",
                schema: "clinical",
                minValue: 1L);

            migrationBuilder.CreateTable(
                name: "patients",
                schema: "clinical",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_code = table.Column<string>(type: "varchar(24)", maxLength: 24, nullable: false),
                    given_names = table.Column<string>(type: "varchar(120)", maxLength: 120, nullable: false),
                    first_surname = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true),
                    second_surname = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true),
                    search_name = table.Column<string>(type: "text", nullable: false),
                    birth_date_cipher = table.Column<byte[]>(type: "bytea", nullable: false),
                    curp_cipher = table.Column<byte[]>(type: "bytea", nullable: true),
                    sex_cipher = table.Column<byte[]>(type: "bytea", nullable: true),
                    gender_cipher = table.Column<byte[]>(type: "bytea", nullable: true),
                    marital_status_cipher = table.Column<byte[]>(type: "bytea", nullable: true),
                    occupation_cipher = table.Column<byte[]>(type: "bytea", nullable: true),
                    phone_cipher = table.Column<byte[]>(type: "bytea", nullable: true),
                    email_cipher = table.Column<byte[]>(type: "bytea", nullable: true),
                    address_cipher = table.Column<byte[]>(type: "bytea", nullable: true),
                    emergency_contact_cipher = table.Column<byte[]>(type: "bytea", nullable: true),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    concurrency_stamp = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_patients", x => x.id);
                    table.CheckConstraint("ck_patients_address_cipher_min_len", "address_cipher IS NULL OR octet_length(address_cipher) >= 33");
                    table.CheckConstraint("ck_patients_birth_date_cipher_min_len", "octet_length(birth_date_cipher) >= 33");
                    table.CheckConstraint("ck_patients_concurrency_stamp_non_zero", "concurrency_stamp <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_patients_created_by_non_zero", "created_by <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_patients_curp_cipher_min_len", "curp_cipher IS NULL OR octet_length(curp_cipher) >= 33");
                    table.CheckConstraint("ck_patients_email_cipher_min_len", "email_cipher IS NULL OR octet_length(email_cipher) >= 33");
                    table.CheckConstraint("ck_patients_emergency_contact_cipher_min_len", "emergency_contact_cipher IS NULL OR octet_length(emergency_contact_cipher) >= 33");
                    table.CheckConstraint("ck_patients_first_surname_not_blank", "first_surname IS NULL OR length(btrim(first_surname)) > 0");
                    table.CheckConstraint("ck_patients_gender_cipher_min_len", "gender_cipher IS NULL OR octet_length(gender_cipher) >= 33");
                    table.CheckConstraint("ck_patients_given_names_not_blank", "length(btrim(given_names)) > 0");
                    table.CheckConstraint("ck_patients_id_non_zero", "id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_patients_marital_status_cipher_min_len", "marital_status_cipher IS NULL OR octet_length(marital_status_cipher) >= 33");
                    table.CheckConstraint("ck_patients_occupation_cipher_min_len", "occupation_cipher IS NULL OR octet_length(occupation_cipher) >= 33");
                    table.CheckConstraint("ck_patients_patient_code_format", "patient_code ~ '^PAC-[0-9]{6,19}$'");
                    table.CheckConstraint("ck_patients_phone_cipher_min_len", "phone_cipher IS NULL OR octet_length(phone_cipher) >= 33");
                    table.CheckConstraint("ck_patients_search_name_not_blank", "length(btrim(search_name)) > 0");
                    table.CheckConstraint("ck_patients_second_surname_not_blank", "second_surname IS NULL OR length(btrim(second_surname)) > 0");
                    table.CheckConstraint("ck_patients_sex_cipher_min_len", "sex_cipher IS NULL OR octet_length(sex_cipher) >= 33");
                    table.CheckConstraint("ck_patients_updated_at_order", "updated_at_utc IS NULL OR updated_at_utc >= created_at_utc");
                    table.CheckConstraint("ck_patients_updated_by_non_zero", "updated_by IS NULL OR updated_by <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_patients_updated_pair", "(updated_at_utc IS NULL) = (updated_by IS NULL)");
                });

            migrationBuilder.CreateTable(
                name: "tenant_metadata",
                schema: "clinical",
                columns: table => new
                {
                    singleton_id = table.Column<short>(type: "smallint", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    initialized_at_utc = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tenant_metadata", x => x.singleton_id);
                    table.CheckConstraint("ck_tenant_metadata_singleton", "singleton_id = 1");
                    table.CheckConstraint("ck_tenant_metadata_tenant_id_non_zero", "tenant_id <> '00000000-0000-0000-0000-000000000000'");
                });

            migrationBuilder.CreateTable(
                name: "clinical_records",
                schema: "clinical",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_clinical_records", x => x.id);
                    table.CheckConstraint("ck_clinical_records_created_by_non_zero", "created_by <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_clinical_records_id_non_zero", "id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_clinical_records_patient_id_non_zero", "patient_id <> '00000000-0000-0000-0000-000000000000'");
                    table.ForeignKey(
                        name: "fk_clinical_records_patients_patient_id",
                        column: x => x.patient_id,
                        principalSchema: "clinical",
                        principalTable: "patients",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "clinical_histories",
                schema: "clinical",
                columns: table => new
                {
                    clinical_record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    blood_type_cipher = table.Column<byte[]>(type: "bytea", nullable: true),
                    blood_type_recorded_at_utc = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    blood_type_recorded_by = table.Column<Guid>(type: "uuid", nullable: true),
                    no_known_allergies_cipher = table.Column<byte[]>(type: "bytea", nullable: true),
                    no_known_allergies_recorded_at_utc = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    no_known_allergies_recorded_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    concurrency_stamp = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_clinical_histories", x => x.clinical_record_id);
                    table.CheckConstraint("ck_clinical_histories_blood_type_actor_non_zero", "blood_type_recorded_by IS NULL OR blood_type_recorded_by <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_clinical_histories_blood_type_cipher_min_len", "blood_type_cipher IS NULL OR octet_length(blood_type_cipher) >= 33");
                    table.CheckConstraint("ck_clinical_histories_blood_type_trace_pair", "(blood_type_recorded_at_utc IS NULL) = (blood_type_recorded_by IS NULL)");
                    table.CheckConstraint("ck_clinical_histories_concurrency_stamp_non_zero", "concurrency_stamp <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_clinical_histories_created_by_non_zero", "created_by <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_clinical_histories_no_known_allergies_actor_non_zero", "no_known_allergies_recorded_by IS NULL OR no_known_allergies_recorded_by <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_clinical_histories_no_known_allergies_cipher_min_len", "no_known_allergies_cipher IS NULL OR octet_length(no_known_allergies_cipher) >= 33");
                    table.CheckConstraint("ck_clinical_histories_no_known_allergies_trace_triple", "(no_known_allergies_cipher IS NULL) = (no_known_allergies_recorded_at_utc IS NULL) AND (no_known_allergies_recorded_at_utc IS NULL) = (no_known_allergies_recorded_by IS NULL)");
                    table.CheckConstraint("ck_clinical_histories_record_id_non_zero", "clinical_record_id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_clinical_histories_updated_at_order", "updated_at_utc IS NULL OR updated_at_utc >= created_at_utc");
                    table.CheckConstraint("ck_clinical_histories_updated_by_non_zero", "updated_by IS NULL OR updated_by <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_clinical_histories_updated_pair", "(updated_at_utc IS NULL) = (updated_by IS NULL)");
                    table.ForeignKey(
                        name: "fk_clinical_histories_clinical_records_clinical_record_id",
                        column: x => x.clinical_record_id,
                        principalSchema: "clinical",
                        principalTable: "clinical_records",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "allergies",
                schema: "clinical",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    clinical_record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    allergen_cipher = table.Column<byte[]>(type: "bytea", nullable: false),
                    reaction_cipher = table.Column<byte[]>(type: "bytea", nullable: true),
                    severity_cipher = table.Column<byte[]>(type: "bytea", nullable: true),
                    source_cipher = table.Column<byte[]>(type: "bytea", nullable: false),
                    recorded_at_utc = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    recorded_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_allergies", x => x.id);
                    table.CheckConstraint("ck_allergies_allergen_cipher_min_len", "octet_length(allergen_cipher) >= 33");
                    table.CheckConstraint("ck_allergies_id_non_zero", "id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_allergies_reaction_cipher_min_len", "reaction_cipher IS NULL OR octet_length(reaction_cipher) >= 33");
                    table.CheckConstraint("ck_allergies_record_id_non_zero", "clinical_record_id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_allergies_recorded_by_non_zero", "recorded_by <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_allergies_severity_cipher_min_len", "severity_cipher IS NULL OR octet_length(severity_cipher) >= 33");
                    table.CheckConstraint("ck_allergies_source_cipher_min_len", "octet_length(source_cipher) >= 33");
                    table.ForeignKey(
                        name: "fk_allergies_clinical_histories_clinical_record_id",
                        column: x => x.clinical_record_id,
                        principalSchema: "clinical",
                        principalTable: "clinical_histories",
                        principalColumn: "clinical_record_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "medical_history_entries",
                schema: "clinical",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    clinical_record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    category_cipher = table.Column<byte[]>(type: "bytea", nullable: false),
                    description_cipher = table.Column<byte[]>(type: "bytea", nullable: false),
                    source_cipher = table.Column<byte[]>(type: "bytea", nullable: false),
                    recorded_at_utc = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    recorded_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_medical_history_entries", x => x.id);
                    table.CheckConstraint("ck_medical_history_entries_category_cipher_min_len", "octet_length(category_cipher) >= 33");
                    table.CheckConstraint("ck_medical_history_entries_description_cipher_min_len", "octet_length(description_cipher) >= 33");
                    table.CheckConstraint("ck_medical_history_entries_id_non_zero", "id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_medical_history_entries_record_id_non_zero", "clinical_record_id <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_medical_history_entries_recorded_by_non_zero", "recorded_by <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("ck_medical_history_entries_source_cipher_min_len", "octet_length(source_cipher) >= 33");
                    table.ForeignKey(
                        name: "fk_medical_history_entries_clinical_histories_clinical_record_id",
                        column: x => x.clinical_record_id,
                        principalSchema: "clinical",
                        principalTable: "clinical_histories",
                        principalColumn: "clinical_record_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_allergies_clinical_record_id",
                schema: "clinical",
                table: "allergies",
                column: "clinical_record_id");

            migrationBuilder.CreateIndex(
                name: "ux_clinical_records_patient_id",
                schema: "clinical",
                table: "clinical_records",
                column: "patient_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_medical_history_entries_clinical_record_id",
                schema: "clinical",
                table: "medical_history_entries",
                column: "clinical_record_id");

            migrationBuilder.CreateIndex(
                name: "ix_patients_search_name",
                schema: "clinical",
                table: "patients",
                column: "search_name");

            migrationBuilder.CreateIndex(
                name: "ux_patients_patient_code",
                schema: "clinical",
                table: "patients",
                column: "patient_code",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "allergies",
                schema: "clinical");

            migrationBuilder.DropTable(
                name: "medical_history_entries",
                schema: "clinical");

            migrationBuilder.DropTable(
                name: "tenant_metadata",
                schema: "clinical");

            migrationBuilder.DropTable(
                name: "clinical_histories",
                schema: "clinical");

            migrationBuilder.DropTable(
                name: "clinical_records",
                schema: "clinical");

            migrationBuilder.DropTable(
                name: "patients",
                schema: "clinical");

            migrationBuilder.DropSequence(
                name: "patient_code_seq",
                schema: "clinical");
        }
    }
}
