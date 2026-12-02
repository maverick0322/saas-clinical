# GEMINI.md — saas-clinical

## 1. Contexto, autoridad y alcance

Repositorio previsto: `maverick0322/saas-clinical`. Clinical pertenece a **SaaS Vital (Plataforma SaaS Gestión Hospitalaria)**, proyecto académico multitenant para clínicas, de dos desarrolladores y ocho semanas, exclusivamente con datos sintéticos. No es un sistema hospitalario completo ni un producto certificado para expedientes reales.

Backend confirmado: .NET 10 / ASP.NET Core. Dirección aprobada en CLINICAL-00: **Clean Architecture ligera, operaciones organizadas por funcionalidad (Vertical Slices) y modelo de dominio explícito/selectivo**. No copiar automáticamente la arquitectura interna de Platform ni Identity.

Antes de modificar código, leer este archivo, el README, ADR, contratos y alcance del incremento autorizado que existan en el repositorio. Distinguir acuerdos confirmados, propuestas, pendientes y evidencia de ejecución. Los documentos candidatos no autorizan implementar contratos o reglas de negocio. Si una fuente histórica contradice una precisión posterior aprobada, conservar la trazabilidad, señalar la diferencia y aplicar la decisión vigente; si existe duda material, solicitar decisión antes de implementar la parte afectada.

Este archivo establece reglas persistentes, no autoriza por sí mismo ningún incremento. Los estados de ejecución, SHA, recursos del laboratorio y resultados de pruebas se conservan en documentación de seguimiento, no como constantes del código ni como instrucciones permanentes.

## 2. Fronteras del microservicio

Clinical es propietario de los pacientes de cada clínica, expedientes, asignaciones profesionales y su historial, atenciones, notas, historia clínica común, preparaciones preliminares, mediciones e indicaciones vinculadas a la atención, conforme al alcance funcional ratificado. Posee las reglas de acceso a sus recursos y su persistencia y migraciones privadas. El historial clínico se consulta con autorización; cualquier integración con otros servicios exige un contrato acordado.

- Platform posee el catálogo global de clínicas, el estado operativo, las condiciones comerciales, la autorización efectiva del tenant y la coordinación del aprovisionamiento. Clinical consume sus decisiones sin duplicar sus reglas ni activar, suspender o modificar tenants.
- Identity posee cuentas, credenciales, autenticación, sesiones, roles y permisos organizacionales. Las cuentas son independientes por clínica. Clinical no administra contraseñas, emite tokens ni mantiene una identidad global de personas.
- Agenda posee citas y planificación; una cita no implica atención, nota ni autorización clínica.
- Document, Prescription, Billing y BI se integran conforme a sus límites y contratos ratificados. Clinical no se convierte en autorizador universal, propietario de los archivos/recetas/cobros de otros servicios ni orquestador general de la plataforma. Cada servicio protege sus propios recursos.
- Identity posee las vinculaciones organizacionales auxiliar–especialista. IDENTITY-INT-01 expone las vinculaciones efectivas mediante IdentityDirectoryService. Clinical combina ese contexto con sus propias asignaciones y políticas de acceso por recurso. No duplicar datos de Identity ni inferir acceso de una cita.
- No compartir tablas, entidades de dominio, DbContext, claves foráneas ni consultas SQL entre servicios. Las referencias externas son identificadores y contratos explícitos, no navegaciones EF entre dominios.

No implementar por anticipado portales, formularios por especialidad, hospitalización, órdenes formales de estudios, gráficas clínicas descartadas (CU-09), cobros o funciones fuera del incremento aprobado.

## 3. Arquitectura interna y dependencias

Estructura inicial candidata aceptada en CLINICAL-00:

```text
src/
  Clinical.Api/
  Clinical.Application/
  Clinical.Domain/
  Clinical.Infrastructure/
tests/
  Clinical.UnitTests/
  Clinical.IntegrationTests/
```

- `Clinical.Domain`: entidades, invariantes, estados y comportamiento de negocio puro. No depende de otras capas, ASP.NET Core, EF Core, Npgsql, Kubernetes, JWT ni clientes externos. No crear un agregado `ClinicalRecord` que cargue todo el historial para modificar una parte.
- `Clinical.Application`: operaciones organizadas por funcionalidad, coordinación de autorización, reglas del dominio, transacciones y dependencias mediante abstracciones justificadas. Depende de Domain; no de Infrastructure ni del transporte. Separar comandos y consultas cuando ayude a la comprensión; no implica CQRS distribuido.
- `Clinical.Infrastructure`: implementación de persistencia, migraciones y adaptadores de integraciones; depende de Application y/o Domain. Los detalles de conexión multitenant y EF pertenecen aquí, no a las entidades clínicas.
- `Clinical.Api`: transporte, autenticación, serialización, validación de entrada, errores y composición de dependencias. Referencia Application y, como raíz de composición, Infrastructure. No contiene reglas clínicas ni acceso SQL de negocio. No imponer dependencias adicionales innecesarias.

