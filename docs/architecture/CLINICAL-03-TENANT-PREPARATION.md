# CLINICAL-03 — Preparación segura e idempotente de clínicas mediante gRPC

- **Estado:** Implementado y verificado localmente en `.NET 10` (`63/63` pruebas sobre **PostgreSQL 17 TLS** y servidor **gRPC HTTP/2 TLS** real)
- **Contrato canónico:** [`docs/contracts/proto/platform_clinical/v1/platform_clinical.proto`](../contracts/proto/platform_clinical/v1/platform_clinical.proto)
- **SHA-256 del `.proto`:** `a0943a7eb44ed53358261c0a4a99331d52838da510f57deaa7d76d400308b17a` (`1003` bytes, LF)

---

## 1. Contrato y semántica (`EnsureClinicalTenantReady`)

Clinical expone el servicio gRPC interno `vital.platform_clinical.v1.ClinicalProvisioningService` con el RPC unario `EnsureClinicalTenantReady` (`Saas.Contracts.PlatformClinical.V1`):

- **Entradas obligatorias validadas:**
  - `tenant_id`: UUID no vacío.
  - `operation_id`: UUID no vacío.
  - `provisioning_request_id`: identificador estable no vacío, sin espacios ni caracteres de control, máximo `64` caracteres.
  - `infrastructure_resource_ref`: formato estricto `{namespace}/{cluster-name}@{cluster-uid}`, máximo `128` caracteres, donde `namespace` y `cluster-name` son etiquetas DNS-1123 minúsculas y `cluster-name == $"pg-{tenantId:N}"`.
  - `encryption_key_version`: entero `uint32` `>= 1` (`1` soportado actualmente; versiones posteriores rechazadas con `FailedPrecondition` / `CLINICAL_UNSUPPORTED_KEY_VERSION`).
  - `encryption_key_fingerprint`: exactamente `32` bytes (SHA-256 canónico).
- **Respuestas:**
  - Solo devuelve `OK` cuando el estado es `CLINICAL_PROVISIONING_STATUS_READY` (`1`) e incluye `migration_version` leído del historial real `__ef_migrations_history`, `encryption_key_version` y la huella de `32` bytes **recalculada por Clinical sobre la clave AES cargada**.
  - Nunca devuelve `PENDING` o `FAILED` dentro de una respuesta satisfactoria ni intercambia DSNs, contraseñas, claves AES o datos clínicos.
  - No requiere que la clínica esté en estado `ACTIVA`, no invoca a Identity y no crea datos clínicos de demostración.

---

## 2. Configuración del transporte gRPC TLS (`Clinical.Api`)

Sección `InternalGrpc` (deshabilitada por defecto en [`appsettings.json`](../../src/Clinical.Api/appsettings.json)):

| Clave | Valor por defecto | Descripción |
|---|---|---|
| `InternalGrpc:Enabled` | `false` | Habilita el endpoint interno gRPC HTTP/2 TLS. |
| `InternalGrpc:Port` | `8093` | Puerto HTTPS/HTTP2 dedicado (prohibido colisionar con HTTP `8080`). |
| `InternalGrpc:BindAddress` | `0.0.0.0` | Dirección IP de escucha Kestrel. |
| `InternalGrpc:ServerCertificatePath` | `""` | Ruta PEM del certificado TLS suministrado externamente. |
| `InternalGrpc:ServerPrivateKeyPath` | `""` | Ruta PEM de la clave privada TLS suministrada externamente. |
| `InternalGrpc:InternalServiceKey` / `InternalServiceKeyFilePath` | `""` | Secreto exclusivo Platform–Clinical de mínimo 32 bytes (256 bits). |

Restricciones de seguridad aplicadas al arranque y en cada llamada:
- Si `InternalGrpc:Enabled == true` y falta el certificado, la llave privada, o el secreto de 256 bits, la aplicación falla cerrado antes de aceptar tráfico (sin generar certificados autofirmados en runtime).
- El endpoint gRPC exige `HttpProtocols.Http2` con TLS (`UseHttps`); no existe fallback a `h2c` y las solicitudes no HTTPS son rechazadas (`PermissionDenied` / `CLINICAL_INSECURE_TRANSPORT`).
- El puerto HTTP `8080` conserva `/health/live` y `/health/ready` (`scope: "process-only"`).
- El interceptor de servicio verifica `x-internal-service-key` rechazando encabezados ausentes, vacíos, binarios o duplicados, mediante comparación en tiempo constante (`CryptographicOperations.FixedTimeEquals`) sobre resúmenes SHA-256.

