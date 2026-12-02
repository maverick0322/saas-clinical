# CLINICAL-05/06 — Tratantes adicionales, historia clínica común, preparación, atenciones, notas SOAP e indicaciones

## 1. Propósito y alcance

`CLINICAL-05/06` implementa en `saas-clinical` las capacidades de atención clínica integral multitenant sobre la base de `CLINICAL-02`, `CLINICAL-03` y `CLINICAL-04`, manteniendo un único incremento cohesionado sobre la rama `feature/clinical-05-06-clinical-care`:

- **Tratantes adicionales** (`TreatingSpecialistAssignment`): alta idempotente/concurrente, consulta y finalización trazable sin desplazar al tratante principal.
- **Historia clínica común** (`ClinicalHistory`, `Allergy`, `MedicalHistoryEntry`, `ClinicalHistoryBloodTypeChange`): exposición HTTP versionada, origen clínico explícito (`PatientOrRepresentativeDeclared` vs `ProfessionalRecorded`), correcciones trazables con preservación histórica y proyección restringida para `AUXILIAR`.
- **Preparación preliminar del paciente y signos vitales** (`PatientPreparation`, `PreparationMeasurements`, `PatientPreparationAddendum`): registro, edición en estado `InPreparation`, finalización, adendas sobre preparaciones finalizadas e historial clínico con cálculo de IMC (`Bmi`).
- **Atenciones clínicas** (`ClinicalEncounter`): inicio, consulta por expediente y por ID, actualización parcial y finalización independiente del cierre de notas SOAP, rechazando `AppointmentId` no nulo hasta `CLINICAL-07`.
- **Notas SOAP** (`ClinicalNote`, `ClinicalNoteAddendum`): borradores privados exclusivos del autor (`Draft`), listado de borradores abiertos propios (`/v1/clinical-notes/open`), cierre inmutable (`Closed`) y adendas trazables posteriores al cierre.
- **Indicaciones profesionales** (`ClinicalIndication`): creación y consulta asociadas a una atención clínica, restringidas a especialistas con acceso vigente.

## 2. Decisiones ratificadas (D01–D06)

- **D01 — Alcance de acceso clínico:** El acceso a recursos clínicos de un expediente aplica si el actor es el **tratante principal activo** o un **tratante adicional activo** (o un `AUXILIAR` vinculado a cualquiera de ellos, o `ADMIN_CLINICA` cuando la operación administrativa/lectura de metadatos aplica). Se conserva intacta la excepción de `CLINICAL-04` para la asignación inicial del tratante principal por parte de `AUXILIAR`.
- **D02 — Proyección de historia clínica para `AUXILIAR`:** `AUXILIAR` recibe la proyección `AUXILIAR_DECLARED_ONLY`, excluyendo alergias y antecedentes `ProfessionalRecorded` mediante filtro SQL (`!IsProfessionalSource`) previo al descifrado, conservando consulta y corrección justificada sobre grupo sanguíneo (`BloodType`, `BloodTypeSource` y `BloodTypeChanges`, sin poder atribuir `ProfessionalRecorded` a capturas propias) y estado general de alergias (`AllergyStatus`).
- **D03 — Inmutabilidad y correcciones trazables:** Ninguna alergia, antecedente, grupo sanguíneo, preparación revisada (`REVISADA`) o nota SOAP cerrada (`CERRADA`) se sobrescribe destructivamente; las correcciones crean nuevos registros enlazados (`SupersededById` / `IsCurrent` / `ClinicalHistoryBloodTypeChange`) o adendas inmutables.
- **D04 — Privacidad de borradores SOAP:** Una `ClinicalNote` en estado `Draft` es visible, editable y cerrable exclusivamente por su autor (`AuthorSpecialistId`). Otros especialistas del mismo expediente y `ADMIN_CLINICA` no ven ni consultan borradores ajenos.
- **D05 — Desacoplamiento `ClinicalEncounter` vs `ClinicalNote` y `AppointmentId`:** Finalizar una atención clínica permite cero notas, notas `Draft` o notas `Closed` sin cerrar automáticamente borradores. `AppointmentId` se rechaza explícitamente en `CLINICAL-05/06` hasta la integración con `Agenda` en `CLINICAL-07`.
- **D06 — Indicaciones clínicas:** Las indicaciones profesionales son registradas y consultadas exclusivamente por `ESPECIALISTA` con acceso al expediente; `AUXILIAR` y `ADMIN_CLINICA` no tienen acceso de lectura ni escritura.

## 3. Modelo de dominio (`Clinical.Domain`)