La estructura no obliga a rellenar proyectos con clases artificiales ni a crear todos los módulos desde el inicio. Una operación sencilla no necesita múltiples interfaces, handlers, DTO y mapeadores por ritual. Centralizar invariantes compartidas y controles de autorización, manteniendo cohesión de cada funcionalidad. Agregados y límites transaccionales se justifican por reglas reales, no por relaciones entre tablas.

## 4. Reglas funcionales y de integridad

Estas reglas orientan el diseño; las precisiones aceptadas individualmente y los detalles de CU aún sujetos a ratificación no se implementan sin autorización del incremento correspondiente.

- Paciente y expediente son conceptos distintos del mismo tenant. El alta ordinaria conjunta debe ser atómica dentro de Clinical. Un expediente por paciente y como máximo un responsable principal vigente requieren garantías transaccionales y restricciones resistentes a concurrencia, no solo comprobaciones en memoria.
- Permitir un expediente sin responsable inicial cuando corresponda. Registrar un paciente no convierte al registrante en especialista tratante ni concede acceso clínico. Distinguir asignación inicial, reasignación del principal y vinculaciones adicionales. Preservar historia y autoría; retirar solo el fundamento de acceso revocado. No asumir actores o facultades pendientes.
- Cita, atención y nota son conceptos y ciclos de vida independientes. Una atención puede finalizar sin cita, sin pago y con nota todavía en borrador, según las reglas funcionales vigentes. El indicador de consultas realizadas se deriva de atenciones finalizadas, no de citas ni notas cerradas.
- Borradores de notas privados para su autor con autorización vigente; notas cerradas consultables por especialistas legitimados, sin edición libre ni transferencia silenciosa de autoría. Las reglas de corrección de registros cerrados requieren ratificación.
- La preparación puede existir antes de una atención. Asociarla a una atención **no** la marca como `REVISADA`: se exige revisión profesional efectiva, explícita, con autoría y trazabilidad. Una preparación revisada no admite edición libre. Las correcciones posteriores se sujetan a reglas ratificadas.
- Distinguir antecedentes declarados, mediciones preliminares y valoración profesional. El auxiliar no diagnostica, prescribe ni cierra notas profesionales.
- Suspender clínicas o desactivar cuentas no elimina automáticamente registros históricos. CRUD no equivale a borrado clínico definitivo.
- Separar la ficha administrativa del espacio clínico, incluso en las respuestas de API. No enviar notas, diagnósticos o historia clínica a actores que solo puedan gestionar datos administrativos.

No crear entidades, estados, cardinalidades, campos, permisos o endpoints por completar un inventario. Los PC-01 a PC-05, el identificador CU-24 y el proceso auxiliar excepcional conservan su estado de conciliación donde corresponda. No renumerar requisitos ni casos de uso por iniciativa propia.

## 5. Persistencia multitenant y preparación de clínicas

La topología aprobada consiste en una instancia PostgreSQL dedicada por tenant, con bases lógicas privadas y propietarios independientes por servicio. Los despliegues de aplicaciones son compartidos. Platform conserva su persistencia global separada. PostgreSQL 17 es la versión de referencia.

- Platform coordina el aprovisionamiento de instancias CloudNativePG, bases, roles y distribución de credenciales. Clinical no administra Kubernetes, CNPG, namespaces, Secrets ni roles administrativos PostgreSQL.
- Clinical posee sus esquemas y migraciones EF Core. No modificar migraciones históricas, consultar bases ajenas, compartir DbContext ni crear una base global sin necesidad aprobada.
- Consumir conexiones mediante TenantDatabases:SecretsDirectory y archivos {tenantId:D}.connection, proyectados en solo lectura y sin subPath.
- Resolver exclusivamente la conexión del tenant validado. Rechazar contextos ausentes, ambiguos o desconocidos. No construir destinos arbitrarios ni utilizar conexiones de respaldo de otros tenants.
- Exigir Database=clinical, Username=clinical_owner, destino CNPG autorizado y puerto configurado conforme al contrato vigente.
- PostgreSQL debe utilizar SslMode=VerifyFull con validación estricta de CA y hostname. Una conexión distribuida con SslMode=Require debe elevarse a VerifyFull antes de abrirse. Rechazar modos inseguros, TrustServerCertificate=true y autoridades de confianza arbitrarias.
- Utilizar la CA pública controlada por infraestructura en TenantDatabases:TrustDirectory. La excepción legacy debe estar explícitamente vinculada al tenant, hostname y referencia de infraestructura autorizados. No realizar fallback automático.
- Utilizar las factorías, resolvers y verificaciones existentes. No crear una segunda implementación de multitenancy para nuevos endpoints.
- Mantener transacciones locales ACID, restricciones PostgreSQL, concurrencia optimista y pruebas con PostgreSQL real. No confiar exclusivamente en EF InMemory.
- No migrar todas las bases al arrancar las réplicas ni aplicar migraciones desde endpoints de negocio. La evolución de tenants existentes requiere preparación y validación explícitas.

### 5.1. Cifrado y vinculación de bases

