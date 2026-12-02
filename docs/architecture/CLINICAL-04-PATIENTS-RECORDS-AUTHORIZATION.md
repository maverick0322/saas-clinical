# CLINICAL-04 — Pacientes, expedientes, asignación profesional principal y autorización efectiva multitenant

## 1. Propósito y alcance

Este documento describe la arquitectura, contratos, reglas de autorización, persistencia multitenant, concurrencia, auditoría atómica y superficie HTTP implementados en **CLINICAL-04** sobre el microservicio `Clinical` de SaaS Vital.

Incluye:

- Autenticación JWT RS256 conforme a `IDENTITY-SEC-01`.
- Clientes gRPC sobre TLS (`https://`) hacia `Platform` (`TenantAccessService`) e `Identity` (`IdentityDirectoryService`).
- Resolución efectiva por petición (`EffectiveAuthorizationResolver`) y matriz de autorización (`ClinicalAuthorizationPolicy`).
- Entidad `PrimarySpecialistAssignment`, historial inmutable y exclusión parcial en PostgreSQL 17.
- Auditoría funcional atómica (`ClinicalAuditEvent`) en la base de datos del tenant, sin PII ni valores clínicos.
- 9 endpoints HTTP versionados bajo `/v1/patients` y `/v1/clinical-records`, contrato OpenAPI (`/openapi/v1.json`) y manejo centralizado `ProblemDetails`.

## 2. Flujo de autenticación y autorización por petición

1. **Validación JWT RS256 (`ClinicalJwtOptions`, `Program.cs`):**
   - Algoritmo permitido exclusivamente `RS256` (`ValidAlgorithms = [SecurityAlgorithms.RsaSha256]`).
   - Clave pública RSA >= 2048 bits (`Jwt:PublicKeyPem` o `Jwt:PublicKeyPemPath`); rechaza explícitamente claves privadas (`PRIVATE KEY`).
   - Valida `iss` (`saas-identity`), `aud` (`vital-saas`), expiración (`exp`, `RequireExpirationTime = true`) con `ClockSkewSeconds = 30`, y `MapInboundClaims = false`.
   - Si no hay clave pública configurada (p. ej. contenedor solo para probes `/health/*`), genera una clave efímera inalcanzable (*fail-closed*).
2. **Extracción estricta de claims (`ClaimsPrincipalExtensions`):**
   - Exige presencia única y válida de `sub` (GUID no vacío), `tenant_id` (GUID no vacío) y `role` (cadena exacta; rechaza enteros o duplicados).
   - Rechaza `SUPER_ADMIN` con `403 Forbidden` (`CLINICAL_SUPER_ADMIN_FORBIDDEN`).
   - Cualquier ausencia o ambigüedad de claims produce `401 Unauthorized`.
3. **Resolución efectiva concurrente (`EffectiveAuthorizationResolver`):**
   - Consulta en paralelo a `Platform` (`GetTenantAccessState`) y a `Identity` (`GetAccountAuthorizationContext`).
   - **Platform:** exige coincidencia exacta de `tenant_id`, estado `ACTIVA` y `may_authenticate == true`. Rechaza `SUSPENDIDA` (`CLINICAL_TENANT_SUSPENDED`), `PENDIENTE_ADMIN` (`CLINICAL_TENANT_PENDING_ADMIN`) y `ACTIVA` con `may_authenticate == false` (`403`).
   - **Identity:** exige coincidencia exacta de `tenant_id`, `account_id` y `role` contra el JWT, `active == true` y `must_change_password == false`.
   - Respuestas incoherentes o fallos de transporte/disponibilidad (`Unavailable`, `DeadlineExceeded`, `Unauthenticated` del canal interno) se traducen a `503 Service Unavailable`.

## 3. Transporte gRPC TLS interno (`Platform` e `Identity`)