- `TreatingSpecialistAssignment` (`src/Clinical.Domain/ClinicalRecords/TreatingSpecialistAssignment.cs`): asignación adicional por `ClinicalRecordId`, `SpecialistId`, `AssignedAtUtc`, `AssignedBy`, `AssignmentReason`, `EndedAtUtc`, `EndedBy`, `EndReason`, `ConcurrencyStamp`.
- `ClinicalHistory`, `Allergy`, `MedicalHistoryEntry`, `ClinicalHistoryBloodTypeChange` (`src/Clinical.Domain/ClinicalHistory/`): incorporan `BloodTypeSource?`, `IsCurrent`, `CorrectsEntryId`, `SupersededById`, `SupersededAtUtc`, `SupersededBy`, `CorrectionReason` e historial tipado de cambios de grupo sanguíneo.
- `PatientPreparation` (`src/Clinical.Domain/Preparations/PatientPreparation.cs`): `PreparationStatus` (`PendingReview` / `PENDIENTE_REVISION`, `Reviewed` / `REVISADA`), `PreparationMeasurements` con 9 mediciones opcionales coherentes y `Bmi` calculado (`WeightKg` / `HeightCm`), además de `PatientPreparationAddendum`.
- `ClinicalEncounter` (`src/Clinical.Domain/Encounters/ClinicalEncounter.cs`): estado (`InProgress` / `EN_CURSO`, `Completed` / `FINALIZADA`), `SpecialistAccountId`, `AppointmentId?`, `Reason`, `StartedAtUtc`, `EndedAtUtc`, `ConcurrencyStamp`.
- `ClinicalNote` (`src/Clinical.Domain/Notes/ClinicalNote.cs`): estado (`Draft` / `BORRADOR`, `Closed` / `CERRADA`), secciones SOAP flexibles (`Subjective`, `Objective`, `Assessment`, `Plan`) exigiendo al menos una sección no vacía al cerrar, `AuthorAccountId`, `ClosedAtUtc` y colección `ClinicalNoteAddendum`.
- `ClinicalIndication` (`src/Clinical.Domain/Indications/ClinicalIndication.cs`): `ClinicalEncounterId`, `ClinicalRecordId`, `SpecialistId`, `Category`, `Title`, `Instructions`, `RecordedAtUtc`.

## 4. Autorización efectiva y aislamiento multitenant

- `ClinicalAuthorizationPolicy` (`src/Clinical.Application/Authorization/ClinicalAuthorizationPolicy.cs`) y `ClinicalAuthorizationModels.cs` unifican `HasResourceAccess(context, IReadOnlySet<Guid> activeClinicalSpecialistIds)` y `ByActiveClinicalSpecialists`.
- `ClinicalAccessScopeQueries` (`src/Clinical.Infrastructure/Persistence/ClinicalAccessScopeQueries.cs`) evalúa pertenencia combinando tratante principal activo (`primary_specialist_assignments`) y tratantes adicionales activos (`treating_specialist_assignments`), además de `ClinicalRecordHeaderLookup.ActiveTreatingSpecialistIds` / `ActiveClinicalSpecialistIds`.
- Las rutas de historia clínica, preparaciones, atenciones, notas SOAP e indicaciones aplican aislamiento estricto por tenant (desde JWT + verificación `Platform` + `Identity`) y devuelven `404` cuando un recurso no existe o pertenece a otro tenant/alcance, evitando oráculos de existencia.

## 5. Contratos HTTP versionados (`Clinical.Api`)

- **Tratantes adicionales (`TreatingSpecialistEndpoints` — 3 rutas):**
  - `GET /v1/clinical-records/{recordId}/treating-specialists`
  - `POST /v1/clinical-records/{recordId}/treating-specialists`
  - `POST /v1/clinical-records/{recordId}/treating-specialists/{assignmentId}/end`
- **Historia clínica común (`ClinicalHistoryEndpoints` — 7 rutas):**
  - `GET /v1/clinical-records/{recordId}/history`
  - `PUT /v1/clinical-records/{recordId}/history/blood-type`
  - `PUT /v1/clinical-records/{recordId}/history/no-known-allergies`
  - `POST /v1/clinical-records/{recordId}/history/allergies`
  - `POST /v1/clinical-records/{recordId}/history/medical-entries`
  - `POST /v1/clinical-records/{recordId}/history/allergies/{allergyId}/corrections`
  - `POST /v1/clinical-records/{recordId}/history/medical-entries/{entryId}/corrections`
- **Preparación del paciente (`PreparationEndpoints` — 6 rutas):**
  - `POST /v1/clinical-records/{recordId}/preparations`
  - `GET /v1/clinical-records/{recordId}/preparations`
  - `GET /v1/preparations/{preparationId}`
  - `PUT /v1/preparations/{preparationId}`
  - `POST /v1/preparations/{preparationId}/review`
  - `POST /v1/preparations/{preparationId}/addenda`