- Conservar AES-256-GCM, claves independientes por tenant y servicio, nonces adecuados y autenticación mediante AAD conforme a CLINICAL-02 y CLINICAL-03.
- Consumir las claves desde TenantEncryption:KeysDirectory mediante archivos {tenantId:D}.v1.key, Base64 canónico de 32 bytes decodificados.
- Clinical no genera, reemplaza ni distribuye claves de tenants.
- No modificar el formato criptográfico, AAD, huella canónica o versión de clave sin decisión explícita y evaluación de compatibilidad.
- Mantener TenantMetadata como evidencia de vinculación del tenant, recurso de infraestructura, operación de aprovisionamiento y versión/huella criptográfica.
- Las operaciones ordinarias deben abrir sesiones verificadas mediante TenantDatabaseSessionFactory y utilizar la misma clave comprobada durante la operación.
- Ante pérdida, sustitución incompatible o ausencia de claves, fallar cerrado. No regenerar claves ni alterar metadata para recuperar acceso artificialmente.
- Conservar la barrera H-04 de respaldo criptográfico previa al uso real, coordinada con Platform e infraestructura.

### 5.2. Preparación interna Platform-Clinical

CLINICAL-03 y su corrección están integrados. EnsureClinicalTenantReady es un RPC implementado del servicio vital.platform_clinical.v1.ClinicalProvisioningService, no un contrato candidato.

Contrato canónico:

docs/contracts/proto/platform_clinical/v1/platform_clinical.proto

- Conservar nombres, tipos, números de campos y semántica v1.
- Validar tenant, operación, solicitud, referencia de infraestructura, versión de clave y huella criptográfica.
- Mantener TLS gRPC obligatorio y credencial exclusiva Platform-Clinical, con mínimo de 32 bytes UTF-8.
- Rechazar credenciales ausentes, inválidas o duplicadas; comparar en tiempo constante.
- La primera vinculación debe ser atómica, incluyendo migraciones y metadata.
- Conservar exclusión mediante advisory locks PostgreSQL, idempotencia, límites de espera y cancelación.
- Rechazar esquemas desconocidos, evidencia incompatible e historiales de migraciones incompletos, futuros o no reconocidos.
- No devolver READY sin verificar la preparación real, historial de migraciones y huella recalculada.
- La preparación puede ejecutarse con tenant PENDIENTE_ADMIN. No equivale a autorización para realizar operaciones clínicas ordinarias.
- No intercambiar DSN, contraseñas, claves AES ni datos clínicos mediante el contrato.
- Clinical no decide la activación del tenant ni reanuda el Worker de Platform.

La integración operativa en Kubernetes continúa siendo una validación independiente. No confundir pruebas locales, CI, publicación de imágenes y despliegue real.

## 6. Seguridad y contratos

### 6.1. Identidad, tenant y autorización por recurso

Toda operación protegida debe comprobar, según corresponda:

- Autenticidad del JWT y contexto de identidad.
- Autorización efectiva del tenant en Platform.
- Estado vigente de la cuenta, rol, permisos y restricciones organizacionales en Identity.
- Pertenencia y autorización sobre el recurso en Clinical.
- Facultad concreta, estado, autoría e invariantes de la operación.

Un UUID, un JWT válido, un rol o el paso por Gateway no sustituyen la autorización por objeto.

Clinical protege sus propios recursos. Los demás servicios protegen los suyos. No convertir Clinical en un autorizador universal.

Aplicar controles equivalentes a lecturas, escrituras, búsquedas, listados, referencias e integraciones. Filtrar por alcance autorizado antes de contar y paginar. No revelar existencia o información de recursos ajenos.

SUPER_ADMIN no accede a recursos clínicos. ADMIN_CLINICA no adquiere lectura clínica general por su rol. La ficha administrativa debe permanecer separada del contenido clínico.

### 6.2. Contrato JWT IDENTITY-SEC-01

- RS256 exclusivamente, clave pública RSA PEM de al menos 2048 bits.
- Issuer: saas-identity.
- Audience: vital-saas.
- Validación estricta de firma y vigencia; ClockSkew de 30 segundos.
- MapInboundClaims=false; role como claim organizacional.
- sub identifica accountId; tenant_id es obligatorio y no vacío para cuentas de clínica.
- Roles cerrados: SUPER_ADMIN, ADMIN_CLINICA, ESPECIALISTA y AUXILIAR.
- SUPER_ADMIN no lleva tenant_id y no tiene acceso clínico.
- Rechazar algoritmos HS256 y none, claims ambiguos y combinaciones incompatibles.
- No aceptar tenant, actor o rol arbitrarios desde cuerpos o encabezados públicos como evidencia de identidad.
- Clinical no recibe claves privadas JWT, secretos de refresh, contraseñas ni emite tokens.

La validación local del JWT no acredita vigencia actual de permisos ni revocación inmediata. El contrato existente reconoce una ventana de aceptación de hasta 15 minutos y 30 segundos con la configuración predeterminada tras revocar una sesión.

No introducir introspección, Redis, listas negras ni mecanismos adicionales de revocación sin aprobación.

### 6.3. Contexto organizacional: IDENTITY-INT-01

Consumir el contrato versionado vital.identity_directory.v1.IdentityDirectoryService:

- GetAccountAuthorizationContext.
- GetSpecialist.

El proveedor está integrado en saas-identity. Utilizar el Protobuf canónico y clientes gRPC TLS con credencial exclusiva del consumidor.