- Implementado en `GrpcTlsClientChannelFactory`, `GrpcPlatformTenantAccessClient` y `GrpcIdentityDirectoryClient`.
- Prohíbe `http://` (`h2c`): exige `https://` absoluto.
- Valida cadena TLS contra CA explícita (`ServerCaCertificatePath`) mediante `X509ChainTrustMode.CustomRootTrust`, ventana de vigencia, EKU `1.3.6.1.5.5.7.3.1` (*Server Authentication*) y coincidencia de hostname/SAN.
- Envía cabecera `x-internal-service-key` desde archivo:
  - `Platform`: secreto canónico Base64URL de 43 caracteres sin padding (32 bytes).
  - `Identity`: secreto UTF-8 de al menos 32 bytes.
- Contratos Protobuf intactos en:
  - `docs/contracts/proto/platform_identity/v1/platform_identity.proto`
  - `docs/contracts/proto/identity_directory/v1/identity_directory.proto`
  - `docs/contracts/proto/platform_clinical/v1/platform_clinical.proto`

## 4. Matriz de autorización y excepción controlada de `AUXILIAR`

| Capacidad | `ADMIN_CLINICA` | `ESPECIALISTA` | `AUXILIAR` |
| --- | --- | --- | --- |
| Registrar paciente (`POST /v1/patients`) | Permitido | Requiere `can_register_patients` | Requiere `can_register_patients` |
| Buscar / verificar duplicados / leer paciente | Todos los del tenant | Solo con asignación principal activa propia | Solo con asignación principal activa hacia alguno de `linked_specialist_ids` |
| Actualizar datos administrativos (`PUT /v1/patients/{id}`) | Todos los del tenant | Denegado (`403`) | Solo pacientes accesibles por `linked_specialist_ids` |
| Ver cabecera de expediente (`GET /v1/clinical-records/{id}`) | Todos los del tenant | Solo asignación principal activa propia | Solo por `linked_specialist_ids` |
| Asignación principal inicial (`POST .../primary-assignment`) | Requiere `can_assign_initial_primary` | Denegado (`403`) | **Excepción controlada** (ver abajo) |
| Reasignación principal (`PUT .../primary-assignment`) | Permitido | Denegado (`403`) | Denegado (`403`) |
| Historial de asignaciones (`GET .../assignment-history`) | Todos los del tenant | Solo si es el principal activo actual | Denegado (`403`) |

**Excepción controlada para `AUXILIAR` en asignación inicial:** solo procede si se cumplen simultáneamente:

1. `can_assign_initial_primary == true`.
2. `clinical_record.created_by == account_id` del auxiliar.
3. El expediente no tiene asignación principal activa.
4. El `specialist_account_id` destino pertenece a `linked_specialist_ids`.

Además, para cualquier asignación o reasignación, Clinical valida en `IdentityDirectoryService.GetSpecialist` que el especialista exista en el mismo tenant y tenga `active == true`.

## 5. Aislamiento multitenant e IDOR/BOLA

- Cada petición resuelve su conexión y clave de cifrado únicamente a partir del `tenant_id` validado en el JWT + resolución efectiva, nunca desde parámetros de ruta o cuerpo.
- En búsquedas SQL (`SearchPatients`) y detección de duplicados (`CheckDuplicatePatients`), el filtro de alcance (`ClinicalPatientAccessScope`) se aplica en SQL mediante `EXISTS` sobre `primary_specialist_assignments` activos **antes** de `CountAsync`, `Skip` y `Take`, evitando filtración de conteos o registros fuera de alcance.
- Los recursos existentes fuera del alcance del actor devuelven `404 Not Found` (`CLINICAL_RESOURCE_NOT_FOUND`), sin revelar su existencia.

## 6. Superficie HTTP (`/v1`) y OpenAPI