- **Atenciones clínicas (`EncounterEndpoints` — 4 rutas):**
  - `POST /v1/clinical-records/{recordId}/encounters`
  - `GET /v1/clinical-records/{recordId}/encounters`
  - `GET /v1/encounters/{encounterId}`
  - `POST /v1/encounters/{encounterId}/finalize`
- **Notas SOAP (`ClinicalNoteEndpoints` — 7 rutas):**
  - `POST /v1/encounters/{encounterId}/notes`
  - `GET /v1/encounters/{encounterId}/notes`
  - `GET /v1/clinical-notes/open`
  - `GET /v1/clinical-notes/{noteId}`
  - `PUT /v1/clinical-notes/{noteId}`
  - `POST /v1/clinical-notes/{noteId}/close`
  - `POST /v1/clinical-notes/{noteId}/addenda`
- **Indicaciones (`IndicationEndpoints` — 2 rutas):**
  - `POST /v1/encounters/{encounterId}/indications`
  - `GET /v1/encounters/{encounterId}/indications`

*(Total: 38 rutas clínicas protegidas = 9 heredadas de `CLINICAL-04` + 29 nuevas de `CLINICAL-05/06`, más `/health/live`, `/health/ready` y `/openapi/v1.json` condicional.)*

## 6. Persistencia, migración y esquema PostgreSQL 17

- Migración EF Core 10: `20261202055052_AddClinicalCareModel` (`src/Clinical.Infrastructure/Persistence/Migrations/`).
- Nuevas tablas registradas en `ClinicalDbContext` y `PostgreSqlClinicalTenantPreparer.ExpectedClinicalTables`:
  - `treating_specialist_assignments` (índice único parcial `ux_treating_assignments_active_record_specialist` donde `ended_at_utc IS NULL`)
  - `clinical_history_blood_type_changes` (con `previous_source_cipher` y `reason_cipher` nullable cifrados)
  - `patient_preparations` (con FK compuesta `fk_patient_preparations_encounters_same_record`, unicidad `ux_patient_preparations_encounter_id` y checks de coherencia `PENDIENTE_REVISION` / `REVISADA`)
  - `patient_preparation_addenda`
  - `clinical_encounters` (con check de coherencia `EN_CURSO` / `FINALIZADA` vs `ended_at_utc`)
  - `clinical_notes` (con check de coherencia `BORRADOR` / `CERRADA` vs `closed_at_utc`)
  - `clinical_note_addenda`
  - `clinical_indications`
- Alteraciones compatibles sobre tablas previas: columnas de corrección e historial en `allergies` y `medical_history_entries` (con FK compuesta autorreferencial sobre `(supersedes_id, clinical_record_id)`, unicidad de sucesor directo, no autorreferencia y coherencia de sustitución), y `blood_type_source` en `clinical_histories`.

## 7. Cifrado por campo (`AES-256-GCM`) e integridad

- `ClinicalEncryptedFields` (`src/Clinical.Infrastructure/Security/ClinicalEncryptedFields.cs`) define AAD determinista por `tenant_id`, entidad, campo y registro para todas las nuevas columnas sensibles: cambios de grupo sanguíneo (incluyendo `previous_source`), razones de corrección, mediciones/notas de preparación, motivo de atención, secciones SOAP (`Subjective`, `Objective`, `Assessment`, `Plan`), adendas e indicaciones.
- Las llaves continúan resolviéndose por tenant y versión (`ITenantKeyResolver`) sin secretos ni texto plano en base de datos ni en logs.

## 8. Concurrencia, transacciones e idempotencia

- Uso consistente de `ClinicalTransactionExecutor` con bloqueo pesimista/determinista por expediente (`LockClinicalRecordByIdAsync`) y verificación de `ConcurrencyStamp` (`Guid`).
- `GET /history` devuelve `ConcurrencyStamp = null` cuando no existe fila persistida; la primera escritura permite `null` para creación, y toda actualización posterior exige el token vigente (`409` si falta o es obsoleto).
- La revisión de preparaciones exige `ExpectedConcurrencyStamp` tanto en `StartEncounter` (`ExpectedPreparationConcurrencyStamp`) como en `POST /v1/preparations/{preparationId}/review`, emitiendo auditoría atómica `REVIEW_PREPARATION`.

## 9. Auditoría funcional y observabilidad

- Toda operación de negocio emite eventos en `clinical_audit_events` dentro de la misma transacción atómica (para éxitos) o tras revertir la transacción fallida ante rechazos relevantes de alcance, procedencia o autoría (`Denied`), sin PII, PHI ni secretos.

