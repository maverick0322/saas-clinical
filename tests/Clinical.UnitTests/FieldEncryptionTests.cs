using System.Security.Cryptography;
using Clinical.Application.Common;
using Clinical.Domain.Patients;
using Clinical.Infrastructure.Security;
using Microsoft.Extensions.Options;
using Xunit;

namespace Clinical.UnitTests;

public sealed class FieldEncryptionTests
{
    private static readonly Guid TenantA = Guid.Parse("10000000-0000-7000-8000-000000000001");
    private static readonly Guid TenantB = Guid.Parse("20000000-0000-7000-8000-000000000002");
    private static readonly Guid RowId1 = Guid.Parse("01936000-0000-7000-8000-000000000001");
    private static readonly Guid RowId2 = Guid.Parse("01936000-0000-7000-8000-000000000002");

    private readonly AesGcmFieldEncryptor _encryptor = new();

    [Fact]
    public void EncryptDecrypt_RoundTripForPrimitivesAndCompositeObjects_UsesRandomNonce()
    {
        using var key = new TenantKeyMaterial(1, RandomNumberGenerator.GetBytes(32));
        var birthDateBytes = ClinicalFieldSerializer.SerializeDateOnly(new DateOnly(1994, 8, 15));

        var cipher1 = _encryptor.Encrypt(key, TenantA, ClinicalEncryptedFields.PatientRecordType, RowId1, ClinicalEncryptedFields.Patient.BirthDate, birthDateBytes);
        var cipher2 = _encryptor.Encrypt(key, TenantA, ClinicalEncryptedFields.PatientRecordType, RowId1, ClinicalEncryptedFields.Patient.BirthDate, birthDateBytes);

        Assert.NotEqual(cipher1, cipher2);
        var decrypted = _encryptor.Decrypt(key, TenantA, ClinicalEncryptedFields.PatientRecordType, RowId1, ClinicalEncryptedFields.Patient.BirthDate, cipher1);
        Assert.Equal(new DateOnly(1994, 8, 15), ClinicalFieldSerializer.DeserializeDateOnly(decrypted));

        var address = PatientAddress.Create("Calle 1", "10", null, "Centro", "Mérida", "Yucatán", "09700", "México")!;
        var addrCipher = _encryptor.Encrypt(key, TenantA, ClinicalEncryptedFields.PatientRecordType, RowId1, ClinicalEncryptedFields.Patient.Address, ClinicalFieldSerializer.SerializeAddress(address));
        var addrDecrypted = ClinicalFieldSerializer.DeserializeAddress(
            _encryptor.Decrypt(key, TenantA, ClinicalEncryptedFields.PatientRecordType, RowId1, ClinicalEncryptedFields.Patient.Address, addrCipher));
        Assert.Equal(address, addrDecrypted);
    }

