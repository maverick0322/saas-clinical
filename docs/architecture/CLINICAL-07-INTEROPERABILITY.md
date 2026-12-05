# CLINICAL-07 — Cronología clínica e interoperabilidad

## 1. Propósito y alcance

`CLINICAL-07` completa las capacidades de cronología clínica e interoperabilidad segura de `saas-clinical` sobre la rama `feature/clinical-07-interoperability`:

- **Bloque A:** `GET /v1/clinical-records/{recordId}/timeline` — historial cronológico unificado y paginado para especialistas legitimados.
- **Bloque B:** `vital.clinical_access.v1.ClinicalAccessService` — evaluación de acceso por capacidad y ámbito autorizado de pacientes para `Agenda`, `Billing` y `Documents`.
- **Bloque C:** `vital.clinical_encounter.v1.ClinicalEncounterService` — `GetEncounterSummary` con proyección SQL mínima para `Billing`.
- **Bloque D:** Consumo gRPC TLS real de `vital.agenda_reference.v1.AgendaReferenceService` al iniciar atenciones con `AppointmentId`, más índice único parcial `ux_clinical_encounters_appointment_id`.
- **Bloque E:** `GET /v1/metrics/clinic/encounters` — agregado BI de atenciones `FINALIZADA` bajo semántica GMT-6.

## 2. Inventario HTTP definitivo (40 rutas protegidas + 3 operacionales)

- **Operacionales (3):** `GET /health/live` (anónimo), `GET /health/ready` (anónimo), `GET /openapi/v1.json` (condicional).
- **Heredadas (`CLINICAL-04` + `CLINICAL-05/06`, 38 rutas):** `/v1/patients` (5), `/v1/clinical-records` (4 + 3 tratantes + 7 historia + 2 preparaciones + 2 atenciones), `/v1/preparations` (4), `/v1/encounters` (2 + 2 notas + 2 indicaciones), `/v1/clinical-notes` (5).
- **Nuevas en `CLINICAL-07` (2 rutas):**
  - `GET /v1/clinical-records/{recordId}/timeline`: exclusivo `ESPECIALISTA` con acceso activo; filtros `fromDateGmt6`, `toDateGmt6`, `page`, `pageSize` (máx. `50`); excluye `BORRADOR` y `clinical_audit_events`; cero descifrado.
  - `GET /v1/metrics/clinic/encounters`: exclusivo `ADMIN_CLINICA`; filtros `fromDateGmt6`, `toDateGmt6`; devuelve `ClinicalKpiEnvelopeView` (`KpiKey = "COMPLETED_ENCOUNTERS"`, `Status = "AVAILABLE"`).

## 3. Contratos Protobuf y SHA-256

| Contrato | Archivo | SHA-256 |
|---|---|---|
| `platform_clinical` v1 | `docs/contracts/proto/platform_clinical/v1/platform_clinical.proto` | `A0943A7EB44ED53358261C0A4A99331D52838DA510F57DEA...` (intacto) |
| `platform_identity` v1 | `docs/contracts/proto/platform_identity/v1/platform_identity.proto` | `E543276CA163FECA302914CA45D85AB93F7EA9B802935463...` (intacto) |
| `identity_directory` v1 | `docs/contracts/proto/identity_directory/v1/identity_directory.proto` | `6F26AC359658FFD99E42CEEAC9D3174505D54E3758B24E80...` (intacto) |
| `agenda_reference` v1 | `docs/contracts/proto/agenda_reference/v1/agenda_reference.proto` | `1508907FA2D4AF9909A3AA4E60708B11649963FD89B00CA1741933B4133C0156` |
| `clinical_access` v1 | `docs/contracts/proto/clinical_access/v1/clinical_access.proto` | `3E1AFAD072A29BBCD36ED44F29D7BD8D77BDC86F8228776FB0094491C98723C7` |
| `clinical_encounter` v1 | `docs/contracts/proto/clinical_encounter/v1/clinical_encounter.proto` | `E2DC14A2E9738584A49266C17B58DD3C65E2C5B098B3863AF4F833FC31F34CB0` |

## 4. Matriz consumidor–RPC–capacidad y seguridad gRPC TLS

El servidor interno HTTP/2 TLS (`InternalGrpc:Port`, por defecto `8093`) exige `Request.IsHttps` y autenticación por credencial independiente (`x-internal-service-key` comparada con SHA-256 en tiempo constante) configurada en `InternalGrpc:Consumers:<Nombre>:ServiceKeyFilePath` (mínimo 32 bytes UTF-8, rechazando claves duplicadas):