| Método y ruta | Propósito | Códigos principales |
| --- | --- | --- |
| `POST /v1/patients` | Alta atómica de paciente y expediente clínico | `201`, `400`, `401`, `403`, `503` |
| `POST /v1/patients/search` | Búsqueda paginada (término >= 4 caracteres) | `200`, `400`, `401`, `403`, `503` |
| `POST /v1/patients/duplicate-check` | Verificación no bloqueante de posibles duplicados | `200`, `400`, `401`, `403`, `503` |
| `GET /v1/patients/{patientId:guid}` | Lectura administrativa de paciente | `200`, `401`, `403`, `404`, `503` |
| `PUT /v1/patients/{patientId:guid}` | Actualización administrativa con `ExpectedConcurrencyStamp` | `200`, `400`, `401`, `403`, `404`, `409`, `503` |
| `GET /v1/clinical-records/{recordId:guid}` | Cabecera administrativa del expediente y asignación activa | `200`, `401`, `403`, `404`, `503` |
| `POST /v1/clinical-records/{recordId:guid}/primary-assignment` | Asignación inicial de especialista principal | `201`, `400`, `401`, `403`, `404`, `409`, `503` |
| `PUT /v1/clinical-records/{recordId:guid}/primary-assignment` | Reasignación atómica de especialista principal | `200`, `400`, `401`, `403`, `404`, `409`, `503` |
| `GET /v1/clinical-records/{recordId:guid}/assignment-history` | Historial cronológico de asignaciones principales | `200`, `401`, `403`, `404`, `503` |

- OpenAPI se expone en `/openapi/v1.json` cuando `OpenApi:Enabled` es `true`.
- Todos los errores se normalizan con `ProblemDetails` (`ClinicalHttpErrorMapper` y `ClinicalHttpExceptionHandler`) incluyendo `code` estable y `traceId`.
- `/health/live` y `/health/ready` permanecen anónimos y sin dependencias de red.

## 7. Modelo de datos, migración y concurrencia

- Migración EF Core 10: `20261201225345_AddPrimaryAssignmentsAndAudit`.
- Tabla `clinical.primary_specialist_assignments`:
  - Historial inmutable (`assigned_at_utc`, `assigned_by_account_id`, `ended_at_utc`, `ended_by_account_id`).
  - Índice único parcial `ux_primary_assignments_active_record` sobre `(clinical_record_id) WHERE ended_at_utc IS NULL`, garantizando como máximo un especialista principal activo por expediente.
  - En asignaciones iniciales y reasignaciones, la persistencia bloquea la fila de `clinical_records` con `SELECT ... FOR UPDATE` dentro de una transacción explícita.
- Tabla `clinical.clinical_audit_events`:
  - Registra `id`, `occurred_at_utc`, `actor_account_id`, `actor_role`, `operation`, `resource_type`, `resource_id`, `outcome`, `reason_code`, `correlation_id`.
  - Se escribe dentro de la misma transacción que la mutación de dominio para operaciones exitosas y en transacción independiente para denegaciones auditadas; nunca almacena PII ni contenido clínico.

## 8. Configuración relevante (`appsettings.json` / variables de entorno)

- `OpenApi:Enabled`: booleano (`false` por defecto).
- `Jwt:AuthenticationEnabled` (`false` por defecto para modo técnico/health-only; `true` obligatorio en despliegues clínicos con `Jwt:PublicKeyPem` o `Jwt:PublicKeyPemPath`), `Jwt:Issuer`, `Jwt:Audience`, `Jwt:PublicKeyPem`, `Jwt:PublicKeyPemPath`, `Jwt:ClockSkewSeconds`.
- `Platform:GrpcAddress`, `Platform:ServerCaCertificatePath`, `Platform:InternalServiceKeyFilePath`, `Platform:TimeoutSeconds`.
- `Identity:GrpcAddress`, `Identity:ServerCaCertificatePath`, `Identity:InternalServiceKeyFilePath`, `Identity:TimeoutSeconds`.

## 9. Verificación ejecutada

- Compilación `.NET 10.0.402` en configuración `Release`: `0 Warning(s)`, `0 Error(s)`.
- Pruebas unitarias (`Clinical.UnitTests`): `46/46` aprobadas.
- Pruebas de integración (`Clinical.IntegrationTests`) con PostgreSQL 17 TLS en Testcontainers y servidores Kestrel HTTP/2 TLS para Platform e Identity: `42/42` aprobadas (`88/88` totales).
- Auditoría Roslyn AST de complejidad ciclomática sobre `src/`: `361` métodos analizados, `4` con `CC > 10` (`AssignInitialPrimarySpecialistHandler.HandleAsync` `CC=18`, `ReassignPrimarySpecialistHandler.HandleAsync` `CC=11`, `GrpcIdentityDirectoryClient.GetSpecialistAsync` `CC=11`, `EfPatientPersistence.UpdateAdministrativeAsync` `CC=11`), justificados por validación explícita de invariantes, seguridad anti-oráculo, control transaccional `FOR UPDATE` y mapeo gRPC.
- Contenedor Docker: usuario no privilegiado `uid=1654(app)` y probes `/health/live` (`200`), `/health/ready` (`200`), `/health/unknown` (`404`), más `POST /v1/patients/search` (`401`) bajo `AuthenticationEnabled=false`.

