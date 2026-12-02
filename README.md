# saas-clinical

Microservicio **Clinical** del proyecto académico **SaaS Vital (Plataforma SaaS Gestión Hospitalaria)**.

> Proyecto académico multitenant de dos desarrolladores y ocho semanas, exclusivamente con datos sintéticos. No es un sistema hospitalario completo ni un producto certificado para expedientes reales.

## Propósito y estado actual

Clinical es propietario de los pacientes de cada clínica, expedientes, asignaciones profesionales y su historial, atenciones, notas, historia clínica común, preparaciones preliminares, mediciones e indicaciones vinculadas a la atención conforme al alcance que se autorice incrementalmente.

- **Estado actual (`CLINICAL-07`):**
  - Dominio clínico inicial (`CLINICAL-02`), preparación segura e idempotente (`CLINICAL-03`), gestión de pacientes, expedientes y asignación principal (`CLINICAL-04`), atención clínica integral (`CLINICAL-05/06`) e **interoperabilidad y cronología clínica (`CLINICAL-07`)**: `GET /v1/clinical-records/{recordId}/timeline`, consumo gRPC TLS de `AgendaReferenceService`, servicios gRPC internos multi-consumidor (`ClinicalAccessService` y `ClinicalEncounterService`) y métrica BI `GET /v1/metrics/clinic/encounters`.
  - Autenticación JWT **RS256** (`IDENTITY-SEC-01`), clientes gRPC internos sobre **TLS (`https://`)** hacia `Platform` (`TenantAccessService`), `Identity` (`IdentityDirectoryService`) y `Agenda` (`AgendaReferenceService`), además de servidor gRPC TLS multi-consumidor (`8093`) para `Platform`, `Agenda`, `Billing` y `Documents`.
  - 40 rutas HTTP clínicas protegidas (`/v1/patients`, `/v1/clinical-records`, `/v1/preparations`, `/v1/encounters`, `/v1/clinical-notes`, `/v1/metrics`), contrato OpenAPI (`/openapi/v1.json`, opt-in), `ProblemDetails` centralizado, cifrado por campo `AES-256-GCM`, 5 migraciones EF Core (`20261202073312_AddEncounterAppointmentUniqueness`) en PostgreSQL 17 y auditoría funcional atómica (`clinical_audit_events`) sin PII.
  - Los probes técnicos `/health/live` y `/health/ready` (`scope: "process-only"`) permanecen anónimos y aislados en el puerto HTTP `8080`.

## Arquitectura interna

Dirección aprobada en **CLINICAL-00** (ver [`ADR-0001`](docs/adr/ADR-0001-clinical-architecture.md), [`CLINICAL-02`](docs/architecture/CLINICAL-02_ESPECIFICACION_TECNICA_v1.0.md), [`CLINICAL-03`](docs/architecture/CLINICAL-03-TENANT-PREPARATION.md) y [`GEMINI.md`](GEMINI.md)): **Clean Architecture ligera**, operaciones organizadas por funcionalidad (**Vertical Slices**) y **modelo de dominio explícito/selectivo**.

```text
Saas.Clinical.sln
docs/contracts/proto/       # Contrato canónico gRPC Platform–Clinical v1
src/
  Clinical.Domain/          # Reglas puras (Paciente, Expediente, Historia, Alergias, Antecedentes); 0 dependencias externas
  Clinical.Application/     # Vertical Slices (Patients, ClinicalHistory, Tenants/EnsureClinicalTenantReady); 0 paquetes
  Clinical.Infrastructure/  # EF Core 10, Npgsql VerifyFull, migraciones privadas, AES-256-GCM, huella SHA-256, lock asesor
  Clinical.Api/             # Composición, probes /health/* (8080) y transporte gRPC TLS interno (8093, opt-in)
tests/
  Clinical.UnitTests/       # Pruebas de dominio, validación, vectores SHA-256, política TLS y manejo de errores
  Clinical.IntegrationTests/# Pruebas HTTP, gRPC TLS real, arquitectura e integración PostgreSQL 17 TLS
```

## Requisitos técnicos

- **.NET 10 SDK** (`10.0.100` o superior en la banda `10.0.x`, fijado mediante [`global.json`](global.json)).
- **Docker** (en ejecución para pruebas de integración PostgreSQL 17 mediante Testcontainers y para construir la imagen de contenedor).

## Compilación, pruebas y migraciones

