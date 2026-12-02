using Clinical.Domain.Patients;
using Clinical.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Clinical.Infrastructure.Persistence.Configurations;

internal sealed class PatientConfiguration : IEntityTypeConfiguration<PatientRow>
{
    public void Configure(EntityTypeBuilder<PatientRow> builder)
    {
        builder.ToTable("patients", table =>
        {
            table.HasCheckConstraint("ck_patients_id_non_zero", "id <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_patients_patient_code_format", "patient_code ~ '^PAC-[0-9]{6,19}$'");
            table.HasCheckConstraint("ck_patients_given_names_not_blank", "length(btrim(given_names)) > 0");
            table.HasCheckConstraint(
                "ck_patients_first_surname_not_blank",
                "first_surname IS NULL OR length(btrim(first_surname)) > 0");
            table.HasCheckConstraint(
                "ck_patients_second_surname_not_blank",
                "second_surname IS NULL OR length(btrim(second_surname)) > 0");
            table.HasCheckConstraint("ck_patients_search_name_not_blank", "length(btrim(search_name)) > 0");
            table.HasCheckConstraint("ck_patients_birth_date_cipher_min_len", "octet_length(birth_date_cipher) >= 33");
            table.HasCheckConstraint("ck_patients_curp_cipher_min_len", "curp_cipher IS NULL OR octet_length(curp_cipher) >= 33");
            table.HasCheckConstraint("ck_patients_sex_cipher_min_len", "sex_cipher IS NULL OR octet_length(sex_cipher) >= 33");
            table.HasCheckConstraint("ck_patients_gender_cipher_min_len", "gender_cipher IS NULL OR octet_length(gender_cipher) >= 33");
            table.HasCheckConstraint("ck_patients_marital_status_cipher_min_len", "marital_status_cipher IS NULL OR octet_length(marital_status_cipher) >= 33");
            table.HasCheckConstraint("ck_patients_occupation_cipher_min_len", "occupation_cipher IS NULL OR octet_length(occupation_cipher) >= 33");
            table.HasCheckConstraint("ck_patients_phone_cipher_min_len", "phone_cipher IS NULL OR octet_length(phone_cipher) >= 33");
            table.HasCheckConstraint("ck_patients_email_cipher_min_len", "email_cipher IS NULL OR octet_length(email_cipher) >= 33");
            table.HasCheckConstraint("ck_patients_address_cipher_min_len", "address_cipher IS NULL OR octet_length(address_cipher) >= 33");
            table.HasCheckConstraint("ck_patients_emergency_contact_cipher_min_len", "emergency_contact_cipher IS NULL OR octet_length(emergency_contact_cipher) >= 33");
            table.HasCheckConstraint("ck_patients_created_by_non_zero", "created_by <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("ck_patients_updated_pair", "(updated_at_utc IS NULL) = (updated_by IS NULL)");
            table.HasCheckConstraint(
                "ck_patients_updated_at_order",
                "updated_at_utc IS NULL OR updated_at_utc >= created_at_utc");
            table.HasCheckConstraint(
                "ck_patients_updated_by_non_zero",
                "updated_by IS NULL OR updated_by <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint(
                "ck_patients_concurrency_stamp_non_zero",
                "concurrency_stamp <> '00000000-0000-0000-0000-000000000000'");
        });

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id)
            .HasColumnName("id")
            .HasColumnType("uuid")
            .ValueGeneratedNever()
            .IsRequired();

        builder.Property(x => x.PatientCode)
            .HasColumnName("patient_code")
            .HasColumnType($"varchar({PatientCode.MaxLength})")
            .HasMaxLength(PatientCode.MaxLength)
            .IsRequired();

        builder.HasIndex(x => x.PatientCode)
            .IsUnique()
            .HasDatabaseName("ux_patients_patient_code");

        builder.Property(x => x.GivenNames)
            .HasColumnName("given_names")
            .HasColumnType($"varchar({Patient.GivenNamesMaxLength})")
            .HasMaxLength(Patient.GivenNamesMaxLength)
            .IsRequired();

        builder.Property(x => x.FirstSurname)
            .HasColumnName("first_surname")
            .HasColumnType($"varchar({Patient.SurnameMaxLength})")
            .HasMaxLength(Patient.SurnameMaxLength);

        builder.Property(x => x.SecondSurname)
            .HasColumnName("second_surname")
            .HasColumnType($"varchar({Patient.SurnameMaxLength})")
            .HasMaxLength(Patient.SurnameMaxLength);

        builder.Property(x => x.SearchName)
            .HasColumnName("search_name")
            .HasColumnType("text")
            .IsRequired();

        builder.HasIndex(x => x.SearchName)
            .HasDatabaseName("ix_patients_search_name");

        builder.Property(x => x.BirthDateCipher).HasColumnName("birth_date_cipher").HasColumnType("bytea").IsRequired();
        builder.Property(x => x.CurpCipher).HasColumnName("curp_cipher").HasColumnType("bytea");
        builder.Property(x => x.SexCipher).HasColumnName("sex_cipher").HasColumnType("bytea");
        builder.Property(x => x.GenderCipher).HasColumnName("gender_cipher").HasColumnType("bytea");
        builder.Property(x => x.MaritalStatusCipher).HasColumnName("marital_status_cipher").HasColumnType("bytea");
        builder.Property(x => x.OccupationCipher).HasColumnName("occupation_cipher").HasColumnType("bytea");
        builder.Property(x => x.PhoneCipher).HasColumnName("phone_cipher").HasColumnType("bytea");
        builder.Property(x => x.EmailCipher).HasColumnName("email_cipher").HasColumnType("bytea");
        builder.Property(x => x.AddressCipher).HasColumnName("address_cipher").HasColumnType("bytea");
        builder.Property(x => x.EmergencyContactCipher).HasColumnName("emergency_contact_cipher").HasColumnType("bytea");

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
    }
}
