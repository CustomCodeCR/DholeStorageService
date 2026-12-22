## [3.3.0] - 2026-12-22 (candidato)

- Ampliación documental coordinada: contacto Shipper, formatos protegidos sin visor y comentarios por archivo y versión. CI y staging pendientes.

## [3.2.1] - 2026-12-22

- Validate protected image content through bounded native decoding before persisting unchanged originals. CI and staging pending.

## [3.2.0] - 2026-12-20

- Acredita la identidad de versión física inmutable y SHA-256 de archivos protegidos de Operations para contratos documentales.

## [3.0.5] - 2026-12-16

## [3.1.0] - 2026-12-19

- Protect Operations document uploads with canonical format detection, local antimalware scanning and fail-closed readiness.
- Provide authorized inert previews of PDF, supported images and modern Office files; retain original downloads and immutable physical versions.
- Return authenticated uploader and persisted creation timestamp in protected document metadata.

- Enable the existing delegated protected Operations document routes in production compose; retain case-level authorization. CI and staging pending.

## [3.0.4] - 2026-12-15

- Align component and native build metadata with coordinated Dhole 7.9.5 recovery; preserve existing application behavior and require CI/staging before production promotion.

## [3.0.3] - 2026-12-14

- Add functional worker readiness from real outbox processing cycles and existing native health checks; publish a bounded local snapshot without exposing network ports. CI and staging pending.

## [3.0.2] - 2026-12-13

- Align HTTP/1 and HTTP/2 request header limits with the bounded 128 KiB granular JWT budget used by Gateway and Auth. Retain all existing authorization, realtime and request body limits. CI/staging pending.

## [3.0.1] - 2026-12-13 (reconciliation candidate)

- Preserve master-only exact image deployment, checksum verification, host lease, branch protection and deployment SLO; retain candidate compose preflight lease check, historical metadataJson alias and legacy JSON compatibility. Granular permissions unchanged; CI and staging pending.

## [3.0.0] - 2026-12-13 (breaking candidate batch 74)

- Require an independent machine-only credential for environment reseed, reject shared legacy keys and mixed human credentials, use fixed-time digest comparison. Preserve initialization and response contracts. Coordinated Auth secret provisioning and staging required; no production deployment.

## [2.3.0] - 2026-12-13 (candidate batch 70)

- Require individual upload, download and marketing upload permissions. General upload/download also support dedicated, separately configured DataExtraction service credentials, restricted to its three known reference types. Reject missing, mixed or invalid credentials. Protected Operations documents remain excluded. Coordinate caller deployment and provision separate secrets before staging; other consumers and internal reseed require review.

## [2.2.0] - 2026-12-13 (candidate batch 67)

- Require three independent endpoint scopes for protected Operations document upload, registration metadata and download. Retain delegated stage, note, inventory and receipt ACLs, upload idempotency, content validation and no-store headers. Coordinated Auth/Operations/Web validation required before staging.

## [2.1.0] - 2026-12-12 (partial candidate; not deployable)

- Batch 39: add a dedicated Storage route inventory machine capability to the existing unreleased breaking 2.x candidate. Reject legacy, wildcard-only, conflicting subject, session and impersonation credentials. Require endpoint authentication explicitly. Coordinate Gateway rollout; preserve protected document ACLs, file and provider scopes, service contracts and realtime.

## [2.0.0] - 2026-12-12 (partial candidate; not deployable)

- Separate 12 previously scope-protected Storage REST endpoints, including independent list, summary, detail, entity lookup, version upload/activation and provider operations. Preserve existing routes, protected Operations document ACL, and event contracts. Anonymous-capable upload/download, marketing and internal reseed require coordinated service-identity review before integration. Auth grant migration and Web checks required.

## [1.7.5] - 2026-12-09

- PATCH: Carga protegida bajo estrategia de reintentos Npgsql; conserva identidad en reintentos. CI y staging pendientes.

## [1.7.4] - 2026-12-09

- PATCH: las cargas documentales protegidas de Operaciones usan una identidad independiente por solicitud, etapa y usuario, incluso con nombre y SHA-256 iguales. Reintentos con el mismo ID son idempotentes; preserva originales, ACL, referencias, Outbox y deduplicación de otros servicios. Regresión PostgreSQL de cargas simultáneas y descarga; CI/staging pendientes.

### Historical master 1.7.4 — 2026-12-01 (separate published production history)

- Selectively backport hosted exact-image builds, verified artifact download with retry, host lease, dedicated runner and SLO telemetry. Preserve master business baseline and runtime gates.

## [1.7.3] - 2026-12-01

- Offload staging image builds to GitHub-hosted CI, verify exact commit artifacts and retain existing host lease and runtime validation. Candidate only; production unchanged.

## [1.7.2] - 2026-12-01

- Route deployment jobs to the dedicated staging/production runner pools; hold a shared host deployment lease and preserve Docker build cache by removing per-deploy image pruning. Existing runtime, migrations, health and realtime contracts remain unchanged.

## [1.7.1] - 2026-12-01

- Use persistent local base-image and BuildKit cache on automatic staging deployments; refresh upstream base images on manual runs. Bound infrastructure clone and pre-deployment image builds, preserve existing health and migration checks, and record end-to-end 300-second SLO including runner queue when available.

## [1.7.0] - 2026-12-01