- Verificar que tenant_id y account_id devueltos coinciden con la solicitud.
- Rechazar respuestas incompletas, roles desconocidos e inconsistencias entre identidad autenticada y contexto vigente.
- Rechazar cuentas desactivadas y cuentas con cambio obligatorio de contraseña pendiente para operaciones ordinarias.
- Aplicar permisos vigentes y no inventar claims ni banderas inexistentes.
- Las vinculaciones efectivas de auxiliares contienen únicamente especialistas activos del mismo tenant con rol vigente de especialista.
- GetSpecialist distingue inexistencia, rol incompatible e inactividad.
- Un especialista inactivo no puede recibir nuevas asignaciones, pero sus referencias y autoría históricas deben conservarse.
- No interpretar el contexto organizacional como una introspección de sesiones.
- Identity no decide el acceso clínico por paciente o expediente.
- Las políticas administrativas específicas deben proceder del alcance funcional ratificado; CanRegisterPatients no equivale por sí mismo a acceso administrativo ilimitado.

### 6.4. Autorización efectiva del tenant: PLAT-07

Consumir directamente TenantAccessService.GetTenantAccessState de Platform.

El campo may_authenticate representa la decisión efectiva de acceso del tenant:

ACTIVA y vigencia comercial válida.

- Exigir respuesta coherente, tenant coincidente y may_authenticate=true para operaciones ordinarias.
- Una clínica ACTIVA con plan ausente, vigencia futura o vencida no está autorizada.
- Una clínica SUSPENDIDA o PENDIENTE_ADMIN no puede realizar operaciones clínicas ordinarias.
- No duplicar reglas de planes, fechas, cuotas o vigencia comercial dentro de Clinical.
- No utilizar exclusivamente el estado ACTIVA ni datos de autorización obsoletos.
- No introducir cachés prolongadas de decisiones de acceso sin evaluación y autorización.
- La indisponibilidad, timeout o respuesta incompatible de Platform o Identity debe impedir la operación protegida.
- Mantener la distinción entre denegación del usuario y fallo técnico de una dependencia.

La preparación interna de CLINICAL-03 conserva sus propias precondiciones y no exige may_authenticate=true.

### 6.5. Transporte, contratos y granularidad

- Mantener contratos OpenAPI y Protobuf explícitos, comprensibles, versionados y compatibles.
- Agrupar endpoints y RPC por capacidades cohesionadas, sin interfaces genéricas de ejecución.
- Evitar interfaces excesivamente granulares que obliguen a realizar múltiples llamadas distribuidas para obtener un mismo contexto.
- Diseñar DTO mínimos según necesidades reales de consumidores. No compartir entidades EF, clases de dominio ni esquemas SQL.
- Validar autenticación servicio a servicio, identidad del servidor, CA, hostname, deadlines y CancellationToken.
- Utilizar credenciales independientes y de mínimo privilegio. No reutilizar secretos de aprovisionamiento para operaciones de directorio o autorización.
- No utilizar h2c, certificados aceptados indiscriminadamente ni fallback inseguro en integración real.
- Si un proveedor no soporta el transporte seguro requerido, reportar la incompatibilidad y no modificar unilateralmente repositorios ajenos.
- No exponer RPC internos directamente a clientes públicos.
- Cada contrato debe acreditar su compatibilidad mediante pruebas productor-consumidor.

### 6.6. Auditoría y confidencialidad

- Utilizar exclusivamente datos sintéticos.
- Mantener secretos fuera de Git, imágenes, artefactos, ejemplos, respuestas y logs.
- Auditar acciones relevantes con actor, tenant, recurso, fecha, operación y resultado, minimizando datos sensibles.
- Distinguir auditoría funcional de logging técnico.
- Cuando una mutación deba auditarse atómicamente, conservar la escritura de negocio y su evidencia en la misma transacción local.
- No registrar datos clínicos, nombres de pacientes, credenciales, tokens, DSN, parámetros sensibles ni excepciones que los contengan.
- Exponer errores sanitizados y códigos estables según los contratos acordados.
- Mantener la semántica temporal GMT-6 donde esté definida por negocio y UTC para registros técnicos y persistencia cuando así corresponda.

## 7. Principios y convenciones de ingeniería

- KISS: la solución más simple que satisface el caso de uso y las garantías de seguridad e integridad. YAGNI: no implementar necesidades hipotéticas. SOLID: responsabilidades claras y abstracciones que resuelven acoplamiento real. DRY: evitar duplicación de conocimiento y reglas, no eliminar toda repetición incidental mediante genéricos prematuros.
- Código idiomático .NET 10, nombres expresivos, funciones acotadas, dependencias explícitas, asincronía para E/S real y CancellationToken cuando aplique. Preferir mecanismos nativos antes de nuevas dependencias; justificar cada paquete. Usar configuración estándar, nullable/análisis de compilación coherentes con la base técnica acordada y versiones reproducibles de SDK y paquetes.
- No imponer MediatR, repositorios genéricos, Unit of Work adicional sobre EF, motores de políticas dinámicas, DDD táctico completo, eventos de dominio, CQRS con bases separadas, Event Sourcing, RabbitMQ, Redis, Saga, Outbox, Vault, service mesh u operadores nuevos. Solo introducir un mecanismo adicional con necesidad demostrada y alcance aprobado; las transacciones ACID locales son la base para operaciones atómicas. No usar transacciones distribuidas para sustituir límites de ownership.
- Health checks nativos y logging estructurado, sin pila completa de observabilidad en la base técnica. Distinguir liveness de readiness; salud del proceso no acredita preparación de todos los tenants ni activación clínica. No hacer pasar una respuesta técnica de health por evidencia de persistencia.
- Contenedores con imagen oficial .NET 10, build multietapa, runtime no SDK, usuario no root, puerto no privilegiado y contexto limitado. Validar ejecución real. Reutilizar prácticas de Platform sin copiar el Worker ni sus permisos administrativos. No fijar puertos/rutas de negocio o configuración de infraestructura sin revisar acuerdos y evitar colisiones.