---

## 3. Confianza TLS PostgreSQL (`PC-D07`, `PC-D08`) y conexiones

Sección `TenantDatabases`:

| Clave | Valor por defecto | Descripción |
|---|---|---|
| `TenantDatabases:SecretsDirectory` | `""` | Directorio de solo lectura con archivos `{tenantId:D}.connection`. |
| `TenantDatabases:TrustDirectory` | `/etc/saas/pki/postgresql` | Directorio de solo lectura con CAs públicas PostgreSQL. |
| `TenantDatabases:CommonCaFileName` | `ca.crt` | CA común por defecto para los clusters CloudNativePG. |
| `TenantDatabases:ServiceDnsSuffix` | `svc` | Sufijo DNS esperado para servicios `-rw` CNPG. |
| `TenantDatabases:AllowedPort` | `5432` | Puerto obligatorio (`0` solo en pruebas dinámicas controladas). |
| `TenantDatabases:PreparationLockTimeoutSeconds` | `10` | Tiempo máximo de espera para el lock asesor PostgreSQL. |
| `TenantDatabases:LegacyLabException:Enabled` | `false` | Excepción explícita para cluster legado conservado. |
| `TenantDatabases:LegacyLabException:TenantId` | `null` | UUID exacto autorizado para CA legacy. |
| `TenantDatabases:LegacyLabException:ExpectedHost` | `""` | Hostname exacto autorizado para CA legacy. |
| `TenantDatabases:LegacyLabException:ExpectedInfrastructureResourceRef` | `""` | Referencia `{ns}/{cluster}@{uid}` autorizada para CA legacy. |
| `TenantDatabases:LegacyLabException:CaFileName` | `legacy-lab-ca.crt` | Nombre simple del archivo CA legacy dentro de `TrustDirectory`. |

Garantías implementadas en `FileSystemTenantConnectionResolver`, `StandardCnpgDestinationPolicy` y `PostgreSqlTlsTrustResolver`:
- Exige `Database=clinical`, `Username=clinical_owner`, contraseña no vacía y `SslMode >= Require`.
- Rechaza `Disable`, `Allow`, `Prefer`, `TrustServerCertificate=true` y rutas `RootCertificate` arbitrarias o con traversal en el DSN.
- Actualiza cualquier DSN distribuido con `SslMode=Require` a **`SslMode=VerifyFull`** antes de abrir conexión, vinculando `RootCertificate` exclusivamente al certificado CA público resuelto desde `TrustDirectory`.
- Comprueba el destino determinista (`pg-{tenantId:N}-rw.{namespace}.{ServiceDnsSuffix}` y coincidencia exacta con `InfrastructureResourceRef` durante preparación).
- Nunca hace fallback automático de `ca.crt` a `legacy-lab-ca.crt`.

---

## 4. Claves AES-256-GCM y huella criptográfica canónica

- Contrato consumidor: `TenantEncryption:KeysDirectory` con archivo `{tenantId:D}.v1.key` en Base64 canónico (`32` bytes decodificados). Clinical nunca genera, sustituye ni distribuye claves.
- Fórmula canónica (`ClinicalEncryptionKeyFingerprint`):

```text
SHA256(
    UTF8("saas-vital/clinical/key-fingerprint/v1")
    || 0x00
    || tenant_uuid_bytes (16 bytes big-endian, Guid.ToByteArray(bigEndian: true))
    || key_version_bytes (4 bytes uint32 big-endian)
    || raw_aes_key_bytes (32 bytes)
)
```