```bash
dotnet restore Saas.Clinical.sln
dotnet build Saas.Clinical.sln --configuration Release --no-restore
dotnet test Saas.Clinical.sln --configuration Release --no-build --verbosity normal
```

Las migraciones privadas viven en `src/Clinical.Infrastructure/Persistence/Migrations/` (esquema `clinical`) y **no** se ejecutan automáticamente al iniciar `Clinical.Api` (se aplican bajo demanda durante la preparación verificada `EnsureClinicalTenantReady`). La herramienta local `dotnet-ef` (`10.0.15`) está fijada en [`.config/dotnet-tools.json`](.config/dotnet-tools.json).

Endpoints técnicos (`http://localhost:8080`):

| Ruta | Método | Respuesta | Alcance |
|---|---|---|---|
| `/health/live` | `GET` | `200 OK` (`application/json`) | `scope: "process-only"` — proceso en ejecución. |
| `/health/ready` | `GET` | `200 OK` (`application/json`) | `scope: "process-only"` — disponibilidad básica de la API técnica. |

Un estado `Healthy` **únicamente** demuestra que el proceso y su API técnica están disponibles; **no** implica conectividad a PostgreSQL ni que un tenant esté preparado, aprovisionado o habilitado para operaciones clínicas.

## Ejecución mediante Docker

Imagen multietapa (`mcr.microsoft.com/dotnet/sdk:10.0` → `mcr.microsoft.com/dotnet/aspnet:10.0`), puerto no privilegiado `8080` y usuario no root (`$APP_UID`):

```bash
docker build --file Dockerfile --tag saas-clinical:local .
docker run --rm -p 8080:8080 saas-clinical:local
```

## CI/CD, alcance y exclusiones

El workflow [`.github/workflows/ci.yml`](.github/workflows/ci.yml) separa estrictamente validación y publicación:

- En PR (`develop` / `main`) y `push` a `develop`: ejecuta `Build and test (.NET 10)` (incluyendo Testcontainers PostgreSQL 17) y `Docker build verification` con permisos `contents: read` (sin publicar imágenes).
- En `push` a `main`: ejecuta además `Publish image to GHCR` (`packages: write`) cargando la misma imagen validada, etiquetada con `${GITHUB_SHA}` (sin `latest`) y registrando su digest inmutable en `GITHUB_STEP_SUMMARY`.
- La promoción declarativa hacia K3s/Argo CD pertenece exclusivamente a `saas-infra` (ver [`docs/engineering/GIT-CI-CD.md`](docs/engineering/GIT-CI-CD.md)).

En `CLINICAL-03` quedan excluidos intencionalmente: endpoints públicos de negocio, JWT/autorización por objeto, `CLINICAL-04`, activación de clínicas, generación o rotación automática de claves desde Clinical y cambios en Platform, Identity, Kubernetes, CNPG o `saas-infra`.

- Reglas persistentes: [`GEMINI.md`](GEMINI.md)
- Decisión arquitectónica: [`docs/adr/ADR-0001-clinical-architecture.md`](docs/adr/ADR-0001-clinical-architecture.md)
- Especificación técnica `CLINICAL-02`: [`docs/architecture/CLINICAL-02_ESPECIFICACION_TECNICA_v1.0.md`](docs/architecture/CLINICAL-02_ESPECIFICACION_TECNICA_v1.0.md)
- Arquitectura `CLINICAL-03`: [`docs/architecture/CLINICAL-03-TENANT-PREPARATION.md`](docs/architecture/CLINICAL-03-TENANT-PREPARATION.md)
- Arquitectura `CLINICAL-04`: [`docs/architecture/CLINICAL-04-PATIENTS-RECORDS-AUTHORIZATION.md`](docs/architecture/CLINICAL-04-PATIENTS-RECORDS-AUTHORIZATION.md)
- Arquitectura `CLINICAL-05/06`: [`docs/architecture/CLINICAL-05-06-CLINICAL-CARE.md`](docs/architecture/CLINICAL-05-06-CLINICAL-CARE.md)
- Arquitectura `CLINICAL-07`: [`docs/architecture/CLINICAL-07-INTEROPERABILITY.md`](docs/architecture/CLINICAL-07-INTEROPERABILITY.md)
- Contrato gRPC Platform–Clinical v1: [`docs/contracts/proto/platform_clinical/v1/platform_clinical.proto`](docs/contracts/proto/platform_clinical/v1/platform_clinical.proto)
- Convenciones Git y CI/CD: [`docs/engineering/GIT-CI-CD.md`](docs/engineering/GIT-CI-CD.md)