### 7.1. Clean Code, complejidad ciclomática, cohesión y acoplamiento

Estas reglas son obligatorias para todo código nuevo y para las funciones o módulos modificados en cada incremento. La calidad se verifica en el código y en su comportamiento, no se presupone por usar Clean Architecture, Vertical Slices o SOLID.

- **Complejidad ciclomática:** mantener rutas de ejecución comprensibles. Revisar decisiones, condiciones compuestas, bucles, ramas de `switch` y manejadores de excepción con la métrica de la herramienta utilizada. Preferir cláusulas de guarda, retornos tempranos cuando mejoren la lectura y extracción de comportamiento cohesivo con nombres significativos; no sustituir condiciones por patrones, tablas de despacho o nuevas clases únicamente para disminuir una métrica.
- **Referencia de revisión (no umbral de rechazo automático):** procurar una complejidad ciclomática de hasta 10 por método o función. Si se supera, revisar la posibilidad de simplificar y justificar cualquier complejidad residual necesaria. Priorizar métodos de autorización, resolución de tenant, criptografía, transacciones y manejo de errores. No dividir artificialmente métodos ni sacrificar invariantes, atomicidad, legibilidad o seguridad para cumplir un número. No imponer límites rígidos de líneas, parámetros o tamaño de clases sin evidencia.
- **Alta cohesión:** cada módulo, clase y función debe reunir comportamiento relacionado con una responsabilidad identificable. Mantener reglas de una funcionalidad cerca de ella; separar lógica de negocio, transporte, persistencia, criptografía y observabilidad según los límites aprobados. Evitar clases utilitarias indiscriminadas, servicios gigantes, métodos que mezclen validación, SQL, autorización y presentación, y funciones genéricas sin una necesidad compartida real.
- **Bajo acoplamiento:** dependencias explícitas, mínimas y orientadas según la arquitectura aprobada. Evitar dependencias circulares, acceso a detalles internos de otros módulos, estado mutable global, service locator y dependencias innecesarias entre Vertical Slices. Utilizar interfaces específicas en fronteras donde aporten independencia o testabilidad; no crear una interfaz por cada clase ni duplicar abstracciones del ORM. No compartir entidades ni persistencia entre microservicios.
- **Legibilidad y mantenibilidad:** nombres precisos, código idiomático, métodos con propósito claro, constantes significativas cuando proceda, nulabilidad explícita, validaciones coherentes, ausencia de código muerto y comentarios que expliquen decisiones o invariantes no evidentes. Evitar duplicar reglas de negocio, condiciones innecesariamente anidadas, efectos secundarios ocultos y parámetros booleanos ambiguos cuando dificulten comprender el comportamiento. Mantener consistencia con las convenciones existentes.
- Revisar el código generado con los analizadores .NET ya disponibles y, cuando exista una herramienta de métricas compatible, registrar su nombre, versión, alcance y resultados. No inventar valores de complejidad, cohesión o acoplamiento; si no hay medición automatizada, indicar esa limitación y realizar una revisión estática explícita. No instalar SonarQube, nuevos paquetes o un quality gate bloqueante en CI por defecto. No deshabilitar advertencias ni pruebas para aparentar cumplimiento.

### 7.2. Manejo de excepciones y fallos