## 10. Exclusiones explícitas preservadas

- No se modificaron `.proto`, `GEMINI.md`, `AGENTS.md`, las 3 migraciones históricas anteriores ni repositorios hermanos (`saas-platform`, `saas-identity`, `saas-agenda`, `saas-billing`, `saas-documents`).
- No se implementó integración con `Agenda` (`AppointmentId` permanece rechazado hasta `CLINICAL-07`), ni prescripción electrónica (`CLINICAL-08`), ni documentos adjuntos.

## 11. Calidad técnica y complejidad ciclomática

- Compilación `Release` sobre `.NET 10.0.402`: `0 Warning(s)`, `0 Error(s)`.
- Análisis Roslyn AST de complejidad ciclomática sobre `src/`: `584` métodos analizados, `7` métodos con `CC > 10` (`AssignInitialPrimarySpecialistHandler.HandleAsync` CC=18, `ReassignPrimarySpecialistHandler.HandleAsync` CC=11, `GrpcIdentityDirectoryClient.GetSpecialistAsync` CC=11, `EfClinicalHistoryPersistence.Authorized.RecordBloodTypeAuthorizedAsync` CC=12, `EfClinicalNotePersistence.ListOpenDraftsAsync` CC=11, `EfPatientPersistence.SearchAsync` CC=12 y `FindCandidatesBySearchNameAsync` CC=11).

## 12. Pruebas automatizadas y cobertura

- `Clinical.UnitTests`: **53/53** pruebas aprobadas (`ClinicalCareDomainTests` + pruebas previas de dominio, autorización, cifrado y preparación).
- `Clinical.IntegrationTests` (PostgreSQL 17 TLS vía Testcontainers + Kestrel HTTP/2 TLS): **51/51** pruebas aprobadas, cubriendo tratantes adicionales (incluyendo `GET` y `POST .../end` HTTP), historia clínica (reclasificación de grupo sanguíneo para `AUXILIAR`, historial completo con `PreviousSource`, concurrencia desde `null`, antecedentes y `AllergyStatus` coherente), preparaciones (listado, detalle, edición, rechazo `409` por token obsoleto y rollback en `StartEncounter`, `POST /review`), atenciones/SOAP (anti-oráculo `404` en todas las mutaciones de borradores ajenos, pérdida de acceso en `/open`, cifrado `bytea` directo y restricciones PostgreSQL), evolución de esquema `CLINICAL-04 -> CLINICAL-05/06` y regresiones H-01 a H-10.
- Total acumulado: **104/104** pruebas aprobadas.

## 13. Validación de contenedor Docker e higiene

- Imagen `Dockerfile` compilada con usuario no root `uid=1654(app)`.
- Smoke tests HTTP verificados contra contenedor en ejecución: `/health/live` -> `200`, `/health/ready` -> `200`, `/health/unknown` -> `404`, `POST /v1/patients/search` -> `401` (con autenticación deshabilitada por defecto).
- `git diff --check` sin errores de espacios/formato y hashes SHA-256 de los 3 contratos `.proto` intactos.

## 14. Riesgos residuales y mitigaciones

- **Dependencia futura con `Agenda` (`CLINICAL-07`):** `AppointmentId` está presente en el contrato/modelo pero rechazado en validación hasta contar con verificación cruzada con `saas-agenda`.
- **Métodos con `CC > 10`:** Los 7 métodos por encima de 10 son acotados (`CC` entre 11 y 18) y cubiertos por pruebas unitarias y de integración; pueden descomponerse en futuros refactorings sin cambiar contratos.
- **Integración operativa externa:** No se ejecutaron pruebas contra instancias Kubernetes/CNPG del laboratorio ni contra `saas-platform`/`saas-identity` desplegados en vivo.

## 15. Referencias

- [`GEMINI.md`](../../GEMINI.md)
- [`AGENTS.md`](../../AGENTS.md)
- [`ADR-0001-clinical-architecture.md`](../adr/ADR-0001-clinical-architecture.md)
- [`CLINICAL-04-PATIENTS-RECORDS-AUTHORIZATION.md`](CLINICAL-04-PATIENTS-RECORDS-AUTHORIZATION.md)

## 16. Dictamen técnico local

Implementación y correcciones locales verificadas con compilación `Release` limpia (`0 Warning(s)`, `0 Error(s)`), **104/104** pruebas aprobadas (`53/53` unitarias y `51/51` de integración sobre PostgreSQL 17 TLS), migración `20261202055052_AddClinicalCareModel` validada desde cero y en evolución desde `CLINICAL-04`, imagen Docker no root operativa y repositorios hermanos intactos: **`CLINICAL0506_FIX_LOCAL_PASS`**.
