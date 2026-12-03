# CLINICAL-BI-01 — Contrato de Métricas de Atenciones Finalizadas (BI-D06)

## Operación

- **Ruta HTTP:** `GET /v1/metrics/clinic/encounters`
- **Rol permitido:** `ADMIN_CLINICA` exclusivamente (validado por `ClinicalAuthorizationRequestExecutor` + `ClinicalAuthorizationPolicy.EnsureIsClinicAdmin`; `ESPECIALISTA`, `AUXILIAR` y `SUPER_ADMIN` son rechazados con `403`).
- **Contexto de tenant:** Aislamiento estricto por `tenant_id` del token JWT validado contra Platform e Identity.
- **Parámetros opcionales:** `fromDateGmt6` y `toDateGmt6` (`yyyy-MM-dd`, `fromDateGmt6 <= toDateGmt6`).
- **Identificador de KPI (`kpiKey`):** `COMPLETED_ENCOUNTERS`.
- **Unidad de medida:** Conteo entero de atenciones finalizadas (`int`).

## Semántica y Atribución Histórica

- Contabiliza exclusivamente atenciones clínicas con `Status == "FINALIZADA"` y `EndedAtUtc != null`. No contabiliza citas completadas de Agenda ni notas clínicas cerradas.
- Atribución histórica inmutable: agrupa por `ClinicalEncounter.SpecialistAccountId` (`uuid NOT NULL` fijado al iniciar y finalizar la atención). No sustituye por el responsable actual del expediente.
- La suma de `data.bySpecialist[].completedEncounters` coincide exactamente con `data.completedEncounters`.
- No descifra `ReasonCipher` ni recupera notas, diagnósticos, antecedentes ni datos personales.
- Registra evento de auditoría en `clinical_audit_events` (`Operation = "GET_CLINIC_ENCOUNTERS_METRIC"`, `ResourceType = "TenantMetrics"`, `Outcome = Succeeded | Denied`) sin PII.

## Semántica Temporal

- `fromDateGmt6` y `toDateGmt6` se convierten a límites UTC semiabiertos en GMT-6 fijo (`[from 06:00:00Z, to+1d 06:00:00Z)`).
- El filtro temporal se aplica sobre `ClinicalEncounter.EndedAtUtc` (fecha/hora de finalización de la atención).
- `evaluatedAtGmt6`: instante de evaluación en formato `yyyy-MM-ddTHH:mm:ss-06:00`.

## Ejemplos JSON Sintéticos

### 1. `AVAILABLE` con datos

```json
{
  "kpiKey": "COMPLETED_ENCOUNTERS",
  "status": "AVAILABLE",
  "data": {
    "completedEncounters": 3,
    "bySpecialist": [
      {
        "specialistId": "20000000-0000-0000-0000-000000000011",
        "completedEncounters": 2
      },
      {
        "specialistId": "20000000-0000-0000-0000-000000000022",
        "completedEncounters": 1
      }
    ]
  },
  "evaluatedAtGmt6": "2026-12-02T20:10:00-06:00",
  "periodStartGmt6": "2026-11-01",
  "periodEndGmt6": "2026-11-30",
  "reason": null
}
```

### 2. `AVAILABLE` con cero real

```json
{
  "kpiKey": "COMPLETED_ENCOUNTERS",
  "status": "AVAILABLE",
  "data": {
    "completedEncounters": 0,
    "bySpecialist": []
  },
  "evaluatedAtGmt6": "2026-12-02T20:10:00-06:00",
  "periodStartGmt6": "2025-01-01",
  "periodEndGmt6": "2025-01-31",
  "reason": null
}
```

### 3. Error / `503 Service Unavailable` (dependencia o base de datos no disponible)

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.6.4",
  "title": "Service Unavailable",
  "status": 503,
  "detail": "Clinical dependency or tenant database is unavailable.",
  "instance": "/v1/metrics/clinic/encounters",
  "code": "CLINICAL_DEPENDENCY_UNAVAILABLE"
}
```
