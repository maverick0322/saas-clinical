# SaaS Vital — CLINICAL-02
## Especificación técnica consolidada: dominio inicial, persistencia multitenant y cifrado

**Versión:** 1.0 — candidata a validación del alcance técnico  
**Fecha:** 2026-11-28  
**Repositorio:** `maverick0322/saas-clinical`  
**Estado de partida:** CLINICAL-00 aprobado con puntualizaciones; CLINICAL-01A/01B cerrados; INFRA-CLINICAL-01 INTEGRATION_PASS (según handoff; cierre documental de infraestructura independiente).  
**Finalidad:** constituir la especificación de implementación y aceptación de un único incremento para Gemini. No constituye por sí sola autorización de cambios remotos, merge, despliegue o activación de tenants.

## 1. Fuentes, vigencia y decisiones

La base funcional es el **Catálogo consolidado de casos de uso v0.4.2** (17-11-2026) y las **Descripciones resumidas de casos de uso para diseño de interfaces v0.1.1** (17-11-2026), en su versión más reciente disponible. Ambos son candidatos a ratificación conjunta; no se eleva su estado por utilizarse como referencia. Se aplican además las puntualizaciones de CLINICAL-00 y las decisiones explícitas del usuario en el chat de Clinical, posteriores a esos documentos. Las propuestas de esta especificación sobre tipos, límites, almacenamiento y contratos internos de código son decisiones técnicas recomendadas, sujetas a revisión; no son nuevos RF/RNF/CU.

Referencias verificadas:

- [GEMINI.md de Clinical](https://github.com/maverick0322/saas-clinical/blob/develop/GEMINI.md), blob `b03d44a5a2be7bff1803f9d2a67bf04274b2cda4`: reglas persistentes, arquitectura, seguridad, ingeniería y límites.
- [PLAT-05B — bases privadas por servicio](https://github.com/maverick0322/saas-platform/blob/develop/docs/PLAT-05B-SERVICE-DATABASES.md), blob `f7cc5638a6051011f6c1fa598d1466adb8a9e8d8`: topología, distribución de conexiones, TLS, estado conservado.
- [PLAT-02B — diseño del trabajador](https://github.com/maverick0322/saas-platform/blob/develop/docs/PLAT-02B-PROVISIONING-WORKER-DESIGN.md), blob `756e7f88984e017c354168d8f354ab017c889d7f`: preparación y activación, contrato candidato.
- [Tenant.cs de Platform](https://github.com/maverick0322/saas-platform/blob/develop/src/Saas.Platform.Api/Domain/Tenant.cs): identidad organizacional y catálogo global.
- [Clinical PR #1](https://github.com/maverick0322/saas-clinical/pull/1), [PR #2](https://github.com/maverick0322/saas-clinical/pull/2), [PR #3](https://github.com/maverick0322/saas-clinical/pull/3): base técnica y promoción. Referencia de trabajo de develop al cierre de CLINICAL-01: `b9bcc4521c6931071715cc596e6aa416356a142a`; verificar el estado real antes de trabajar.

### 1.1 Decisiones explícitas y propuestas

| Tema | Situación |
|---|---|
| Paciente y expediente distintos, alta conjunta, expediente único, responsable opcional | Decisión previa de CLINICAL-00 y base funcional CU-01/02 |
| Modelo administrativo ampliado, incluidos CURP, domicilio, sexo, género, estado civil, ocupación, fotografía y contacto de emergencia | Aceptado por el usuario; fotografía se integra con Document posteriormente |
| Nombre dividido; código administrativo por clínica; UUID técnico no visible ordinariamente; teléfono y correo opcionales | Dirección aceptada; detalles técnicos de esta especificación propuestos |
| Coincidencia nombre + nacimiento advierte y no prohíbe registrar otra persona | Aceptado por el usuario; no imponer identidad global |
| Grupo sanguíneo desconocido o editable, sin flujo de confirmación obligatorio; categorías comunes de antecedentes | Aceptado por el usuario |
| AUXILIAR engloba secretaría, enfermería y asistentes; facultades clínicas parciales ampliadas; AdminClinica sin acceso clínico por su rol; SuperAdmin sin acceso individual | Aceptado como dirección por el usuario. Alcance exacto de permisos y modificaciones de CU pendientes de conciliación conjunta |
| Auxiliar consulta estudios y no los carga | Última indicación del usuario, interpretada así en el intercambio y confirmada como dirección; **difiere de CU-04 vigente**, que permite carga autorizada. No modificar el catálogo ni implementar el permiso en este incremento |
| Document posee los archivos; Clinical la asociación clínica, sujeto al contrato | Dirección aceptada; contrato de fotografía/estudio pendiente |
| Platform posee TenantId, nombre, slug y estado; Clinical su contenido clínico | Coherente con implementación real y límites vigentes |
| gRPC para preparación Platform–Clinical | Transporte aceptado por el usuario; contrato, autenticación, errores y evidencia pendientes |
| Cifrado de nacimiento, contacto, datos administrativos sensibles y contenido clínico; nombres y código consultables; claves aleatorias independientes por tenant y servicio (alternativa B) | Aceptado. Sin clave maestra HKDF. AES-256-GCM, formato, resolución y tests se concretan aquí |
| EF Core 10 + proveedor Npgsql compatible + PostgreSQL 17 | Dirección tecnológica aceptada |
| TenantMetadata, límites de campos, normalización, esquema y estrategia de persistencia cifrada | Propuestas técnicas de este documento |

## 2. Objetivo, trazabilidad y límites del incremento

Entregar una primera persistencia clínica real: alta interna atómica de paciente y expediente, modelo administrativo ampliado, fundamentos persistentes de historia clínica general, cifrado autenticado con claves independientes, resolución multitenant, migración inicial y pruebas PostgreSQL reales. El desarrollo debe preservar la arquitectura y el CI/CD existente.

| Fuente | Capacidad incluida | Capacidad diferida |
|---|---|---|
| CU-01 | Modelo, validación, alta conjunta, generación de código, actualización administrativa interna y búsqueda/advertencia de coincidencias a nivel de aplicación/persistencia | Interfaz y endpoints HTTP autorizados, política definitiva de deduplicación por CURP |
| CU-02 | Expediente único, sin responsable ficticio, FK y transacción | Asignación inicial, tratantes y reasignación; no se declara CU-02 completo |
| CU-05 | Modelo y persistencia de grupo sanguíneo, alergias, antecedentes y medicación habitual, con procedencia y autoría | Flujos completos de revisión profesional, edición de registros ya revisados y adendas PC-04 |
| CU-10 | Aislamiento físico/lógico, fail-closed en resolución y criptografía, sin acceso cruzado | Autenticación JWT, estado operativo, permisos por objeto, gRPC de decisión y revocación |
| CU-19 | Conservar extensibilidad para preparación anclada al expediente y procedencia | Captura de preparación, mediciones, asociación a atención y revisión efectiva |
| CU-04, CU-03, CU-06, CU-07, CU-08, CU-18, CU-24 candidato | Preservar límites y referencias futuras | Implementaciones de archivos, consultas, notas, indicaciones, recetas, historial compuesto, citas, reasignaciones |
| CU-11 / PLAT-05B | Compatibilidad de formato de conexiones y propiedad de migraciones | Integración gRPC y activación real en CLINICAL-03 / PLAT-05C y 05D |

**No hay endpoints clínicos públicos ni RPC de preparación en CLINICAL-02.** Las operaciones internas se prueban con contextos explícitos creados por el harness de pruebas. No son una autorización de usuario ni una fachada pública de prueba. No se incorporan banderas de bypass, usuarios ficticios permanentes, roles por defecto ni encabezados confiados del cliente. Los tests sintéticos se mantienen en proyectos de pruebas y no se empaquetan en runtime.

## 3. Arquitectura interna y dependencias

```mermaid
flowchart TB
    API[Clinical.Api - composición y transporte técnico]
    APP[Clinical.Application - operaciones por funcionalidad]
    DOM[Clinical.Domain - reglas puras]
    INF[Clinical.Infrastructure - EF Core, Npgsql, cifrado, resolver]
    API --> APP
    API --> INF
    APP --> DOM
    INF --> APP
    INF --> DOM
```

- Domain: entidades, objetos de valor cuando expresan reglas, enumeraciones y validaciones independientes de EF, SQL, archivos, criptografía y HTTP. No anotar las entidades con atributos del ORM.
- Application: operaciones agrupadas por funcionalidad (p. ej. Patients y ClinicalHistory); coordinación de reglas, transacciones, entradas y resultados. Contexto de tenant/actor explícito desde un límite confiable; no decide autorización real aún. Interfaces específicas solo para capacidades necesarias; no exponer `DbContext`, `IQueryable`, `NpgsqlConnection` ni claves a Application.
- Infrastructure: `ClinicalDbContext`, configuraciones Fluent API, migraciones, adaptadores de persistencia, resolución y protección criptográfica. EF Core es el ORM único. Se permite SQL puntual cuando PostgreSQL lo exija (p. ej. secuencia); parametrizado, no sustituir el ORM con SQL manual generalizado.
- Api: composición de dependencias y health checks técnicos existentes. No ejecutar migraciones al arrancar ni añadir rutas de negocio. Una API Healthy no acredita tenants preparados.
- Pruebas: conservar las 11 existentes, ampliar `Clinical.IntegrationTests` y crear `Clinical.UnitTests` con comportamiento real. Mantener pruebas arquitectónicas y ajustar solo donde lo requiera una evolución justificada, no relajarlas.

Evitar MediatR, CQRS distribuido, repositorio genérico, Unit of Work adicional sobre EF, eventos, Redis, RabbitMQ, Saga, Outbox, Vault, motores genéricos de políticas, framework criptográfico propio y agregados gigantescos. Usar .NET 10, nullable, gestión centralizada de paquetes, SDK/configuración existentes y versiones estables compatibles verificadas antes de incorporarlas. Fijar las versiones exactas en `Directory.Packages.props`; si se requiere `dotnet-ef`, usar herramienta local versionada y compatible. No introducir un SDK o paquete mayor por conveniencia.

## 4. Modelo conceptual y relacional inicial

```mermaid
erDiagram
    PATIENT ||--|| CLINICAL_RECORD : tiene
    CLINICAL_RECORD ||--o| CLINICAL_HISTORY : posee
    CLINICAL_HISTORY ||--o{ ALLERGY : contiene
    CLINICAL_HISTORY ||--o{ MEDICAL_HISTORY_ENTRY : contiene
    PATIENT {
      uuid id PK
      text patient_code UK
      text given_names
      text first_surname
      text second_surname
    }
    CLINICAL_RECORD {
      uuid id PK
      uuid patient_id FK,UK
    }
    CLINICAL_HISTORY {
      uuid clinical_record_id PK,FK
    }
    ALLERGY {
      uuid id PK
      uuid clinical_record_id FK
    }
    MEDICAL_HISTORY_ENTRY {
      uuid id PK
      uuid clinical_record_id FK
    }
    TENANT_METADATA {
      smallint singleton_id PK
      uuid tenant_id
      timestamptz initialized_at
    }
```

Las cardinalidades representan el esquema propuesto; las columnas protegidas y de trazabilidad se detallan en las tablas siguientes. `ClinicalHistory` puede no existir hasta la primera captura clínica. El alta ordinaria no requiere llenarla. Se distingue paciente administrativo de expediente; todos los datos pertenecen exclusivamente a la base del tenant. `TenantMetadata` es técnico, no un catálogo duplicado. No hay FK a Identity/Platform/otros servicios. No se implementa `SpecialistAssignment` en este incremento; posteriormente será fuente de verdad de asignaciones, con índice único parcial de principal vigente y control de concurrencia.

### 4.1 Convenciones generales

- Nombres C# en PascalCase, tablas y columnas PostgreSQL en snake_case. UUID (`Guid`, `uuid`) no vacío, generado por servidor (UUID v7 recomendado conforme a Platform; no depende de ello la autorización). Identificadores asignados antes de cifrar para construir AAD. Código visible separado del UUID.
- `DateOnly` en dominio para nacimiento; se persiste cifrado, **no** como `date` en claro. Instantes operativos `DateTimeOffset` normalizados a UTC → `timestamptz` (offset cero); GMT-6 fijo para interpretación funcional y comparación del día de nacimiento; no guardar edad ni usar la zona horaria del host. Usar `TimeProvider` o equivalente nativo donde se necesite reloj controlable.
- Opcional equivale a `null`, no a valor ficticio ni texto vacío. Recortar espacios exteriores; preservar contenido legítimo, tildes, nombres compuestos y signos válidos. Rechazar caracteres de control y entradas desproporcionadas. Límites siguientes son decisiones técnicas propuestas para el MVP, no reglas provenientes literalmente de los CU. Validarlos antes de cifrar; PostgreSQL no puede comprobar la semántica interna del ciphertext.
- Campos sensibles `bytea` con sobre criptográfico, no texto claro ni copia auxiliar en claro. Para datos agrupados se permite un único ciphertext de JSON UTF-8 con esquema explícito; JSON se serializa antes de cifrar. El ORM conserva mapeos privados, no entidades de transporte.

### 4.2 Patient (`patients`)

| Propiedad de dominio | Tipo .NET | Obligatorio | Persistencia PostgreSQL / protección | Validación o regla |
|---|---|---|---|---|
| Id | Guid | Sí | `id uuid PK` | Generado internamente; no editable |
| PatientCode | string | Sí | `patient_code varchar(24) UNIQUE NOT NULL` | `PAC-` + decimal de al menos 6 dígitos, secuencia por base; no editable |
| GivenNames | string | Sí | `given_names varchar(120) NOT NULL` | 1–120 caracteres; nombres compuestos |
| FirstSurname | string? | No | `first_surname varchar(100)` | 1–100 si informado |
| SecondSurname | string? | No | `second_surname varchar(100)` | 1–100 si informado |
| FullName | string (derivado) | Derivado | No columna de presentación independiente | Concatenar partes existentes, sin separadores extra |
| SearchName | interno de persistencia | Sí | `search_name text NOT NULL` | Derivado normalizado de las tres partes; no editable por usuario |
| BirthDate | DateOnly | Sí | `birth_date_cipher bytea NOT NULL` | Fecha válida, no futura respecto a GMT-6; no imponer edad máxima arbitraria |
| Curp | string? | No | `curp_cipher bytea` | Mayúsculas; formato estructural de 18 caracteres alfanuméricos; sin consulta RENAPO ni afirmar validez oficial; no UNIQUE |
| Sex | Sex? | No | `sex_cipher bytea` | Sexo registrado/declarado, catálogo propuesto Male/Female/Intersex/Unspecified; sin inferencia automática a partir de CURP o género |
| Gender | string? | No | `gender_cipher bytea` | Hasta 80 caracteres, declarado; distinto de Sex |
| MaritalStatus | MaritalStatus? | No | `marital_status_cipher bytea` | Catálogo propuesto Single/Married/Cohabiting/Separated/Divorced/Widowed/Other/Unspecified |
| Occupation | string? | No | `occupation_cipher bytea` | Hasta 150 caracteres |
| Phone | string? | No | `phone_cipher bytea` | Hasta 32 caracteres; permitir prefijo internacional, espacios y separadores telefónicos razonables; no exigir número mexicano |
| Email | string? | No | `email_cipher bytea` | Hasta 254 caracteres, validar dirección simple sin nombre de presentación; no verificar entrega |
| Address | Address? | No | `address_cipher bytea` | Objeto opcional, ver §4.3 |
| EmergencyContact | EmergencyContact? | No | `emergency_contact_cipher bytea` | Objeto opcional, ver §4.4 |
| CreatedAt | DateTimeOffset | Sí | `created_at_utc timestamptz NOT NULL` | UTC; autoría inicial inmutable |
| CreatedBy | Guid | Sí | `created_by uuid NOT NULL` | Cuenta de Identity; sin FK cruzada |
| UpdatedAt | DateTimeOffset? | No | `updated_at_utc timestamptz` | UTC, no anterior a creación |
| UpdatedBy | Guid? | No | `updated_by uuid` | Aparece junto con UpdatedAt |
| ConcurrencyStamp | Guid (técnico) | Sí | `concurrency_stamp uuid NOT NULL` | Token de concurrencia EF; actualizar en cada modificación efectiva |

Fotografía: requisito funcional reconocido. El binario pertenece a Document; no crear tabla de imágenes, URL pública, bytea de fotografía ni FK a Document. Diferir `PhotoDocumentId` hasta ratificar contrato y tipo de referencia; registrar el pendiente explícitamente, sin simular integración.

### 4.3 Address (objeto de valor, opcional)

| Campo | Tipo | Longitud máxima | Obligatorio dentro del objeto |
|---|---|---:|---|
| Street | string? | 150 | No |
| ExteriorNumber | string? | 30 | No |
| InteriorNumber | string? | 30 | No |
| Neighborhood | string? | 100 | No |
| Municipality | string? | 100 | No |
| State | string? | 100 | No |
| PostalCode | string? | 20 | No |
| Country | string? | 100 | No |

Agrupar y cifrar como una unidad; si todos son nulos, representar ausencia. No introducir catálogos geográficos ni validar domicilio contra servicio externo. No exigir domicilio completo. PostalCode es texto para conservar ceros iniciales.

### 4.4 EmergencyContact (objeto de valor, opcional)

| Campo | Tipo | Longitud máxima | Regla |
|---|---|---:|---|
| Name | string? | 200 | Si se informa cualquier dato, exigir nombre (propuesta de consistencia); no obligar a registrar contacto |
| Relationship | string? | 80 | Opcional |
| Phone | string? | 32 | Misma validación de teléfono |

Un solo contacto inicial, cifrado como unidad. No introducir cuenta del contacto, tutores legales ni múltiples contactos. No exigir que el contacto tenga identificador de paciente.

### 4.5 ClinicalRecord (`clinical_records`)

| Campo | Tipo .NET | PostgreSQL | Regla |
|---|---|---|---|
| Id | Guid | `id uuid PK` | Generado internamente |
| PatientId | Guid | `patient_id uuid NOT NULL UNIQUE FK` | FK a patients.id, ON DELETE RESTRICT/NO ACTION |
| CreatedAt | DateTimeOffset | `created_at_utc timestamptz NOT NULL` | UTC |
| CreatedBy | Guid | `created_by uuid NOT NULL` | Cuenta de Identity, sin FK externa |

No guardar nombre del paciente ni duplicar TenantId en cada tabla como sustituto del aislamiento por base. No crear columna de estado de asignación ni `PrimarySpecialistId` que luego duplique la fuente de verdad. Estado pendiente de responsable en este incremento. No crear un endpoint independiente para inicializar expediente.

### 4.6 ClinicalHistory (`clinical_histories`)

Una historia general común por expediente; puede estar ausente hasta que se registre información. No es el historial cronológico de encuentros. Su PK compartida es `clinical_record_id` (Guid, uuid, FK UNIQUE a ClinicalRecord). No se carga junto al paciente por defecto.

| Campo | Tipo .NET | PostgreSQL | Regla |
|---|---|---|---|
| ClinicalRecordId | Guid | `clinical_record_id uuid PK FK` | Expediente del mismo tenant |
| BloodType | BloodType? | `blood_type_cipher bytea` | Enum A+/A−/B+/B−/AB+/AB−/O+/O−; null = desconocido; editable sin confirmación obligatoria |
| BloodTypeRecordedAt | DateTimeOffset? | `blood_type_recorded_at_utc timestamptz` | Último registro/corrección; UTC |
| BloodTypeRecordedBy | Guid? | `blood_type_recorded_by uuid` | Última autoría; nunca ficticia |
| NoKnownAllergies | bool? | `no_known_allergies_cipher bytea` | Declaración explícita de ausencia conocida cuando true; null = no hay declaración; no persistir false. Véase reglas |
| NoKnownAllergiesRecordedAt | DateTimeOffset? | `no_known_allergies_recorded_at_utc timestamptz` | Trazabilidad de declaración |
| NoKnownAllergiesRecordedBy | Guid? | `no_known_allergies_recorded_by uuid` | Actor que registra declaración |
| CreatedAt / CreatedBy | DateTimeOffset / Guid | `created_at_utc`, `created_by` | No nulos |
| UpdatedAt / UpdatedBy | DateTimeOffset? / Guid? | `updated_at_utc`, `updated_by` | Par nullable, UTC |
| ConcurrencyStamp | Guid | `concurrency_stamp uuid NOT NULL` | Control optimista de concurrencia |

Reglas propuestas:

- Grupo sanguíneo puede registrarse, corregirse o volver a desconocido por una operación interna válida; conservar fecha y autor de la corrección. No añadir estados de verificación sanguínea, requerimiento de laboratorio ni aprobación. Este dato no certifica compatibilidad transfusional. En el futuro, los permisos concretos se harán cumplir al habilitar la operación; la especificación no abre acceso público.
- Alergias: si existen registros de alergia conocidos, mostrar «alergias registradas»; si no hay registros y existe declaración explícita true, «sin alergias conocidas»; en otro caso «desconocido». No confundir lista vacía con ausencia de alergias. Una declaración de ausencia no puede coexistir como estado vigente con alergias registradas. Registrar una alergia invalida dicha declaración en la misma transacción. No implementar eliminación ni corrección libre de alergias existentes; PC-04 pendiente. No almacenar un enum duplicado que contradiga la lista.
- Para cambios que afecten declaración y alergias, modificar el token de concurrencia de la historia en la misma transacción. No cargar todos los antecedentes y mediciones para editar grupo sanguíneo. Las fechas/autorías son metadatos de trazabilidad; no registrar valores clínicos en logs. El historial completo de correcciones clínicas y política de adendas se conciliará en PC-04; no afirmar que UpdatedAt/By constituye auditoría completa.

### 4.7 Allergy (`allergies`)

| Campo | Tipo .NET | PostgreSQL | Regla |
|---|---|---|---|
| Id | Guid | `id uuid PK` | Generado antes de cifrar |
| ClinicalRecordId | Guid | `clinical_record_id uuid NOT NULL FK` | FK a clinical_histories.clinical_record_id, no cascada |
| Allergen | string | `allergen_cipher bytea NOT NULL` | 1–200 caracteres |
| Reaction | string? | `reaction_cipher bytea` | Hasta 1000 caracteres |
| Severity | AllergySeverity? | `severity_cipher bytea` | Leve, moderada, grave, desconocida (null); no inferir a partir de síntomas ni obligar a auxiliar a clasificar |
| Source | ClinicalInformationSource | `source_cipher bytea NOT NULL` | Declarada por paciente/representante o registrada profesionalmente; la fuente no equivale a revisión |
| RecordedAt | DateTimeOffset | `recorded_at_utc timestamptz NOT NULL` | UTC |
| RecordedBy | Guid | `recorded_by uuid NOT NULL` | Actor que captura; autoría inmutable |

No crear catálogo farmacológico o de alérgenos, motor de inferencia ni estados de confirmación nuevos. En CLINICAL-02 permitir creación y recuperación interna para validar persistencia. No implementar cambio de una declaración a valoración profesional ni edición de registros revisados; CU-05/CU-19 y PC-04 delimitan esos flujos posteriores.

### 4.8 MedicalHistoryEntry (`medical_history_entries`)

| Campo | Tipo .NET | PostgreSQL | Regla |
|---|---|---|---|
| Id | Guid | `id uuid PK` | Identificador propio |
| ClinicalRecordId | Guid | `clinical_record_id uuid NOT NULL FK` | FK a historia general del expediente |
| Category | MedicalHistoryCategory | `category_cipher bytea NOT NULL` | PersonalPathological, PersonalNonPathological, Surgical, Family, UsualMedication |
| Description | string | `description_cipher bytea NOT NULL` | 1–4000 caracteres, texto clínico común |
| Source | ClinicalInformationSource | `source_cipher bytea NOT NULL` | Procedencia declarada o profesional, sin inferir atribución |
| RecordedAt | DateTimeOffset | `recorded_at_utc timestamptz NOT NULL` | UTC |
| RecordedBy | Guid | `recorded_by uuid NOT NULL` | Cuenta que registra |

Medicación habitual es información referida/registrada, no una receta ni indicación formal. Se permite registrar múltiples entradas por categoría. No crear tablas específicas por especialidad ni modelo de diagnóstico formal; las condiciones conocidas forman parte de antecedentes y no sustituyen diagnósticos profesionales. En este incremento las entradas clínicas se crean/leen internamente, sin modificación destructiva. PC-04 queda pendiente. La procedencia no sustituye al estado de revisión de la futura Preparation.

## 5. Restricciones PostgreSQL y comportamiento de EF Core

1. PK y FK locales de acuerdo con §4; GUID no vacío validado en dominio y, para identificadores esenciales, CHECK frente a UUID cero. `clinical_records.patient_id` único; la transacción de aplicación garantiza existencia de expediente al terminar un alta ordinaria. La FK por sí sola no garantiza que todo paciente tenga expediente: no habilitar escrituras independientes ordinarias de pacientes.
2. Secuencia `patient_code_seq` de tipo bigint, INCREMENT 1, MINVALUE 1, NO CYCLE. Formatear `PAC-` + decimal con mínimo 6 posiciones (`D6`, cultura invariable). Permitir crecimiento por encima de 999999 y huecos tras rollback; `varchar(24)` admite máximo bigint con prefijo. CHECK de forma `^PAC-[0-9]{6,19}$` y UNIQUE; código inmutable en operaciones ordinarias. No MAX+1, no renumeración. Usar `nextval` en la base del tenant, con llamada SQL acotada/parametrizada si se requiere; comprobar concurrencia.
3. Índices para `patient_code` (UNIQUE), `search_name` (B-tree para igualdad de nombre completo), FK de alergias y antecedentes. La búsqueda parcial puede utilizar ILIKE/LIKE parametrizado con comodines escapados y límites. No prometer que B-tree acelera una búsqueda con comodín inicial; pg_trgm solo si se justifica con medición. No introducir índices de campos cifrados por ahora.
4. CHECK de no vacío en campos de nombre requeridos; opcionales válidos si no nulos; autoría de actualización par fecha/actor, fechas no anteriores a creación; restricciones de metadatos equivalentes en historias. Los checks no interpretan ciphertext. `NoKnownAllergies` y coherencia con filas se garantizan en operación transaccional con token de concurrencia de historia; no crear triggers de descifrado.
5. EF Fluent API: configurar tipos, nullability, índices, FK con delete restrict, valores generados y `IsConcurrencyToken` en tokens donde corresponda. Capturar `DbUpdateConcurrencyException` como conflicto interno controlado, sin sobrescribir silenciosamente ni reenviar datos sensibles. Sin borrado físico ordinario ni cascadas; suspensión o desactivación externa no borra información.
6. Migración inicial única, propiedad de Infrastructure, con snapshot; aplicar mediante EF Core Migrations a bases PostgreSQL previamente creadas, no `EnsureCreated` como sustituto. Probar aplicación, repetición sin cambios y detección de esquema incompatible. No scripts de migración en arranque ni comandos de administración de bases/roles en código del servicio. El propietario `clinical_owner` permite DDL en su propia base conforme a PLAT-05B, no privilegios globales. Separación de roles de ejecución y migración queda para diseño posterior; no proclamar mínimo privilegio DDL ya resuelto.
7. No almacenar datos clínicos reales en seeds, migraciones o repo. Migración vacía de datos de negocio, incluyendo sin pacientes/expedientes ficticios. Pruebas crean fixtures sintéticos exclusivamente durante la ejecución.

## 6. Operaciones internas verificables

Nombres de operaciones son sugeridos, no endpoints ni contratos interservicios. Utilizar el mínimo de abstracciones que permita mantener Application independiente.

### 6.1 Alta conjunta (`RegisterPatient`)

Entrada: contexto de tenant y cuenta explícitos y confiables para la prueba, datos administrativos válidos. No recibe PatientCode, Id, timestamps o autoría controlados por el cliente. Rechazar tenant/actor vacío. Los permisos y estado del tenant se comprobarán en la capa de autorización futura; no usar estos métodos como API accesible.

```mermaid
flowchart TD
    A[Contexto explícito de tenant y actor] --> B[Resolver conexión y clave; verificar identidad de base]
    B --> C[Validar datos administrativos]
    C --> D[Generar UUIDs y código de secuencia]
    D --> E[Crear Patient y ClinicalRecord]
    E --> F[Persistir mediante EF en una sola transacción local]
    F --> G{Éxito}
    G -->|Sí| H[Commit: paciente y expediente]
    G -->|No| I[Rollback: ninguno de los registros]
```

Se admite alta sin historia, sin responsable, sin domicilio, teléfono, correo, CURP ni contacto de emergencia. No realizar RPC ni transacción distribuida para persistir. Una llamada `SaveChanges` puede bastar cuando incluye ambas escrituras, garantizando atomicidad; usar transacción explícita solo si hay operaciones adicionales que lo requieren. El rollback no exige recuperar el valor de secuencia.

### 6.2 Búsqueda y posible duplicado

- Normalizar nombres de manera consistente: conservar originales; normalizar Unicode, recortar/colapsar espacios, comparación de mayúsculas/minúsculas invariable; se propone búsqueda sin distinción de acentos (también puede confluir ñ/n, solo para candidatos, nunca unicidad). `FullName` se deriva de las partes. `search_name` mantiene una representación coherente de los componentes, actualizada atómicamente al editar. Buscar también por apellido sin necesitar su orden completo; no interpolar SQL.
- Código exacto devuelve el registro del tenant correspondiente; búsqueda por nombre/apellido admite resultados acotados y orden determinista (nombre/código, o criterio documentado), límite propuesto 50 y paginación. PC-03 mínimo 4 caracteres o código exacto se conserva como regla propuesta para búsqueda excepcional, **no** se expone ni se extiende automáticamente a cualquier búsqueda administrativa. Probar proyección mínima `patientCode`, `fullName`, `birthYear` sin nacimiento completo ni contacto cuando corresponda; descifrar el nacimiento de los registros devueltos solo en la operación interna pertinente.
- Duplicados: comparar nombre completo normalizado y fecha de nacimiento exacta tras descifrar candidatos del mismo tenant. No usar fecha cifrada como filtro SQL de igualdad. No imponer UNIQUE en nombre, fecha o CURP. No deduplicar globalmente. No fusionar expedientes ni crear un bloqueo por coincidencia. Devolver advertencia en la comprobación interna previa al alta; la futura UI decidirá cómo informar y continuar conforme a autorización. Si se acota el conjunto y no es posible evaluarlo completamente, informar resultado inconcluso, no «sin duplicado». No garantizar prevención de altas concurrentes de la misma persona: es una advertencia, no idempotencia de solicitud.
- CURP opcional y cifrada; no crear índice ciego, copia en claro, validación oficial o política de coincidencia obligatoria en este incremento. Si se propone comparación exacta adicional, documentarla como pendiente y no ampliar la búsqueda fuera de su ámbito.

### 6.3 Actualización administrativa

Actualizar solo los campos de Patient habilitados, conservar identificador, código, autor y fecha de creación. Recalcular search_name y el token de concurrencia al editar. No modificar ClinicalRecord ni ClinicalHistory por consecuencia. No implementar borrado, fusión de pacientes ni reasignación. Pruebas de concurrencia y separación de datos.

### 6.4 Historia clínica general

Crear/recuperar historia para un expediente del tenant, registrar/corregir grupo sanguíneo, declarar ausencia de alergias conocidas, registrar alergias y antecedentes de acuerdo con §4.6–4.8. No permitir que una operación interna de captura simule una evaluación profesional. No introducir permisos o roles ficticios para probarla. No implementar modificación libre de registros clínicos revisados, diagnósticos, notas, preparación ni mediciones. Los permisos de lectura/escritura se habilitarán únicamente tras conciliación de CU-10 con Identity. En las pruebas se verifica integridad, procedencia y persistencia, no autorización de un auxiliar o especialista real.

## 7. Multitenancy y conexión segura

Topología confirmada: una instancia PostgreSQL dedicada por clínica y una base privada `clinical` dentro de ella, con propietario `clinical_owner`; aplicación Clinical compartida. Platform crea instancias, bases y roles y distribuye credenciales; Clinical consume su conexión y posee sus migraciones. Sin base global de Clinical.

```mermaid
flowchart LR
    C[Operación interna con tenant explícito] --> R[Resolver de conexión y clave]
    S[Secret de conexiones de Clinical] --> R
    K[Secret independiente de claves de Clinical] --> R
    R --> V[Verificación de identidad de la base]
    V --> DB[ClinicalDbContext acotado a la operación]
    DB --> P[PostgreSQL clinical de ese tenant]
```

### 7.1 Resolución

- Convención de conexión compatible con PLAT-05B: `{tenantId:D}.connection`. Configuración propuesta `TenantDatabases__SecretsDirectory`. El valor contiene la cadena de conexión entregada por Platform; no se genera a partir de entrada de usuario ni se recibe por gRPC.
- Resolver exclusivamente GUID válido no vacío y nombre canónico. Leer archivo exacto en directorio configurado y de solo lectura. Rechazar ausencia, archivo vacío/ilegible, formato inválido, parámetros inesperados de identidad de servicio o contexto ambiguo. En integración real exigir base `clinical`, rol `clinical_owner`, TLS (`SslMode=Require` como mínimo compatible; no aceptar Disable/Prefer para laboratorio real). No incluir contraseña/DSN en mensajes ni excepciones públicas. La configuración de pruebas puede permitir TLS local distinto solo en harness explícito de tests; **no** introducir un bypass desplegable. Se recomienda probar TLS real cuando sea viable; declarar qué se prueba y qué queda pendiente. Verificación de CA/hostname (`VerifyFull`) requiere configuración de certificados, pendiente de conciliación con Infra; Require no la acredita.
- Sin fallback, conexión global, tenant por defecto, búsqueda en directorios arbitrarios ni selección por nombre de paciente, slug, encabezado o nombre de archivo aportado por cliente. No cachear secretos indefinidamente ni añadir watchers/Redis. Releer al comenzar cada operación y mantener la misma selección durante su transacción. No compartir DbContext entre tenants ni usar pooling de DbContext que conserve estado sensible. El pooling de conexiones de Npgsql es diferente; no reutilizar conexión de una cadena para otra, evitar pools sin límite en futuras cargas. Acotar timeouts y propagar CancellationToken.
- Contexto confiable de tenant se construye en el futuro a partir del contrato de autenticación y estado de Platform. En CLINICAL-02 se invoca directamente en pruebas; no se acepta ningún valor directamente de una petición web.

### 7.2 Identidad física de la base (`tenant_metadata`)

Propuesta técnica para detectar conexiones intercambiadas incluso antes de consultar nombres no cifrados:

| Columna | Tipo | Restricción |
|---|---|---|
| singleton_id | smallint | PK y CHECK = 1 |
| tenant_id | uuid | NOT NULL, no vacío, inmutable |
| initialized_at_utc | timestamptz | NOT NULL |

La migración crea la tabla; no fija un tenant ni inserta un UUID constante. El harness de integración de CLINICAL-02 inicializa el marcador con el tenant de cada instancia de prueba, fuera de las operaciones ordinarias, después de migrar. Se verifica el marcador en la misma conexión física/lógica que se utilizará para la operación; si falta, no coincide o hay anomalía, denegar incluso lecturas de campos sin cifrar y no modificar el marcador. Nunca inicializar automáticamente una base en el primer acceso ordinario.

**Límite de primera vinculación:** una base todavía vacía y sin marcador no demuestra por sí misma que pertenezca al tenant solicitado. CLINICAL-03 debe conciliar una evidencia de infraestructura confiable de Platform (identidad de recurso/base/operación) y controles de concurrencia de preparación antes de permitir vincularla. No afirmar que el marcador prueba por sí solo la primera asignación. No enviar credenciales por el contrato. CLINICAL-02 no ejecuta ese bootstrap en el laboratorio conservado ni expone una API de migración/SQL.

## 8. Cifrado de campos: diseño técnico

### 8.1 Claves y ciclo de vida

- Alternativa B seleccionada: clave de 32 bytes CSPRNG independiente por par (tenant, servicio Clinical). No derivación a partir de master key, contraseña de PostgreSQL ni tenantId. No reutilizar clave de Identity/Document. No introducir servicio criptográfico separado.
- Contrato consumidor **propuesto** para pruebas locales: `TenantEncryption__KeysDirectory`; archivo `{tenantId:D}.v1.key`, contenido Base64 canónico que decodifica exactamente 32 bytes. Versión 1 es única versión de escritura para este incremento. El sobre almacena `keyVersion`; leer exactamente la versión indicada; si es desconocida, no intentar otras claves. No seleccionar versión por orden lexicográfico ni regenerar al faltar una clave. La distribución automática, formato definitivo y selección/rotación de versiones futuras se concilian con Platform/Infra antes de CLINICAL-03.
- El código de producción consume claves, no las genera ni escribe archivos/secrets, no necesita acceso a API Kubernetes. Generación independiente por tenant solo en fixtures temporales de pruebas mediante `RandomNumberGenerator.GetBytes(32)` o equivalente. No usar claves fijas de demostración en código de runtime. Los tests no dejan secretos en repositorio, artefactos, argumentos visibles o logs. Validar longitud y formato y fallar cerrado. Mantener claves únicamente el tiempo necesario en memoria; borrar buffers propios cuando sea practicable, sin prometer borrado total de memoria administrada.
- En integración futura: montaje separado de solo lectura sin subPath, permisos mínimos, cifrado de Secrets en reposo, respaldos seguros separados de los de PostgreSQL y prueba de recuperación. No presentar Base64 como cifrado. Confirmar aprovisionamiento idempotente (reintento conserva clave), acceso al respaldo y procedimiento de recuperación; nunca escribir claves en Git/GHCR, logs o tablas clínicas. Pérdida sin respaldo = pérdida potencial de datos. Pod compartido comprometido o administrador de secretos con acceso a todas las claves puede afectar todos los tenants: las claves independientes no aíslan por sí solas el runtime.

### 8.2 Algoritmo y sobre criptográfico

Usar `System.Security.Cryptography.AesGcm` con clave de 256 bits, nonce aleatorio fresco de 96 bits (12 bytes) por cifrado, etiqueta de autenticación de 128 bits (16 bytes). Nunca reutilizar intencionalmente nonce con una clave ni cifrado determinista. Serializar primitivas/objetos con representación estable: UTF-8, nacimiento ISO `yyyy-MM-dd`, códigos de enum estables, JSON UTF-8 para objetos compuestos; limitar longitudes antes de cifrar.

Formato binario propuesto para `bytea` (documentar y probar fixtures de compatibilidad):

| Segmento | Tamaño | Regla |
|---|---:|---|
| FormatVersion | 1 byte | `0x01` |
| KeyVersion | 4 bytes | entero positivo uint32 big-endian, v1 inicial |
| Nonce | 12 bytes | nuevo por cifrado |
| Tag | 16 bytes | AES-GCM |
| Ciphertext | resto | bytes cifrados |

AAD (datos asociados autenticados): serialización canónica UTF-8 sin ambigüedad con prefijo de dominio `saas-vital/clinical`, versión de formato, versión de clave, tenant GUID canónico, tipo de registro estable (`patient`, `clinical_history`, `allergy`, `medical_history_entry`), UUID de la fila y nombre estable del campo. Se propone unir componentes ASCII fijos/canónicos con separador `|`, usar exclusivamente componentes controlados y GUID en formato D minúsculo y versiones en decimal invariable. No incluir PII ni campos mutables en AAD. En historia usar ClinicalRecordId como identificador. Documentar los identificadores de campo como parte del formato; no cambiar por renombre de propiedad sin compatibilidad. Autenticar encabezado mediante AAD, validar tamaño/versión y evitar alocaciones desproporcionadas. Alterar nonce, tag, ciphertext, versión, tenant, fila o campo debe resultar en rechazo (versión no soportada o autenticación inválida).

`null` representa ausencia en columnas opcionales; no cifrar un texto mágico para representar null. No persistir plaintext si falla la protección, ni devolver datos parciales de una operación que requiere descifrado válido. No registrar ciphertext, clave, DSN, AAD o excepciones completas con datos de entrada. La criptografía no sustituye autorización. Repetir cifrado del mismo valor produce ciphertext distinto con altísima probabilidad. No crear algoritmos propios ni cifrado determinista.

### 8.3 Integración del ORM y estrategia de mapeo

Propuesta preferida: entidades de dominio en claro solo en memoria de la operación; representaciones de persistencia internas de Infrastructure para campos cifrados, con mapeo explícito y acotado. EF Core mapea columnas `bytea` con Fluent API y ejecuta consultas parametrizadas. El adaptador de persistencia cifra antes de entregar los valores al modelo persistente y descifra solo la proyección requerida. No crear una segunda jerarquía de DTOs universal ni mappers genéricos. Un `ValueConverter` global que capture el tenant/clave al construir el modelo EF puede mezclar contextos por cache de modelos; no utilizar ese diseño. Si se propone mecanismo equivalente, demostrar cómo mantiene clave, tenant, fila y campo en cada operación y que no hay estado estático compartido.

- En lecturas de listados, no traer indiscriminadamente todos los ciphertext ni descifrar todo el expediente para devolver datos mínimos. En actualización parcial, no volver a cifrar campos que no cambiaron innecesariamente. Mantener identificación y concurrencia coherentes con el modelo EF.
- `EnableSensitiveDataLogging` deshabilitado, errores detallados de datos deshabilitados en runtime; no loguear SQL con parámetros clínicos, DTO, entidades, contenido de claves, ni cadenas de conexión. Manejar errores de EF/Npgsql/IO/criptografía mediante categorías controladas sin excepción completa en salidas no confiables. Tests de captura de logs y persistencia física de campos sensibles.
- Los nombres, código, normalización del nombre, IDs, metadatos temporales, relación y autoría quedan en claro por necesidad de búsqueda/integridad; también son datos privados y requieren autorización. Tipo de sangre, fecha de nacimiento, CURP, sexo/género, estado civil, ocupación, contactos, domicilio, categoría/procedencia/contenido clínico y demás valores sensibles se cifran; futuros signos vitales, notas y diagnósticos deberán mantener esta política. No guardar fecha/año de nacimiento redundante en claro. No introducir HMAC de índices ciegos mientras no exista necesidad demostrada.

## 9. Autorización y fronteras funcionales (dirección, no implementación)

Roles existentes en Identity: `SUPER_ADMIN`, `ADMIN_CLINICA`, `ESPECIALISTA`, `AUXILIAR`. Enfermería, Secretaría y asistentes son el mismo rol AUXILIAR; no crear perfiles organizacionales separados por iniciativa de Clinical. El rol indica facultad potencial, no acceso a cualquier paciente. Verificar estado, cuenta, tenant, permiso por operación, ámbito y objeto al exponer una operación. No inferir acceso por haber registrado paciente ni por una cita.

| Facultad | SuperAdmin | AdminClinica | Auxiliar | Especialista |
|---|---|---|---|---|
| Identificar paciente / datos administrativos | No | Según permiso administrativo | Según permiso y ámbito | Según permiso y ámbito |
| Registrar/editar paciente | No | Según permiso | Según permiso | Expresamente autorizado |
| Consultar/actualizar grupo sanguíneo; consultar alergias, antecedentes, medicación y signos vitales | No | No por rol admin | Según permiso/ámbito; capturas declaradas | Según vínculo y atribuciones |
| Registrar antecedentes, alergias y mediciones | No | No | Captura preliminar/declarada | Registro profesional autorizado |
| Consultar estudios | No | No por rol admin | Según permiso/ámbito (dirección reciente) | Según permiso/ámbito |
| Cargar estudios | No | No por rol admin | No según dirección reciente; **CU-04 por conciliar** | Autorizado |
| Diagnósticos, valoración profesional, notas cerradas y borradores | No | No | No | Solo facultades profesionales; borradores solo autor con acceso vigente |
| Prescribir / emitir indicación profesional | No | No | No | Con atribución y permiso específico |
| Asignación inicial | No | Autorizado | Solo expresamente habilitado | No por rol especialista |
| Reasignación principal | No | Autorizado | No | No por rol especialista |

Matriz de dirección aceptada por el usuario y precisión de los CU, no catálogo de permisos ratificado. El acceso auxiliar ampliado a datos clínicos concretos debe conciliarse con CU-05 y CU-19 sin conceder edición de valoraciones ni historia completa indiscriminada. Mantener Ficha Administrativa separada de Espacio Clínico y futuras proyecciones auxiliares; quien pueda leer un estudio PDF podría encontrar información clínica dentro del documento: Document debe hacer cumplir autorización por objeto, categoría y operación, no suponer que la prohibición de leer diagnósticos estructurados impide ver cualquier diagnóstico contenido en un archivo. No modificar CU-04 ni implementar los permisos hasta conciliar con el compañero. El mecanismo de revocación inmediata y titularidad de relación auxiliar-especialista siguen pendientes; JWT local no basta. No simular autenticación, gRPC, políticas ni APIs públicas para avanzar.

## 10. Preparación, Platform e Infra

Estado de laboratorio recibido: imagen base de CLINICAL-01B desplegada en `saas-vital` con ClusterIP 8080 y Argo CD Synced/Healthy, sin conexiones ni claves; `scope=process-only`. PLAT-05B conserva infraestructura y bases privadas CONFIRMED, preparaciones Clinical/Identity PENDING, tenant PENDIENTE_ADMIN y Worker 0/0. Se reporta AttemptCount=3, LeaseVersion=3; la documentación de Platform establece un presupuesto de cuatro intentos con configuración conservadora, por lo que resta uno bajo esa configuración. No modificarlo desde Clinical.

El desarrollo local de CLINICAL-02 no depende de cambiar el laboratorio. La primera migración real será la base para la futura preparación. CLINICAL-03 deberá conciliar:

- gRPC versionado Platform–Clinical, tenant y provisioningRequestId, autenticación de servicio a servicio, sin DSN ni claves en mensajes; idempotencia, concurrencia, reintentos, errores recuperables vs definitivos y evidencia verificable de versión/esquema/identidad/clave.
- Autoridad de generación y conservación de claves independientes, secret separado, permisos y guardrails de distribución, respaldo/recuperación y validación de CA; no asumir que el RBAC/AdmissionPolicy actual de PLAT-05B ya permite ese secret nuevo. No otorgar a Clinical escritura de secretos o acceso administrativo K8s. Conciliar recuperación de primera vinculación de base (§7.2). No activar ante clave ausente ni regenerar silenciosamente.
- Preparación mientras tenant PENDIENTE_ADMIN; no iniciar operación clínica ordinaria, no exigir pacientes semilla, no activar tenant desde Clinical. Platform decide activación tras ambas preparaciones y requisitos de infraestructura. Revisión del presupuesto de intentos y reanudación exclusiva de Platform/Infra.

CLINICAL-02 termina en PR a develop con CI, sin publicar nueva imagen ni desplegar. La publicación a main y actualización por digest en saas-infra requieren autorización posterior. No modificar el worker, secrets, Cluster CNPG, bases/pvc, Argo CD, ni otros repositorios.

## 11. Criterios de aceptación verificables

Ejecutar PostgreSQL 17 real mediante Testcontainers (dos instancias independientes, base clinical y credenciales por instancia). Las pruebas deben ejercitar la misma resolución y mapeo de producción, no exclusivamente un repositorio fake o EF InMemory. Las instancias/credenciales y claves son temporales y sintéticas. Evitar instancias por cada caso si pueden compartirse fixtures con aislamiento y limpieza controlados; no depender del K3s local ni de secretos del repo. Si una verificación no puede ejecutarse, reportar explícitamente BLOCKED/FAIL en lugar de aprobarla.

| ID | Evidencia requerida |
|---|---|
| AC-01 | Dominio: datos mínimos y ampliados válidos; opcionales nulos; nombres compuestos y un apellido o ninguno; FullName derivado; fecha futura y campos inválidos rechazados. Código/UUID/autoría no editables. |
| AC-02 | Alta real de paciente y expediente en una única operación; sin historia ni responsable obligatorios; confirmar ambas filas y relación. Provocar fallo real durante la escritura y verificar rollback de ambas filas; no exigir secuencia sin saltos. |
| AC-03 | FK local rechaza referencia inexistente; UNIQUE rechaza segundo expediente para el mismo paciente bajo concurrencia; sin borrado en cascada. No confundir con detección de persona duplicada. |
| AC-04 | Código de paciente único bajo altas concurrentes en una base; mismo código permitido en dos tenants. UUID diferente en registros distintos. |
| AC-05 | Búsqueda por código, nombres y apellidos, normalización de mayúsculas/acentos, caracteres especiales parametrizados, límites, candidatos de duplicado por fecha descifrada; coincidencias no bloquean el alta ni fusionan pacientes. Inconcluso explícito si aplica. |
| AC-06 | Actualización administrativa mantiene código y expediente, no altera historia; conflicto concurrente detectado. |
| AC-07 | Grupo sanguíneo desconocido y valores válidos editables, autor/fecha de modificación; alergias desconocidas vs sin conocidas vs registradas, transacción/concurrencia de declaración; antecedentes de cinco categorías y procedencia recuperados; no revisión automática ni flujo de confirmación. |
| AC-08 | Aplicar migración inicial en ambas bases; snapshot coherente; repetir sin cambios; no datos clínicos semillas. Preparar marcadores desde harness; no migrar al iniciar API. |
| AC-09 | Resolver conexiones y claves por tenant exacto; tenant desconocido/Guid.Empty, archivo ausente, DSN inválida, clave malformada o versión desconocida fallan cerrado; no fallback. No uso de base/rol ajenos. |
| AC-10 | Conexión intercambiada A→B con marcador B y contexto A rechazada incluso en búsqueda de nombres/código; base sin marcador rechazada para operación ordinaria; marcador nunca reescrito por operaciones. |
| AC-11 | Cifrado/descifrado correcto de campos y objetos; dos claves distintas, nonce aleatorio, rechazo de clave incorrecta, tag/ciphertext/nonce alterados, versión no soportada y sustitución entre tenants, filas y campos (AAD). Pruebas unitarias y al menos un caso integrado con PostgreSQL. |
| AC-12 | Inspección SQL directa de columnas `bytea` (fuera del ORM en tests) confirma que no contienen plaintext de campos sensibles ni copias en claro; recargar con otro contexto y verificar valores. Lecturas, búsquedas, modificaciones y recuperación aisladas entre dos bases, incluso si comparten código o fixtures de IDs en pruebas de colisión; operaciones concurrentes no mezclan claves/tenant. |
| AC-13 | Logs y resultados de error controlados sin datos sensibles/DSN/clave; no secretos versionados, en imagen o artefactos. No publicación de endpoints clínicos, debug o RPC. Pruebas HTTP técnicas existentes siguen pasando. |
| AC-14 | .NET 10 restore/build Release/test; 11 pruebas existentes o equivalente justificado sin reducir cobertura; nuevas pruebas reales y cantidad reportada; Docker build + smoke health + no root; conservar nombres y seguridad de checks GitHub Actions. Integraciones PostgreSQL se ejecutan en CI y no se omiten silenciosamente. |
| AC-15 | Commit(s) coherentes en feature, PR hacia develop, CI remoto de build/test y Docker satisfactorio; job GHCR omitido por evento PR. SHA y URL de evidencias. Sin merge, promoción, publicación o despliegue no autorizados. |

No afirmar «aislamiento de autorización completo» por superar pruebas de persistencia. No afirmar validación de CA en K3s, recuperación de claves de producción, prueba con dos clínicas vivas en K3s o cumplimiento normativo si no se ejecutaron. El MVP maneja exclusivamente datos sintéticos; no es apto para atención real.

## 12. Entrega, ingeniería y plan para Gemini

Un único incremento, no una cadena de microincrementos. Checkpoints internos (sin PRs separados): (1) dominio y modelo; (2) persistencia/migración/resolución/cifrado; (3) operaciones internas y pruebas; (4) higiene, documentación, commit/PR/CI. Puede ordenar la ejecución de forma distinta si mantiene los criterios.

- Verificar repositorio real, `GEMINI.md`, rama develop y remote, sin cambios ajenos; usar `feature/clinical-02-domain-persistence`. La base de referencia histórica es el cierre de CLINICAL-01B, no forzar reset a ella.
- Incorporar esta especificación a `docs/` (ruta sugerida `docs/architecture/CLINICAL-02-TECHNICAL-SPEC.md`) sin inventar aprobación conjunta. Documentar decisiones/variaciones concretas en ADR existente o nota breve cuando corresponda; no duplicar documentación extensa. `GEMINI.md` no se modifica sin autorización explícita; si alguna precisión difiere de ella, registrar el acuerdo de este incremento y no modificar reglas de manera silenciosa. No alterar archivos protegidos de otros repositorios.
- Mantener `.github/workflows/ci.yml` con los checks `Build and test (.NET 10)` y `Docker build verification`; permitir Docker de runner para Testcontainers con recursos efímeros; no secretos remotos, no servicio PostgreSQL compartido, no cluster K3s en CI. `Publish image to GHCR` conserva restricción push main y reutilización de imagen validada. No actualizar versiones de acciones arbitrariamente.
- SDK Windows histórico solo .NET 9: verificar estado actual. Si sigue igual, usar SDK oficial .NET 10 en contenedor; para Testcontainers puede ser necesario configurar acceso al Docker daemon **solo en entorno de pruebas** o usar runner nativo compatible. No montar socket Docker en runtime de Clinical. No instalar herramientas host sin autorización, no omitir pruebas reales. Justificar entorno y comandos.
- Ejecutar `dotnet restore`, `dotnet build -c Release`, `dotnet test -c Release`, Docker build, smoke `/health/live` y `/health/ready`, no root, `git diff --check`, revisión del diff staged y búsqueda de secretos. Reportar conteos, evidencia de rollback, restricciones, cifrado en almacenamiento, aislamiento y pruebas negativas. No loguear claves ni datos clínicos.
- Cuando se autorice el prompt de implementación, el agente podrá crear commits, push de feature y PR hacia develop; seguir CI real y corregir únicamente fallos acotados a este incremento. No merge/promoción/main/despliegue sin autorización posterior. No iniciar CLINICAL-03 ni modificar Platform, Identity, Document, Agenda, Infra o Kubernetes.
- Dictamen esperado al concluir: `PR_READY` con checks satisfactorios, `CI_FAIL`, `IMPLEMENTATION_FAIL` o `BLOCKED` según evidencia. Entregar URL/ID PR, SHA, lista de archivos, dependencias y versiones, migración/snapshot, pruebas y comandos, run CI, riesgos y limitaciones, desviaciones justificadas. No declarar una etapa validada si solamente está configurada.

## 13. Pendientes y riesgos explícitos para revisión

| Punto | Tratamiento |
|---|---|
| Detalles de campos, longitudes, enums y esquema | Propuestas de diseño concretas de este documento; se adoptan al autorizarlo o se ajustan explícitamente, no como exigencias textuales de CU |
| Detección de duplicados | Advertencia por nombre+nacimiento; no garantiza deduplicación perfecta ni idempotencia de alta |
| CURP | Campo opcional, cifrado; política de coincidencias/corrección pendiente |
| TenantMetadata | Propuesta que protege conexiones posteriores; primera vinculación requiere evidencia confiable y contrato de preparación |
| Cifrado | Claves independientes aceptadas, mecanismo de entrega/recuperación real pendiente. No afirmar que protección de datos en K3s ya fue comprobada |
| Búsqueda | Nombres y código en claro por acuerdo; riesgo residual ante lectura no autorizada de base; fecha cifrada exige evaluación acotada de candidatos |
| CU-04 y permisos auxiliares | Cambios posteriores del usuario sujetos a conciliación con el compañero; no implementar permisos definitivos en CLINICAL-02 |
| PC-01/02/03/04/05 | Se conservan abiertos donde correspondan; PC-04 impide definir edición libre de registros revisados |
| Contrato Platform–Clinical | gRPC aceptado como transporte, no se ratifica Protobuf, autenticación ni códigos de error hasta acuerdo conjunto |
| JWT y autorización | Pendiente antes de exponer operaciones; no delegar todo al Gateway ni inventar claims |
| TLS | Require en integración real; CA/hostname y pruebas en K3s pendientes |
| Foto | Document administra archivo; asociación/contrato pendiente, no persistir binario en Patient |

**Cierre de alcance:** CLINICAL-02 debe aportar un esquema clínico real, dominio y operaciones internas verificables, aislamiento multitenant y cifrado independiente, sin anticipar contratos o autorizaciones no ratificados. La siguiente etapa se centrará en preparación efectiva de Clinical por Platform, no en repetir configuración de infraestructura.