## 10. CLINICAL-04-FIX

### 10.1. Matriz de correcciones y pruebas de regresión

| Hallazgo | Corrección | Archivo y método | Prueba de regresión | Resultado |
| --- | --- | --- | --- | --- |
| `H-01` | Rechazo previo de `ESPECIALISTA` (`403`) y re-verificación de asignación principal dentro de transacción con bloqueo `SELECT ... FOR UPDATE` sobre `clinical_records` | `UpdatePatientAdministrativeHandler.HandleAuthorizedAsync`, `EfPatientPersistence.UpdateAdministrativeAsync` | `H01_DeterministicLock_AuxiliarUpdateRejectedAfterConcurrentReassignment` | `PASS` |
| `H-02` | Evaluación de rol y permisos independientes del recurso antes de consultar BD; respuesta indistinguible `404` para `AUXILIAR` sobre pacientes ajenos | `GetAssignmentHistoryHandler.HandleAsync`, `AssignInitialPrimarySpecialistHandler.HandleAsync`, `UpdatePatientAdministrativeHandler.HandleAuthorizedAsync` | `HttpMatrix_EnforcesPermissionsScopedDuplicatesAndEliminatesExistenceOracles` | `PASS` |
| `H-03` | Precondición `ExpectedActiveAssignmentId` (`409` en conflicto), `SaveChangesAsync` explícito tras cierre de asignación previa y segundo `SaveChangesAsync` para alta + auditoría en la misma transacción | `EfPrimaryAssignmentPersistence.ReassignAsync`, `ReassignPrimarySpecialistHandler.HandleAsync`, `ClinicalRecordEndpoints` | `H03_ConcurrentReassignmentsRaceAndRollback_PreserveIntegrityAndHistory` | `PASS` |
| `H-04` | Opción explícita `Jwt:AuthenticationEnabled` (que fuerza clave efímera inalcanzable incluso si hay clave pública configurada) y validación *fail-fast* al arranque (`LogCritical` + excepción ante PEM privado, `< 2048` bits, corrupto o faltante con auth habilitada) | `ClinicalJwtOptions.CreateTokenValidationParameters`, `Program.ValidateJwtConfigurationAtStartup` | `StartupJwtValidation_FailsFastOnInvalidConfig_AndAllowsTechnicalModeWhenDisabled`, `AuthenticationDisabled_WithValidPublicKeyAndAuthorizedTenant_RejectsWith401WithoutExecutingBusinessOperation` | `PASS` |
| `H-05` | Propagación de `OperationCanceledException` cuando `StatusCode.Cancelled` coincide con cancelación del llamador, sin `LogError` ni conversión a `503` | `GrpcPlatformTenantAccessClient.GetTenantAccessStateAsync`, `GrpcIdentityDirectoryClient.GetAccountAuthorizationContextAsync`, `GetSpecialistAsync` | `JwtAndEffectiveAuth_HandlesDuplicateClaimsMalformedTokenInactiveAccountTimeoutAndCancellation` | `PASS` |
| `H-06` | Validación exacta de `TenantId` y `SpecialistId` en respuesta de `GetSpecialistAsync`, distinguiendo incoherencia (`503`) de destinatario inválido/inactivo (`409`) | `AssignInitialPrimarySpecialistHandler.HandleAsync`, `ReassignPrimarySpecialistHandler.HandleAsync` | `AuxiliarAndSpecialistValidation_RejectsRevokedPermissionsInactiveCrossTenantAndIncoherentId` | `PASS` |
| `H-07` | Rechazo de fallback a Common Name (`allowCommonName: false`, exige SAN válido) y liberación explícita de `X509Certificate2Collection` al destruir clientes gRPC | `GrpcTlsClientChannelFactory.ValidateServerCertificate`, `DisposeCertificateCollection`, `GrpcPlatformTenantAccessClient.Dispose`, `GrpcIdentityDirectoryClient.Dispose` | `GrpcTlsFactory_RejectsHttpH2cAndInvalidKeysAndCerts` | `PASS` |
| `H-08` | Cobertura de regresión para oráculos, concurrencia determinista, evolución `CLINICAL-03 -> CLINICAL-04`, especialista inactivo/incoherente, timeouts y cancelación | `ClinicalFixRegressionIntegrationTests`, `ClinicalAuthorizationUnitTests` | Suite completa `46/46` unit + `42/42` int | `PASS` |
| `H-09` | Filtrado SQL por alcance en `GetByIdAsync` antes de materializar y descifrar PII con AES-256-GCM | `EfPatientPersistence.GetByIdAsync`, `GetPatientHandler.GetByIdAuthorizedAsync` | `EndToEnd_ClinicalFlow_EnforcesIsolationScopeAssignmentsConcurrencyAndAudit` | `PASS` |
| `H-10` | Auditoría proporcional de `SEARCH_PATIENTS` y `CHECK_DUPLICATE_PATIENTS` sin términos ni PII, y `LogWarning` sanitizado en rechazos pre-auth `401` | `SearchPatientsHandler.HandleAuthorizedAsync`, `CheckDuplicatePatientsHandler.HandleAuthorizedAsync`, `ClinicalAuthorizationRequestExecutor.ExecuteAsync` | `FunctionalAudit_RecordsAllOperationsAndDenials_WithoutPiiOrSensitiveData` | `PASS` |