- Admite PDF, PNG, JPEG, GIF y WebP en el registro protegido de Operations, validando extensión, MIME y firma; mantiene autorización por expediente y descarga segura. SVG y formatos activos excluidos.

## [1.6.1] - 2026-12-01

- Despliegue de Storage staging: consume infraestructura develop y habilita el acceso a documentos de Operations únicamente en el entorno aislado mediante override de staging; producción sin cambios.

## [1.6.0] - 2026-11-28 (unpublished candidate)

- Add isolated stage-owned document namespace and delegated authorization; disabled by default. Legacy access remediation pending.
- QA, tag verification, staging and scope acceptance pending; production not authorized.

## [1.5.0] - 2026-11-14 (API Manager discovery)

- MINOR: rutas HTTP de Storage disponibles al catálogo administrativo de APIs con autenticación; no altera el acceso a archivos.
- Global Dhole 1.56.0, mantiene compatibilidad REST y realtime.

# Changelog

## [1.4.0] - 2026-11-09 (NotificationsHub universal realtime pilot; candidate)

- MINOR: Retain existing service-owned domain mutation, REST permission and Outbox contracts while moving universal realtime fanout to NotificationsHub.
- Ecosystem candidate 1.14.0 / 16 Dhole repositories, release `rt-20261107-01` in isolated branch `feature/rt-notificationshub-20261109-01`.
- Staging deployment, operational audit and final integration remain pending. Production flags OFF.


## [1.3.6] - 2026-11-08 (Dhole realtime coordinated hardening)

- PATCH 1.13.15 ecosystem release alignment with F2/F6 AOF read-only checks and F10 branch-preservation fix. Service candidate unchanged; realtime flags OFF and gates F6–F10 not formally approved.



## [1.3.5] - 2026-11-08 (F9 review candidate)

- PATCH SemVer global 1.13.14 para excepción F3 en revisión de F9. Mantiene gates formales, flags OFF y prohibición de despliegue hasta verificar staging y durabilidad.



## [1.3.4] - 2026-11-08 (candidato F3)

- Sincronización PATCH de la versión global 1.13.13 correspondiente al ensayo WSS/Traefik de DholeApiGateway; sin nuevas modificaciones funcionales ni despliegue.



## [1.3.3] - 2026-11-08 (F6/F9 staging-audit candidate)

- Sincroniza Dhole Realtime `rt-20261107-01` a versión global `1.13.12` tras incorporar auditoría real de persistencia en staging. PATCH 1.3.2 → 1.3.3; no modifica rutas, eventos, datos, contratos REST ni flags. No se fusiona hasta completar gates formales.



## [1.3.2] - 2026-11-08 (candidato F9, sin publicar)

- Sincroniza release global `rt-20261107-01` a `1.13.11` tras resolver los hallazgos de CI de Config, Reports y Gateway. Bump PATCH de DholeStorageService `1.3.1` a `1.3.2`, sin modificar REST, eventos, precios ni datos; flags realtime OFF y PR F9 aún DRAFT.



## [1.3.1] - 2026-11-08 (candidato F9, sin publicación)

- Sincroniza metadatos de versión global del batch Dhole Realtime `rt-20261107-01` a `1.13.10`; actualización PATCH independiente de DholeStorageService `1.3.0` → `1.3.1`. No cambia contratos REST, datos, lógica de negocio ni flags; requiere gates F0–F8 y CI de SHA final antes de merge.



## [1.3.0] - 2026-11-08 (candidato F6.07 no liberado)

- F6.07: captura transaccional de cambios de archivos, versiones y referencias dentro del Outbox existente de Storage, sin revelar contenido, rutas internas, nombre de archivo, checksum ni credenciales.
- El worker publica en `dhole.storage.realtime.v1` independientemente de eventos comerciales; REST autorizado sigue siendo la fuente de los datos.
- Flags OFF por defecto, pruebas de contrato y versionado candidato del componente 1.2.2 → 1.3.0, global 1.13.0. Sin merges a targets ni deploy.


## [1.2.3] - 2026-11-18

- PATCH DH-20261118-SRM-ATTACHMENT-METADATA-240: `FileDto` expone `metadataJson` para visualizar la descripción y vigencia de adjuntos SRM sin perder la propiedad histórica `metadatJson`.
- Almacenamiento de archivos y metadatos sin migración, compatible con adjuntos previos; acompañamiento de DholeWeb 1.83.2, ecosistema objetivo 1.87.5.

## [1.2.2] - 2026-11-05

- Tolera fallos transitorios de DNS durante la clonación de DholeSystem mediante reintentos acotados en staging y producción.


### Notas conservadas de master


- Retries DholeSystem clone on transient GitHub DNS failures in staging and production.



## [1.2.1] - 2026-11-05

- Consolida SemVer por componente y despliegues automáticos a staging/producción por push.
- Sincroniza versión nativa y manifiesto del release global Dhole.


### Notas conservadas de master


- Actualiza versión SemVer del componente y metadatos del ecosistema Dhole 1.3.1.
- Garantiza despliegues por push en master/develop y preserva las comprobaciones CI.


## [1.2.0] - 2026-11-05

- Incorporates universal Dhole SemVer policy with GitHub Actions checks.
- Synchronizes service assembly metadata with the ecosystem version.
- Adds permanent Codex instructions and coordinated release requirements.