- Utilizar excepciones para fallos excepcionales; representar validaciones de negocio, conflictos previstos, ausencia de recursos y denegaciones mediante los mecanismos de resultado/error definidos en el incremento cuando corresponda. No inventar contratos de error ni capturar excepciones para convertir fallos reales en éxitos.
- Incorporar `try/catch` donde exista una responsabilidad concreta de recuperación, traducción de errores, compensación local, limpieza, rollback o registro en el límite propietario del fallo. Mantener el `try` acotado a las operaciones que pueden fallar. **Cuando sean necesarios varios `catch` para un mismo `try`, ordenarlos del tipo más específico al más general**, y usar `catch (Exception)` al final únicamente si el límite realmente debe manejar fallos inesperados. No agregar capturas a cada método, capturas vacías ni múltiples `catch` idénticos por formalismo.
- Manejar por separado los fallos relevantes según el tipo y la operación (por ejemplo, `DbUpdateConcurrencyException` antes de `DbUpdateException`, y errores del proveedor PostgreSQL o criptografía cuando corresponda); distinguir conflictos, indisponibilidad transitoria, configuración inválida y fallos definitivos. Inspeccionar causas internas o códigos del proveedor solo cuando sea necesario y sin exponer su contenido. No capturar tipos que la operación no puede producir ni usar comparaciones de mensajes como clasificación principal.
- Respetar `CancellationToken`. La cancelación solicitada no es un fallo fatal ni debe convertirse en un error de negocio; distinguirla de un timeout real cuando sea posible. No ocultar cancelaciones con un `catch (Exception)` general. Usar `throw;` si se relanza la excepción original, nunca `throw ex;`; si se traduce, conservar la causa cuando sea seguro y apropiado.
- Garantizar la liberación de recursos mediante `using`, `await using` o `finally` según corresponda. Mantener transacciones atómicas y rollback verificable, incluso ante errores de persistencia, cancelación o concurrencia. No confirmar escrituras parciales ni ejecutar reintentos indiscriminados de mutaciones; cualquier reintento exige distinguir fallos transitorios y proteger la idempotencia.
- Aplicar manejo centralizado de excepciones inesperadas en los límites HTTP, gRPC o procesos en segundo plano cuando existan en el alcance autorizado, utilizando mecanismos nativos de .NET apropiados (por ejemplo, `IExceptionHandler` en ASP.NET Core). Traducir a errores estables del contrato vigente, sin devolver stack traces, detalles SQL, secretos ni información clínica. No implementar endpoints, middleware o infraestructura especulativa para cumplir esta regla.
- Fallar cerrado ante errores de autorización, resolución de tenant, verificación de base, claves ausentes o inválidas y autenticación criptográfica. Nunca utilizar una conexión, identidad o clave de respaldo de otro tenant, regenerar una clave perdida silenciosamente ni desactivar controles de seguridad para continuar.

### 7.3. Logging estructurado y severidad de errores

- Utilizar el logging nativo de .NET (`ILogger<T>` y `Microsoft.Extensions.Logging`) en los límites de Application, Infrastructure y Api que lo necesiten, mediante inyección de dependencias. Mantener Domain libre de dependencias de logging, transporte y persistencia. No introducir una biblioteca o servicio de logging adicional sin necesidad aprobada.
- Emplear mensajes estructurados con plantillas y parámetros nombrados; identificar operación, código de error estable y, cuando sea pertinente y seguro, tenant, identificador técnico del recurso y correlación/traza. Registrar los fallos en el componente responsable de manejarlos o en el límite central que los recibe, evitando duplicar el mismo error en cada capa al propagarlo. La auditoría clínica y el logging técnico tienen finalidades distintas.
- **`LogError` (`Error`):** fallos técnicos que impiden completar una operación o dejan un resultado fallido, pero no necesariamente comprometen todo el proceso. **`LogCritical` (`Critical`, equivalente al nivel habitualmente llamado Fatal):** fallos graves que impiden operar de forma segura, como un error irrecuperable de arranque o la pérdida de una garantía esencial que afecta al proceso. Un fallo aislado de un tenant no se clasifica automáticamente como fatal; bloquear el tenant afectado sin degradar la seguridad de otros. Utilizar `Warning`, `Information` y `Debug` de forma proporcionada; no registrar cada validación esperada o cancelación ordinaria como `Error` ni cada excepción como `Critical`.
- Proteger los logs: no escribir nombres de pacientes, fechas de nacimiento, contenido clínico, parámetros SQL sensibles, cadenas de conexión, contraseñas, tokens, claves, nonces junto con material secreto, payloads completos ni excepciones cuya representación contenga esos datos. Usar códigos controlados y contexto técnico mínimo. Adjuntar la excepción al logger solo si su información puede registrarse de forma segura; una excepción interna o una stack trace no se considera automáticamente inocua. Mantener desactivado el logging de datos sensibles de EF Core y no imprimir valores de secretos durante pruebas o CI.
- Verificar que los errores relevantes queden registrados con severidad adecuada y contexto suficiente, que los fallos no se silencien y que las respuestas externas sean seguras. En contenedores, conservar la salida estándar de logging compatible con Kubernetes; no exigir archivos locales, Serilog, Loki, Grafana ni una plataforma adicional de observabilidad para cada incremento.

## 8. Pruebas y definición de terminado

Conservar la configuración xUnit existente y las pruebas acreditadas de cada incremento. Cada incremento incorpora pruebas proporcionales al riesgo y no crea pruebas triviales para aparentar cobertura.