- **`Platform`:** únicamente `ClinicalProvisioningService.EnsureClinicalTenantReady`.
- **`Agenda`:** `ClinicalAccessService` con capacidades `AGENDA_LIST_APPOINTMENTS`, `AGENDA_READ_APPOINTMENT`, `AGENDA_MANAGE_APPOINTMENT` (incluyendo `ADMIN_UNASSIGNED_INITIAL_APPOINTMENT` para `ADMIN_CLINICA` cuando no existe responsable principal).
- **`Billing`:** `ClinicalAccessService` con `BILLING_READ_PATIENT_BILLING`, `BILLING_MANAGE_BILLING` (`ADMIN_CLINICA` y `AUXILIAR` vinculado), y `ClinicalEncounterService.GetEncounterSummary` (sin motivo ni datos clínicos).
- **`Documents`:** `ClinicalAccessService` con `DOCUMENTS_READ_STUDY` (`ESPECIALISTA` y `AUXILIAR` con vínculo clínico activo) y `DOCUMENTS_UPLOAD_STUDY` (exclusivo `ESPECIALISTA` con vínculo activo y `CanUploadStudies = true`).

Cualquier cruce de consumidor/capacidad devuelve `StatusCode.PermissionDenied` (`[CLINICAL_CONSUMER_FORBIDDEN]`).

## 5. Integración saliente con Agenda y 5ª migración

- Configuración saliente en sección `Agenda` (`GrpcAddress`, `ServerCaCertificatePath`, `InternalServiceKeyFilePath`, `TimeoutSeconds`) mediante `GrpcTlsClientChannelFactory` (`https://`, CA, SAN, sin `h2c`).
- Al iniciar una atención con `AppointmentId != null`, Clinical valida primero rol/alcance y `patient_id` del expediente, consulta `AgendaReferenceService.GetAppointmentReference` **fuera** de la transacción de escritura, exige coincidencia `(TenantId, AppointmentId, PatientId, SpecialistId)` y estado en `{PROGRAMADA, CONFIRMADA, EN_CURSO, COMPLETADA}`, y persiste la atención en transacción ACID protegiendo la cardinalidad 1:1 mediante el índice único parcial `ux_clinical_encounters_appointment_id` (`409 CLINICAL_APPOINTMENT_ALREADY_LINKED`).
- 5ª migración EF Core 10: `20261202073312_AddEncounterAppointmentUniqueness` (conservando intactas las 4 migraciones anteriores).

## 6. Límites de consistencia distribuida y handoffs pendientes

- La verificación de cita contra Agenda refleja el estado observado al momento de la consulta gRPC; no existe transacción distribuida 2PC/Saga entre Agenda y Clinical.
- `GetAuthorizedPatientScope` aplica un límite explícito `DefaultMaxScopeLimit = 10_000` (`ResourceExhausted` si se excede, sin truncado silencioso).
- Los consumidores reales (`saas-agenda`, `saas-billing`, `saas-documents`, `BI`) conservan sus adaptadores locales actuales hasta que se integren en sus respectivos repositorios.
- Permisos excepcionales temporales `PC-01` y composición de documentos externos en el historial (`CU-08` completo) permanecen fuera de este incremento.

## 7. Verificación local

- Build `Release` (`.NET 10.0.402`): `0 Warning(s)`, `0 Error(s)`.
- Pruebas automatizadas: **110/110** aprobadas (**55/55** unitarias + **55/55** integración PostgreSQL 17 TLS / Kestrel HTTP/2 TLS).
- Roslyn CC (`src/`): `TOTAL_METHODS=645`, `METHODS_GT_10=12` (acotados CC 11–18).
- Docker: usuario no root `uid=1654(app)` y smoke checks `/health/live` (`200`), `/health/ready` (`200`), `/health/unknown` (`404`), `POST /v1/patients/search` (`401`).
- Dictamen local: **`CLINICAL07_LOCAL_PASS`**.

## Extensión CLINICAL-INT-01

`ClinicalAccessService.EvaluatePrescriptionAccess` requiere la credencial de Prescription en `InternalGrpc__Consumers__Prescription__ServiceKeyFilePath`. Comprueba el actor ESPECIALISTA con Platform e Identity y la relación clínica vigente para el paciente, expediente y atención. Ante denegación omite los datos del paciente. Una decisión permitida devuelve nombre y código del paciente junto a los UUID evaluados. Prescription obtiene el nombre de la clínica de Platform y la atribución profesional de Identity.

El ámbito de carga documental exige `CanUploadStudies` efectivo. La lectura documental conserva el acceso de especialistas y auxiliares con vínculo vigente.