    [Fact]
    public void Decrypt_WrongKeyTamperedEnvelopeOrAadMismatch_FailsClosedWithoutLeakingPlaintext()
    {
        using var keyA = new TenantKeyMaterial(1, RandomNumberGenerator.GetBytes(32));
        using var keyB = new TenantKeyMaterial(1, RandomNumberGenerator.GetBytes(32));

        var secretText = "AlergiaGravePenicilina";
        var cipher = _encryptor.Encrypt(
            keyA,
            TenantA,
            ClinicalEncryptedFields.AllergyRecordType,
            RowId1,
            ClinicalEncryptedFields.Allergy.Allergen,
            ClinicalFieldSerializer.SerializeUtf8(secretText));

        // Wrong key
        var wrongKeyEx = Assert.Throws<ClinicalApplicationException>(() =>
            _encryptor.Decrypt(keyB, TenantA, ClinicalEncryptedFields.AllergyRecordType, RowId1, ClinicalEncryptedFields.Allergy.Allergen, cipher));
        Assert.Equal(ClinicalErrorCode.CryptographicIntegrityFailure, wrongKeyEx.ErrorCode);
        Assert.DoesNotContain(secretText, wrongKeyEx.Message, StringComparison.Ordinal);

        // Tampered ciphertext
        var badCipher = (byte[])cipher.Clone();
        badCipher[^1] ^= 0xFF;
        Assert.Throws<ClinicalApplicationException>(() =>
            _encryptor.Decrypt(keyA, TenantA, ClinicalEncryptedFields.AllergyRecordType, RowId1, ClinicalEncryptedFields.Allergy.Allergen, badCipher));

        // Tampered tag
        var badTag = (byte[])cipher.Clone();
        badTag[1 + 4 + 12] ^= 0x01;
        Assert.Throws<ClinicalApplicationException>(() =>
            _encryptor.Decrypt(keyA, TenantA, ClinicalEncryptedFields.AllergyRecordType, RowId1, ClinicalEncryptedFields.Allergy.Allergen, badTag));

        // Tampered nonce
        var badNonce = (byte[])cipher.Clone();
        badNonce[1 + 4] ^= 0x01;
        Assert.Throws<ClinicalApplicationException>(() =>
            _encryptor.Decrypt(keyA, TenantA, ClinicalEncryptedFields.AllergyRecordType, RowId1, ClinicalEncryptedFields.Allergy.Allergen, badNonce));

        // Unsupported format version
        var badFormat = (byte[])cipher.Clone();
        badFormat[0] = 0x02;
        Assert.Throws<ClinicalApplicationException>(() =>
            _encryptor.Decrypt(keyA, TenantA, ClinicalEncryptedFields.AllergyRecordType, RowId1, ClinicalEncryptedFields.Allergy.Allergen, badFormat));

        // Mismatched key version in header
        var badKeyVer = (byte[])cipher.Clone();
        badKeyVer[4] = 2;
        Assert.Throws<ClinicalApplicationException>(() =>
            _encryptor.Decrypt(keyA, TenantA, ClinicalEncryptedFields.AllergyRecordType, RowId1, ClinicalEncryptedFields.Allergy.Allergen, badKeyVer));

        // Truncated envelope
        Assert.Throws<ClinicalApplicationException>(() =>
            _encryptor.Decrypt(keyA, TenantA, ClinicalEncryptedFields.AllergyRecordType, RowId1, ClinicalEncryptedFields.Allergy.Allergen, cipher[..16]));

        // AAD substitution: tenant, record type, row id, field name
        Assert.Throws<ClinicalApplicationException>(() =>
            _encryptor.Decrypt(keyA, TenantB, ClinicalEncryptedFields.AllergyRecordType, RowId1, ClinicalEncryptedFields.Allergy.Allergen, cipher));
        Assert.Throws<ClinicalApplicationException>(() =>
            _encryptor.Decrypt(keyA, TenantA, ClinicalEncryptedFields.MedicalHistoryEntryRecordType, RowId1, ClinicalEncryptedFields.Allergy.Allergen, cipher));
        Assert.Throws<ClinicalApplicationException>(() =>
            _encryptor.Decrypt(keyA, TenantA, ClinicalEncryptedFields.AllergyRecordType, RowId2, ClinicalEncryptedFields.Allergy.Allergen, cipher));
        Assert.Throws<ClinicalApplicationException>(() =>
            _encryptor.Decrypt(keyA, TenantA, ClinicalEncryptedFields.AllergyRecordType, RowId1, ClinicalEncryptedFields.Allergy.Reaction, cipher));
    }

    [Fact]
    public void FileSystemTenantKeyResolver_FailsClosedOnMissingMalformedOrUnknownVersion()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"clinical-key-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var validKey = RandomNumberGenerator.GetBytes(32);
            var validBase64 = Convert.ToBase64String(validKey);
            File.WriteAllText(Path.Combine(tempDir, $"{TenantA:D}.v1.key"), validBase64);

            var shortKeyTenant = Guid.NewGuid();
            File.WriteAllText(Path.Combine(tempDir, $"{shortKeyTenant:D}.v1.key"), Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)));

            var invalidBase64Tenant = Guid.NewGuid();
            File.WriteAllText(Path.Combine(tempDir, $"{invalidBase64Tenant:D}.v1.key"), "not-base64!!!");

            var resolver = new FileSystemTenantKeyResolver(Options.Create(new TenantEncryptionOptions { KeysDirectory = tempDir }));

            using var resolved = resolver.ResolveKey(TenantA, 1);
            Assert.Equal(validKey, resolved.KeyBytes.ToArray());

            // Unknown version v2 must never fall back to v1 or auto-create v2
            var v2Ex = Assert.Throws<ClinicalApplicationException>(() => resolver.ResolveKey(TenantA, 2));
            Assert.Equal(ClinicalErrorCode.EncryptionKeyUnavailable, v2Ex.ErrorCode);
            Assert.False(File.Exists(Path.Combine(tempDir, $"{TenantA:D}.v2.key")));

            Assert.Throws<ClinicalApplicationException>(() => resolver.ResolveKey(Guid.Empty, 1));
            Assert.Throws<ClinicalApplicationException>(() => resolver.ResolveKey(TenantB, 1));
            Assert.Throws<ClinicalApplicationException>(() => resolver.ResolveKey(shortKeyTenant, 1));
            var badFormatEx = Assert.Throws<ClinicalApplicationException>(() => resolver.ResolveKey(invalidBase64Tenant, 1));
            Assert.DoesNotContain("not-base64", badFormatEx.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