- Base técnica: restauración, compilación, pruebas HTTP reales del endpoint técnico en memoria y verificación de contenedor; no exigir PostgreSQL o Kubernetes para comprobar un proceso sin persistencia. Los proyectos de pruebas deben tener una finalidad real; no añadir tests tautológicos para llenar el proyecto unitario si aún no hay reglas de dominio.
- Dominio y aplicación: pruebas positivas y negativas de invariantes, transiciones, autoría, permisos y fallos. Probar cambios de fundamento de acceso, nota cerrada y revisión explícita cuando existan esas operaciones.
- Persistencia: PostgreSQL real/Testcontainers cuando se incorpore EF Core; rollback paciente–expediente, unicidad y concurrencia del principal vigente, repetición segura de preparación y aislamiento entre al menos dos tenants con recursos propios. Evitar que pruebas modifiquen bases del laboratorio sin autorización.
- Contratos: validar productor y consumidor contra versiones acordadas; probar autenticación interna, contexto inválido, timeouts, errores y reintentos según contrato. Probar rechazo de token/tenant incompatibles, rol insuficiente, usuario desactivado, suspensión, IDOR/BOLA, búsquedas y recursos fuera de ámbito; verificar limitaciones reales de revocación y no afirmar garantías no probadas.
- Calidad del código nuevo y modificado: revisar complejidad ciclomática, cohesión por responsabilidad, acoplamiento, legibilidad, duplicación de reglas y dirección de dependencias. Identificar métodos complejos por archivo y nombre; incluir la métrica real y herramienta si están disponibles, o declarar que la revisión fue estática. Justificar excepciones al objetivo orientativo de complejidad y no afirmar métricas no medidas.
- Manejo de fallos y logging: probar los caminos excepcionales relevantes, la traducción de errores específicos, cancelación, liberación de recursos, rollback y comportamiento fail-closed cuando apliquen. Verificar con un logger de prueba o evidencia equivalente que los fallos reciben la severidad esperada y no filtran datos sensibles; no provocar fallos destructivos en el laboratorio para probar un nivel Critical. No exigir pruebas artificiales para métodos que no tienen esos riesgos.
- No declarar PASS por lectura estática. Registrar comandos, resultados y pruebas no ejecutadas, con distinción entre validación local, CI remoto, publicación GHCR, integración PostgreSQL y despliegue real. El éxito de un test aislado no certifica todo el sistema.

## 9. Git, CI/CD y límites operativos

Adoptar el flujo validado de Platform como referencia para la base técnica de Clinical, después de comprobar el repositorio real:

`feature/*` desde `develop` -> PR a `develop` -> validación -> PR a `main` -> GHCR -> PR declarativo por digest en `saas-infra` -> Argo CD -> K3s.

- No asumir que ramas, rulesets, nombres de checks o permisos ya existen en Clinical. Configurar protecciones cuando sea autorizado, solo con checks reales. No copiar ciegamente políticas de Platform; usar sus convenciones para mantener consistencia.
- Sin push directo a ramas protegidas, force push, borrado de ramas, merge, cambios de rulesets, publicación o despliegue sin solicitud expresa. No tocar otros repositorios. Tras promoción mediante merge commit, sincronizar `main` hacia `develop` mediante merge commit, no squash, conforme al flujo adoptado.
- Workflows de PR con permisos mínimos (`contents: read`), sin secretos ni escritura. `packages: write` limitado al job de publicación autorizado desde `main`. Validar la misma imagen que se publica; etiquetar por SHA completo y desplegar por digest inmutable, no `latest`. No exponer secretos en artefactos ni resultados de CI.
- Ansible, Kubernetes, CNPG y Argo CD se gestionan en el chat de infraestructura / `saas-infra`. Clinical no reanuda el Worker de Platform, cambia presupuestos de reintento ni modifica recursos conservados del laboratorio. No certificar despliegues por el mero éxito del build.

## 10. Protocolo obligatorio para agentes de desarrollo

1. Inspeccionar estado Git, rama, archivos existentes, dependencias y cambios locales. No sobrescribir trabajo ajeno ni asumir la existencia de `develop`; ante repositorio inicial o inaccesible, informar y pedir decisión sobre la acción administrativa necesaria.
2. Confirmar el incremento solicitado, alcance, exclusiones, fuentes y criterios de aceptación. Identificar discrepancias o contratos pendientes; no extender el alcance sin permiso.
3. Implementar únicamente lo autorizado, en rama de trabajo conforme al flujo aprobado. Mantener cambios pequeños y funcionales; no crear toda la arquitectura de negocio, persistencia y seguridad por adelantado.
4. Ejecutar las verificaciones acordadas, inspeccionar el diff y comprobar límites de dependencias, aislamiento, secretos y necesidad de cada paquete. Revisar asimismo las reglas de Clean Code de la sección 7 (complejidad, cohesión, acoplamiento, excepciones y logging) en los archivos nuevos o modificados antes de entregar el incremento.
5. Entregar lista exacta de archivos, resumen de cambios, comandos y resultados reales, riesgos, bloqueos, decisiones no tomadas y siguiente incremento sugerido. Incluir hallazgos de calidad, métodos que requieran justificación, manejo de fallos verificado, evidencia de logging seguro y cualquier comprobación no ejecutada. No presentar commits, PR, CI, publicación o despliegue como realizados sin evidencia.
6. Si una decisión pendiente bloquea una operación, detener esa parte y continuar solo trabajo independiente expresamente autorizado. No inventar contratos, permisos, excepciones, estados ni datos de prueba que oculten un defecto de seguridad.

La prioridad es materializar las funcionalidades clínicas autorizadas, sin reabrir incrementos cerrados salvo incompatibilidad concreta demostrada. Los nuevos cambios de esquema deben responder a necesidades funcionales reales. No ampliar infraestructura preventiva ni posponer indefinidamente la integración de contratos que ya tienen consumidores.

## 11. Referencias y decisiones vigentes

