# saas-clinical

Microservicio **Clinical** del proyecto académico **SaaS Vital (Plataforma SaaS Gestión Hospitalaria)**.

> Proyecto académico multitenant de dos desarrolladores y ocho semanas, exclusivamente con datos sintéticos. No es un sistema hospitalario completo ni un producto certificado para expedientes reales.

## Propósito y estado actual

Clinical es propietario de los pacientes de cada clínica, expedientes, asignaciones profesionales y su historial, atenciones, notas, historia clínica común, preparaciones preliminares, mediciones e indicaciones vinculadas a la atención conforme al alcance que se autorice incrementalmente.

- **Estado actual (`CLINICAL-02`):** dominio clínico inicial, casos de uso internos (Vertical Slices en `Clinical.Application`), persistencia privada **EF Core 10 + Npgsql** con migración inicial en esquema `clinical`, verificación de identidad física por tenant (`tenant_metadata`), resolución *fail-closed* de conexiones (`{tenantId:D}.connection`) y cifrado autenticado **AES-256-GCM** con claves independientes por tenant (`{tenantId:D}.v1.key`), además de pruebas unitarias e integración real sobre dos instancias **PostgreSQL 17 TLS** vía Testcontainers.
- **Sin endpoints de negocio ni autenticación JWT definitiva todavía:** la API pública expone únicamente `/health/live` y `/health/ready` (`scope: "process-only"`).

## Arquitectura interna

Dirección aprobada en **CLINICAL-00** (ver [`ADR-0001`](docs/adr/ADR-0001-clinical-architecture.md), [`CLINICAL-02`](docs/architecture/CLINICAL-02_ESPECIFICACION_TECNICA_v1.0.md) y [`GEMINI.md`](GEMINI.md)): **Clean Architecture ligera**, operaciones organizadas por funcionalidad (**Vertical Slices**) y **modelo de dominio explícito/selectivo**.

```text
Saas.Clinical.sln
src/
  Clinical.Domain/          # Reglas puras (Paciente, Expediente, Historia, Alergias, Antecedentes); 0 dependencias externas
  Clinical.Application/     # Vertical Slices (Features/Patients, Features/ClinicalHistory); depende solo de Domain
  Clinical.Infrastructure/  # EF Core 10, Npgsql, migraciones privadas, AES-256-GCM, resolvers multitenant
  Clinical.Api/             # Composición de dependencias y endpoints técnicos /health/live, /health/ready
tests/
  Clinical.UnitTests/       # Pruebas de dominio, validación, resolución de conexiones y cifrado AES-256-GCM
  Clinical.IntegrationTests/# Pruebas HTTP, fronteras de arquitectura y aislamiento PostgreSQL 17 TLS (2 instancias)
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

Las migraciones privadas viven en `src/Clinical.Infrastructure/Persistence/Migrations/` (esquema `clinical`) y **no** se ejecutan automáticamente al iniciar `Clinical.Api`. La herramienta local `dotnet-ef` (`10.0.15`) está fijada en [`.config/dotnet-tools.json`](.config/dotnet-tools.json).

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

En `CLINICAL-02` quedan excluidos intencionalmente: endpoints públicos de negocio, JWT/autorización completa por objeto, asignaciones profesionales, consultas/notas clínicas, mediciones/preparaciones, gestión documental y fotografía (`PhotoDocumentId`), contrato gRPC definitivo Platform–Clinical, distribución de claves por Platform, activación de clínicas y cambios en Kubernetes/Argo CD/`saas-infra`.

- Reglas persistentes: [`GEMINI.md`](GEMINI.md)
- Decisión arquitectónica: [`docs/adr/ADR-0001-clinical-architecture.md`](docs/adr/ADR-0001-clinical-architecture.md)
- Especificación técnica `CLINICAL-02`: [`docs/architecture/CLINICAL-02_ESPECIFICACION_TECNICA_v1.0.md`](docs/architecture/CLINICAL-02_ESPECIFICACION_TECNICA_v1.0.md)
- Convenciones Git y CI/CD: [`docs/engineering/GIT-CI-CD.md`](docs/engineering/GIT-CI-CD.md)
