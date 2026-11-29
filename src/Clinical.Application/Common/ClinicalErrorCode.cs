namespace Clinical.Application.Common;

public enum ClinicalErrorCode
{
    ValidationFailed = 1,
    NotFound = 2,
    ConcurrencyConflict = 3,
    BusinessRuleConflict = 4,
    TenantIdentityMismatch = 5,
    TenantDatabaseNotInitialized = 6,
    TenantConnectionUnavailable = 7,
    EncryptionKeyUnavailable = 8,
    CryptographicIntegrityFailure = 9,
    PersistenceFailure = 10
}