Consultar las versiones exactas de los contratos y verificar cambios posteriores antes de implementar dependencias. Las referencias históricas no prevalecen sobre precisiones posteriores aprobadas.

### Clinical

- CLINICAL-00: dirección arquitectónica COMPATIBLE CON PUNTUALIZACIONES.
- CLINICAL-02 y CLINICAL-02-QUALITY: dominio, persistencia multitenant, cifrado y reglas de ingeniería.
- CLINICAL-03 y CLINICAL-03-FIX: preparación segura e idempotente, TenantMetadata, TLS PostgreSQL VerifyFull y contrato Platform-Clinical v1.
- Consultar README.md, docs/architecture, docs/contracts y documentación de ingeniería existente.
- Las cifras y discrepancias históricas de documentación deben contrastarse con evidencias posteriores de CI y handoffs ratificados.

### Platform

- ADR-0002 y ADR-0003: multitenancy y topología de persistencia.
- PLAT-05A/05B/05C/05D: aprovisionamiento, preparación de servicios y activación.
- PC-D01 a PC-D12: coordinación de preparación Platform-Clinical.
- PLAT-07: planes, vigencia comercial y autorización efectiva mediante may_authenticate.
- Consultar el repositorio hermano saas-platform y sus contratos vigentes en modo lectura.

### Identity

- IDENTITY-SEC-01: contrato JWT RS256.
- IDENTITY-INT-01: IdentityDirectoryService, contexto organizacional vigente, vinculaciones efectivas y transporte TLS.
- Consultar el repositorio hermano saas-identity y su Protobuf canónico.
- No confundir el éxito de sus pruebas con integración operativa en Kubernetes.

### Alcance funcional

- Conservar los identificadores históricos de RF, RNF y CU.
- Catálogo funcional v0.4.2 y descripciones CU v0.1.1: referencias de conciliación, no autorización automática de todos sus detalles.
- Aplicar las precisiones posteriores ratificadas por el usuario.
- Los permisos, actores y casos excepcionales pendientes requieren decisión expresa antes de implementar la parte afectada.

### Infraestructura

- saas-infra es propietario de los manifiestos declarativos, configuración operativa, Ansible, K3s y Argo CD.
- Consultar sus contratos y handoffs sin modificar recursos ni repositorios ajenos.

## 12. Coordinación entre agentes y ejecución de incrementos

AGENTS.md es la fuente canónica de instrucciones de este repositorio.

CLAUDE.md importa AGENTS.md. GEMINI.md contiene una copia sincronizada de las instrucciones vigentes para Gemini. Mantener ambos documentos equivalentes y actualizar los dos cuando cambien las reglas del proyecto.

### 12.1. Organización del trabajo

- Respetar el alcance y criterios de aceptación autorizados por el usuario.
- Agrupar funcionalidades cohesionadas en incrementos integrales. No fragmentar artificialmente el trabajo en numerosos incrementos, PR o módulos.
- Mantener Clean Architecture ligera y Vertical Slices como organización interna, sin crear nuevas capas o microservicios por ritual.
- Utilizar checkpoints internos para verificar el progreso sin detenerse después de cada comprobación satisfactoria.
- Detener únicamente la parte afectada por bloqueos reales, riesgos de seguridad, contratos no ratificados o decisiones funcionales pendientes.
- No relajar seguridad, restricciones ni pruebas para alcanzar un resultado satisfactorio.

### 12.2. Implementación y auditoría

- Codex y Claude Code pueden asumir alternativamente el papel de implementador o auditor.
- El encargo concreto del usuario determina el papel del agente y las acciones autorizadas.
- Un agente auditor debe trabajar inicialmente en modo lectura y distinguir evidencia comprobada, hallazgos, hipótesis y limitaciones.
- No corregir silenciosamente los hallazgos durante una auditoría exclusivamente de lectura.
- No ejecutar dos agentes modificadores simultáneamente sobre el mismo árbol de trabajo.
- Comprobar el estado Git antes de modificar archivos y respetar cambios realizados por otros agentes.
- No utilizar reset destructivo, force push, limpieza indiscriminada ni sobrescritura de trabajo ajeno.
- No iniciar nuevos incrementos, modificar repositorios hermanos, efectuar push, crear PR, mergear o desplegar sin autorización expresa.

### 12.3. Evidencias y handoff

Cada entrega debe registrar:

1. Alcance implementado y exclusiones.
2. Rama, commit base, HEAD y estado del árbol.
3. Archivos modificados y decisiones de diseño.
4. Contratos consumidos y producidos, con versiones y huellas cuando corresponda.
5. Resultados reales de compilación, pruebas, Docker y verificaciones ejecutadas.
6. Revisión de complejidad ciclomática, cohesión, acoplamiento y mantenibilidad.
7. Evidencias de manejo de excepciones, cancelación, atomicidad y logging seguro.
8. Hallazgos, limitaciones, riesgos y comprobaciones no realizadas.
9. Handoff para el siguiente agente o consumidor.

No inventar evidencias, métricas, resultados de CI, commits ni garantías de seguridad.

Un resultado local satisfactorio no equivale a aprobación de merge, publicación GHCR ni despliegue operativo.