- Comparación constante vía `CryptographicOperations.FixedTimeEquals` y limpieza de buffers con `CryptographicOperations.ZeroMemory`.
- **Vectores compartidos verificados:** clave `000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f`:
  1. Tenant `10000000-0000-7000-8000-000000000001`, v`1` -> `ae5c31a063aeeea57c537cced8ff3479387b4ec4b3d5817de98eb824302801ca`
  2. Tenant `20000000-0000-7000-8000-000000000002`, v`1` -> `6130745332d72ddec5298c8e52226061296418c5f2bdc5d49fa7367f6bbf4aaa`
  3. Tenant `10000000-0000-7000-8000-000000000001`, v`2` -> `5da82a091326621ec743a4d86340abe32cf430b0045b999cf292c841f3855293`

---

## 5. Ampliación de `TenantMetadata` y migración EF Core

- Migración nueva: `20261129072208_ExtendTenantMetadataForPreparation` (sin modificar `20261129043333_InitialClinicalSchema`).
- Columnas añadidas a `clinical.tenant_metadata`:
  - `infrastructure_resource_ref` (`character varying(128)`)
  - `initial_provisioning_operation_id` (`uuid`)
  - `initial_provisioning_request_id` (`character varying(64)`)
  - `encryption_key_version` (`bigint`, mapeada a `uint?`)
  - `encryption_key_fingerprint` (`bytea`, exactamente `32` bytes)
- Restricción SQL `ck_tenant_metadata_evidence_coherence`: exige coherencia todo-o-nada (las 5 columnas nulas para marcadores históricos incompletos —rechazados fail-closed en runtime— o las 5 completas y válidas).
- `migration_version` **no** se almacena en `tenant_metadata`: se obtiene en vivo desde `clinical.__ef_migrations_history`.
- **Seguridad en operaciones ordinarias:** `TenantDatabaseSessionFactory.OpenVerifiedSessionAsync` valida la misma instancia `TenantKeyScope` contra `tenant_metadata` (`encryption_key_version` y `encryption_key_fingerprint`) y la reutiliza directamente en `EfPatientPersistence` y `EfClinicalHistoryPersistence` sin segunda lectura del archivo de clave. Cualquier sustitución incompatible del archivo de clave bloquea escrituras y lecturas nuevas preservando los datos existentes.

---

## 6. Exclusión, vinculación atómica, idempotencia y recuperación

- **Exclusión por base (`ClinicalPreparationAdvisoryLock`):** sobre la conexión física `VerifyFull`, adquiere `pg_try_advisory_lock(lockKey)` con clave SHA-256 determinista por `tenantId` (`saas-vital/clinical/prep-lock/v1`), espera acotada (`PreparationLockTimeoutSeconds`) respetando `CancellationToken` y liberación en `DisposeAsync` con `CancellationToken.None` sin ocultar excepciones. Garantiza serialización entre réplicas sin Redis ni locks externos.
- **Inspección previa:** verifica `information_schema.tables`; cualquier esquema o tabla ajena a Clinical aborta con `CLINICAL_UNKNOWN_DATABASE_SCHEMA` (`FailedPrecondition`) sin mutar la BD.
- **Primera vinculación atómica (base vacía):** EF Core `MigrateAsync` no permite anidar una transacción externa sobre `Migrator` cuando la historia de migraciones aún no existe; por ello, sobre BD vacía protegida por el bloqueo asesor, `PostgreSqlClinicalTenantPreparer` genera el script oficial de EF Core con `IMigrator.GenerateScript(options: MigrationsSqlGenerationOptions.NoTransactions)` y ejecuta dentro de **una única transacción ACID PostgreSQL** el DDL completo, los registros en `__ef_migrations_history` y el `INSERT` en `clinical.tenant_metadata`. Si ocurre cualquier fallo intermedio o cancelación, PostgreSQL revierte todo dejando `0` tablas, permitiendo reintento limpio posterior.
- **Estado parcial no atribuible:** si existen tablas `clinical` sin fila válida en `tenant_metadata` (o con evidencia incompleta o de otro tenant), Clinical falla cerrado (`FailedPrecondition`) sin borrar tablas, sin sobrescribir ni degradar esquema.
- **Idempotencia:** ante reintentos con idéntica evidencia tras pérdida de respuesta `READY`, verifica migraciones y `tenant_metadata`, preserva `InitializedAtUtc` y retorna `READY`.