### 10.2. Decisiones y ajustes relevantes

- **Contrato HTTP de reasignación (`PUT /v1/clinical-records/{recordId:guid}/primary-assignment`):** el cuerpo `ReassignPrimarySpecialistHttpRequest` requiere `SpecialistAccountId` y `ExpectedActiveAssignmentId` (`Guid` no vacío). Si la asignación activa cambió antes de confirmar la escritura, devuelve `409 Conflict` (`CLINICAL_PRIMARY_ASSIGNMENT_CONCURRENCY_CONFLICT`). Ejemplo:
  ```json
  {
    "specialistAccountId": "01940000-0000-7000-8000-000000000002",
    "expectedActiveAssignmentId": "01940000-0000-7000-8000-000000000010"
  }
  ```
- **Modo técnico vs. autenticación clínica (`Jwt:AuthenticationEnabled`):** `appsettings.json` fija `AuthenticationEnabled: false` para permitir probes `/health/*` y preparación interna (`CLINICAL-03`) sin claves JWT montadas; en ese modo `ClinicalJwtOptions` utiliza siempre la clave efímera inalcanzable (rechazando con `401` todas las rutas `/v1/*` incluso si existe una clave pública válida configurada), validando igualmente cualquier material de clave configurado. Cuando `AuthenticationEnabled: true`, la ausencia o invalidez de clave pública aborta el arranque con `LogCritical`.
- **Política TLS SAN y wildcards (`H-07`):** se deshabilitó `allowCommonName` (`false`) para exigir SAN DNS/IP válido; `allowWildcards` se conserva (`true`) únicamente bajo cadena validada con `CustomRootTrust` hacia la CA explícita de infraestructura.
- **Alcance de la métrica Roslyn CC (`H-10`):** `AnalyzeCc.cs` inspecciona `BaseMethodDeclarationSyntax` bajo `src/` excluyendo `obj/`, `bin/` y `Migrations/`. Las instrucciones de nivel superior en `Program.cs` (`ValidateJwtConfigurationAtStartup` tiene 2 ramas `try/catch` + `if`), accesores de propiedades y lambdas inline de Minimal API en `PatientEndpoints` / `ClinicalRecordEndpoints` fueron revisados estáticamente y mantienen rutas cortas sin lógica de negocio.