---

## 7. Códigos de error sanitizados y correspondencia gRPC

| `ClinicalErrorCode` / `StableErrorCode` | Código gRPC | Semántica Platform |
|---|---|---|
| `ValidationFailed` (`CLINICAL_INVALID_*`) | `InvalidArgument` | `TerminalFailure` |
| `CLINICAL_CONNECTION_FILE_NOT_PROJECTED`, `CLINICAL_KEY_FILE_NOT_PROJECTED`, `TransientUnavailable` | `Unavailable` | `TransientFailure` |
| `PreparationContention` (`CLINICAL_PREPARATION_BUSY`) | `Aborted` | `TransientFailure` |
| `ResourceExhausted` (`CLINICAL_POSTGRES_RESOURCE_EXHAUSTED`) | `ResourceExhausted` | `TransientFailure` |
| `OperationTimeout` (`CLINICAL_TIMEOUT_EXCEEDED`, `CLINICAL_POSTGRES_TIMEOUT`) | `DeadlineExceeded` | `UncertainTimeout` |
| `CancellationToken` del llamador | `Cancelled` | `UncertainTimeout` (si remoto) |
| `PermissionDenied` (`CLINICAL_POSTGRES_PERMISSION_DENIED`, `CLINICAL_INSECURE_TRANSPORT`) | `PermissionDenied` | `TerminalFailure` |
| Header `x-internal-service-key` ausente/inválido/duplicado | `Unauthenticated` | `TerminalFailure` |
| `PreconditionFailed`, `TenantIdentityMismatch`, `CryptographicIntegrityFailure`, DSN/CA inválido, esquema desconocido, metadata incompatible | `FailedPrecondition` | `TerminalFailure` |
| `PersistenceFailure` / error inesperado | `Internal` | Reintentable vía verificación idempotente según política de Platform |

---

## 8. Criterios de aceptación (`C03-AC01` a `C03-AC15`) y limitaciones

Todos los criterios `C03-AC01`–`C03-AC15` fueron implementados y probados localmente mediante pruebas unitarias e integración real con PostgreSQL 17 TLS y cliente/servidor gRPC HTTP/2 TLS (`63/63` pruebas). Permanece fuera de este incremento la integración en K3s con el Worker real de Platform y `saas-infra` (`PLAT-05C`/`PLAT-05D`).

---

## 9. Handoff técnico para Platform e infraestructura

1. **Parámetros esperados en Kubernetes (`Clinical`):**
   - Activar `InternalGrpc:Enabled=true`, `InternalGrpc:Port=8093`, montar certificado TLS servidor (`ServerCertificatePath` / `ServerPrivateKeyPath`) y secreto compartido exclusivo (`InternalGrpc:InternalServiceKeyFilePath`, mínimo 256 bits) para `x-internal-service-key`.
   - Mantener montaje solo lectura en `/etc/saas/pki/postgresql/` (`ca.crt` y, si aplica al cluster legado, `legacy-lab-ca.crt` junto con la configuración explícita `TenantDatabases:LegacyLabException`).
2. **Desalineación detectada en lectura de `saas-platform` (acción requerida en `PLAT-05C`):**
   - En la revisión en modo lectura del archivo [`ClinicalEncryptionKeyFingerprint.cs`](../../../saas-platform/src/Saas.Platform.Api/Features/Provisioning/ClinicalEncryptionKeyFingerprint.cs) dentro de `saas-platform`, se observó que actualmente calcula la huella usando el prefijo `"vital:clinical:tenant-key:v1"` y la representación UTF-8 de `tenantId.ToString("D")` separada por `0x00` antes de la versión big-endian.
   - Conforme a la conciliación ratificada de **CLINICAL-03** (Sección 8) y sus 3 vectores oficiales, Clinical implementó:
     `UTF8("saas-vital/clinical/key-fingerprint/v1") || 0x00 || tenantId.ToByteArray(bigEndian: true) || keyVersionBigEndian || rawAesKey32Bytes`.
   - Platform deberá alinear su función de huella con la fórmula ratificada y los 3 vectores compartidos antes de integrar `PLAT-05C` en vivo.
