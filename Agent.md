# Agent.md — dSecure working guide and living registry

This file is the single index of **what exists in dSecure and where**, plus the rules for changing it.
It is read at the start of every task and **updated at the end of every task**.

---------------------------------------------------------------------------------------------------

## 1. The documentation rule (mandatory)

> **Any new or changed feature, plan, page, route, controller/endpoint, entity/table, migration, background
> service, setting, package, script or test MUST be recorded in this file in the same change that makes it.**
> A task is not finished until Agent.md matches the code.

Where each kind of change is recorded:

| You added / changed… | Update in this file |
|---|---|
| API controller, endpoint, auth policy | §5.1 Backend endpoints |
| Entity, table, index, enum, migration | §5.2 Data model + §5.3 Migrations |
| Background service / worker | §5.4 Background services |
| Web page, route, nav item, shared component, store | §5.5 Frontend |
| Config key / env var / appsettings | §5.6 Configuration |
| Test class or notable test | §5.7 Tests |
| New package or tool (and why that version) | §5.8 Packages |
| Script, sample app, Docker/nginx change | §5.9 Scripts, samples, infrastructure |
| A plan or proposal (before building) | §6 Plans |
| A limitation you knowingly left | §7 Known gaps |
| **Every task, always** | §8 Changelog (one dated line) |

Rules for the entries themselves:
1. Say what the code does **now**. If behaviour changes, edit the old entry; do not leave stale claims.
2. Give the real file path (and, for endpoints, the method and route). Don't invent; read the code.
3. Never put secrets, real API keys, passwords or personal data in this file.
4. Keep entries to one line where possible. Long explanations belong in `docs/ARCHITECTURE.md`; this file links, it doesn't duplicate.
5. If a change touches behaviour described in `README.md`, `docs/ARCHITECTURE.md` or `DEVELOPMENT_STATUS.md`, update those too.
6. Removing something? Delete its entry here and add a changelog line saying it was removed.

Quick self-check before saying "done": *Could a new engineer find everything I just built by reading only Agent.md?*

---------------------------------------------------------------------------------------------------

## 2. What dSecure is

A Datadog-inspired observability platform: ingest **logs, metrics and traces** from any service (custom API
key + standard OpenTelemetry/OTLP), explore them in a web UI, and get **alerts, notifications and incidents**.

Chunks delivered: **1** accounts/apps/API keys/logs · **2** OTLP, traces, metrics ·
**3** alert rules, notification channels, incidents · **Account management** password recovery, MFA, org/team/roles, invitations, sessions, audit log · **APM** services, requests, errors, slow transactions, database, external services, service map, code insights (derived from spans/logs, no new tables). **Super admin portal** platform operator console (customers, suspension, limits, impersonation, usage, health, maintenance, announcements, platform audit). **Infrastructure monitoring** a cross-platform host agent (Windows/Linux) reports CPU, memory, disk, network, processes, services, availability probes and Docker containers; a cluster collector reports Kubernetes; `/infrastructure` dashboard, host/container/service/cluster views, host alerts. **Plans (SaaS access)** every organization has a plan (14-day trial for new sign-ups, then Starter/Team/Business assigned by a super admin); no valid plan = locked (402 / API keys refused); the agent is a prebuilt download so no source code is handed out. **Security monitoring** built-in detection rules over incoming logs, traces and host reports (brute force, injection, XSS, malicious requests, privilege escalation, malware/ransomware indicators, leaked secrets, IP reputation from block lists), a `/security` timeline and a security alert signal. **Web app identity** logo, favicon, touch icons and web manifest (installable). **Uptime monitoring** (HTTP/TCP/ping/DNS, certificates), **vulnerabilities** (dependency files against OSV, exposed ports, website configuration), **custom dashboards**, **reports** (view/CSV/print, scheduled email), **AI assistant** (opt-in, Claude API), **email alert channel, alert suppression/escalation/baseline, incident assignment**, **support requests** and **invoices**. Next proposed: Chunk 4 (see §6).

## 3. Architecture in brief

Modular monolith, .NET 10 + PostgreSQL, React SPA.

| Project | Role |
|---|---|
| `Backend/dSecure.Domain` | Entities, enums, store abstractions (`ILogStore`, `ITraceStore`, `IMetricStore`). No dependencies. |
| `Backend/dSecure.Infrastructure` | EF Core `AppDbContext`, PostgreSQL stores, migrations, Data Protection key ring. |
| `Backend/dSecure.API` | Controllers, auth (JWT + API key), OTLP receiver, alerting engine, `Program.cs`. |
| `Frontend/` | React 19 + TypeScript + Vite + Tailwind v4, TanStack Query, Zustand, axios. |
| `Agent/dSecure.Agent` | The host agent (.NET worker, runs as a console app, Windows service or systemd unit; also the in-cluster Kubernetes collector). Shares report shapes with `dSecure.Domain`. |
| `Tests/dSecure.IntegrationTests` | xUnit tests against a throwaway real PostgreSQL database. |

User-facing usage: `Frontend/src/content/USER_GUIDE.md` (end users; also the in-app `/help` page, so update it with every user-visible change), `README.md` (developers/operators). Manual acceptance tests for every feature: `docs/TEST_SCENARIOS.md` (includes the test-data script).

## 4. Working rules

### 4.1 Commands
```bash
# dev DB = remote PostgreSQL `nexmonitor_dev`; host/user/password come from `.env` (DB_*), read by the API in Development. No Docker needed
dotnet build dSecure.sln                   # must be 0 errors, 0 warnings
dotnet test                                   # integration tests (needs a Postgres where the role has CREATEDB: defaults to local `localhost:5432` role `dsecure`; override with `DSECURE_TEST_PG`; creates/drops its own DB)
cd Frontend && npm run build && npm test           # typecheck + bundle, then vitest
dotnet ef migrations add <Name> -p Backend/dSecure.Infrastructure -s Backend/dSecure.API -o Migrations
docker compose --profile full up --build -d   # optional: postgres + api + web (nginx), all in Docker
```
`dotnet ef` at design time needs `ConnectionStrings__Postgres`, `Jwt__Key` and `App__PublicUrl` set in the environment.

### 4.2 Ports and local quirks
| What | Port |
|---|---|
| API (dev) | 5157 |
| Web (Vite dev) | 3000 (proxies `/api` and `/v1` to the API; override with `API_TARGET`) |
| Postgres (dev) | remote server from `.env` (`DB_HOST`/`DB_PORT`). Local PG 17 = 5432, PG 16 = 5436 (used by tests); Docker compose postgres maps 5433, unused for dev |
| Docker web (nginx) | 8088 |
| Sample service | 6200 |

- Windows reserves TCP ranges (e.g. 5169–5268, 5437–5536). Pick ports outside them.
- A running API locks `bin/`. Build/test into a separate folder: `export ArtifactsPath="<path>/.artifacts"` (git-ignored). `dotnet run --no-build` must use the same variable.
- Restoring a file after a temporary edit keeps its old timestamp and MSBuild may skip it: `touch` it before rebuilding.
- If Vite refuses to start because of a command lock from another instance, start a second one with `--bypass-lock`.
- Stop only processes you started, by PID or port. Never kill the user's own API/Vite.

### 4.3 Security and design rules (non-negotiable)
- **Tenant isolation:** the organization comes only from the validated token or API key, never from the client. Every query is scoped by `OrganizationId`; cross-org access returns **404**.
- **Auth:** fallback policy requires authentication, so anonymous endpoints need explicit `[AllowAnonymous]`. Writes use `[Authorize(Policy = Policies.CanWrite)]` (Owner/Administrator/Developer); Viewers read only. Ingestion uses `X-API-Key`, user endpoints use JWT; the two are not interchangeable.
- **Secrets:** API keys are stored as SHA-256 and shown once. Notification-channel URLs are encrypted (Data Protection) and never returned. No secrets in code, config files, logs or this file. `.env` is git-ignored.
- **Enums are persisted as text** (renaming a member breaks stored rows). Identifiers (statuses, policies, header names) are constants/enums, not repeated string literals.
- **Validate at the boundary** (type, length, range, ownership of referenced ids). Every external call has a timeout. Never swallow errors: record and log them.
- **Outbound webhooks** go only through `OutboundPolicy.CreateHandler` (SSRF guard). Never send user-supplied URLs with a plain `HttpClient`.
- **Tests:** write the fewest that pay. One test per *hard behaviour* (access, tenancy, data loss, sends, money). No tests for UI, wording, mapping or plumbing. Prove a hard test by removing its line and seeing it fail.
- **Git:** do not commit unless asked. Commit messages end with `Co-Authored-By: Claude Sonnet 5.5 <noreply@anthropic.com>`.
- **Before "done":** build has 0 warnings, the relevant tests pass, the behaviour was checked on the real path, **and Agent.md is updated**.

---------------------------------------------------------------------------------------------------

## 5. Registry (keep current)

### 5.1 Backend endpoints  (`Backend/dSecure.API/Controllers`)
Auth column: **J** = user JWT, **K** = `X-API-Key`, **J+W** = JWT with `CanWrite` (Developer+), **J+A** = JWT with `CanAdminister` (Administrator/Owner), **–** = anonymous. On every JWT request the role comes from the current `organization_members` row (not the token), so removals and role changes apply immediately; revoked *sessions* stop renewing but their access token lives ≤15 min.

| Controller | Method & route | Auth | Purpose |
|---|---|---|---|
| `AuthController` | `POST /api/auth/register` · `verify-email` · `resend-verification` · `login` · `refresh` · `logout`, `GET /api/auth/me` | – / cookie / J | accounts, 15-min JWT + rotating refresh cookie. Register queues a verification email and issues **no session**; login returns 403 `code: email_not_verified` until `verify-email` succeeds (24 h single-use token, hash stored); `resend-verification` always 202 (60 s cooldown, older links invalidated) |
| `PasswordController` | `POST /api/auth/forgot-password` · `reset-password` (–), `POST /api/auth/change-password` (J) | – / J | emailed single-use reset link (always 202; 60 s cooldown); reset and change both end sessions (reset: all, change: all but current) |
| `MfaController` | `POST /api/auth/mfa/setup` · `enable` · `disable` | J | TOTP enrolment (secret encrypted at rest), returns 10 one-time recovery codes on enable; disable needs password + code. Login with MFA on needs `mfaCode` (401 `code`: `mfa_required`/`mfa_invalid`/`mfa_locked`) |
| `SessionsController` | `GET /api/auth/sessions`, `DELETE …/{id}`, `POST …/revoke-others` | J | own sessions only (id = refresh-token family); others' ids give 404 |
| `OrganizationsController` | `GET/POST /api/organizations`, `GET /api/organization`, `PUT /api/organization`, `PUT /api/organization/log-retention` (J+A: days 1..`Retention:MaxLogDays` or the organization's own ceiling set by a super admin, null = default, audited), `POST /api/auth/switch-organization` | J (PUT: J+A) | my orgs, create (≤10 per user, caller = Owner), rename, move the session to another org I belong to |
| `MembersController` | `GET /api/members`, `PUT …/{userId}/role`, `DELETE …/{userId}` | J (writes J+A) | roles via `RolePolicy`; own role can't be changed; last owner can't be demoted/removed (org row lock); removal ends their sessions in this org |
| `InvitationsController` | `GET/POST /api/invitations`, `DELETE …/{id}` (J+A); `GET …/preview?token=` · `POST …/accept-new-account` (–); `POST …/accept` (J) | mixed | emailed one-time invitation; existing account must be signed in as the invited address; new account is created verified |
| `AuditLogController` | `GET /api/audit-logs?action=&before=&limit=` | J+A | org's append-only audit trail (exact action or `prefix.`), cursor paging |
| `ApplicationsController` | `GET/POST /api/applications`, `GET/PUT/DELETE /api/applications/{id}` | J (writes J+W) | applications ("projects"); PUT edits details and moves between environments; delete = archive + revoke keys |
| `ApiKeysController` | `GET/POST /api/applications/{id}/api-keys`, `DELETE …/{keyId}` | J (writes J+W) | API keys; secret only in the POST response |
| `IngestController` | `POST /api/ingest/logs` | K | JSON log batch (≤1000 / 2 MB), 202 after durable write |
| `OtlpController` | `POST /v1/traces` · `/v1/metrics` · `/v1/logs` | K | OTLP/HTTP **protobuf** only, gzip ok, ≤4 MB |
| `LogsController` | `GET /api/logs`, `GET /api/logs/stats`, `GET /api/logs/facets`, `GET /api/logs/export` | J | search; analytics (volume by level over time, level totals, top services, top warning/error patterns from the newest 5,000); filter values; CSV/NDJSON download (≤ `Logs:MaxExportRows`, header `X-Export-Truncated`, audited as `logs.exported`). Shared filters `applicationId, levels, search, service, environment, host, traceId, from, to`; all go through one `PostgresLogStore.Filtered` so list/stats/export cannot disagree. CSV cells starting `= + - @` get a leading `'` (formula injection) |
| `AdminCustomersController` | `GET /api/admin/organizations` · `…/{id}`, `POST …/{id}/suspend` · `unsuspend`, `PUT …/{id}/limits`; `GET /api/admin/users` · `…/{id}`, `POST …/{id}/disable` · `enable` · `revoke-sessions` · `impersonate`, `PUT …/{id}/verification` · `…/{id}/password` | **SA** | cross-organization customer management. **SA** = `Policies.SuperAdmin`: the user's `IsSuperAdmin` flag (read from the DB every request) and, when `SuperAdmin:RequireMfa`, MFA enabled; never granted to a support session. Suspend/disable need a reason (≥5 chars), impersonate ≥10, password reset needs a password plus a reason (≥5 chars); super admin accounts cannot be disabled/impersonated/password-reset here; every change is a `platform_audit_log` row in the same transaction. Password reset signs the user out everywhere. Impersonation returns a read-only access token (claim `imp`, `SuperAdmin:ImpersonationMinutes`, no refresh cookie) and also writes `support.impersonation` to the customer organization's audit log |
| `AdminPlatformController` | `GET /api/admin/overview` · `usage?hours=` · `system` · `audit?action=&organizationId=&before=&limit=`; `PUT /api/admin/maintenance`; `GET/POST /api/admin/announcements`, `DELETE …/{id}` (archive) | **SA** | platform analytics (customers, signups, ingestion by hour, incidents), per-organization row counts + table/database sizes, health (DB ping, SMTP, workers, queues), maintenance mode, announcements, platform audit with cursor paging |
| `BillingController` | `GET /api/billing` | J | the caller's plan, status (`Trial`/`Active`/`Expired`), end date, days left, effective limits, usage (members/applications/hosts), plans for sale, `contactUrl`. Stays reachable when the plan has expired |
| `AdminCustomersController` (plan) | `PUT /api/admin/organizations/{id}/plan` `{plan, days? \| endsAt?, note?}` | **SA** | assign/extend/end a plan (`Trial`/`Starter`/`Team`/`Business`; `Internal` only for the platform org; trial needs an end; no end = paid until changed). Audited in both the platform and the organization audit log (`org.plan_changed`). Org list/detail DTOs carry `plan`, `planEndsAt` |
| `AnnouncementsController` | `GET /api/announcements` | J | active announcements for the banner |
| `AdminMeController` | `GET /api/admin/me` | J | `isSuperAdmin`, `mfaEnabled`, `mfaRequired`, `allowed` (so the UI can ask for MFA) |
| `ApmController` | `GET /api/apm/services` · `series` · `endpoints` · `slow-transactions` · `errors` · `database` · `external` · `code` · `service-map` | J | read-only APM derived from spans (+ log exceptions). Shared params `applicationId, service, from, to` (default last hour, max 31 days; `service-map` ignores `service`); `endpoints/database/external` take `sort=TotalTime\|Calls\|AvgLatency\|P95\|Errors`, `slow-transactions` takes `minDurationMs`, `errors` takes `recent`, all lists `limit` ≤ 200 |
| `TracesController` | `GET /api/traces`, `GET /api/traces/{traceId}` | J | trace search, span tree |
| `MetricsController` | `GET /api/metrics/names`, `GET /api/metrics/query` | J | metric names, bucketed series |
| `AlertRulesController` | `GET/POST /api/alert-rules`, `GET/PUT/DELETE /api/alert-rules/{id}`, `GET /api/alert-events` | J (writes J+W) | alert rules and fired/resolved history. Signals: `LogCount`, `Metric`, `TraceErrors`, `TraceLatency`, **`HostMetric`** (`metricName` cpu\|memory\|swap\|disk\|load, Avg/Max over every host's readings in the window) and **`HostsDown`** (number of hosts silent longer than the window; hosts first seen inside the window are not counted) |
| `InfraIngestController` | `POST /api/ingest/infra` (host report, ≤2 MB), `POST /api/ingest/kubernetes` (cluster report, ≤4 MB) | K | from the host agent. Organization/application come from the key; numbers are clamped and lists capped (disks 64, interfaces 32, processes 50, services 300, checks 100, containers 500, pods 6000); an older report (agent catching up) adds history but never overwrites the latest reading; first-report races hit the unique index and re-read; a new host beyond the plan's host limit gets 409 (existing hosts keep reporting) |
| `InfraController` | `GET /api/infra/overview` · `hosts` · `hosts/{id}` · `hosts/{id}/series?from&to&bucketSeconds` · `containers` · `services` · `kubernetes/clusters` · `kubernetes/clusters/{id}`; `DELETE /api/infra/hosts/{id}` · `kubernetes/clusters/{id}` | J (deletes J+W) | infrastructure views (all take optional `applicationId`; hosts take `search, status, platform, sort`; containers `state, search`). Other organizations' ids give 404. Deleting a host removes its history and is audited (`infra.host_removed` / `infra.cluster_removed`) |
| `NotificationChannelsController` | `GET/POST /api/notification-channels`, `DELETE …/{id}`, `POST …/{id}/test` | J (writes J+W) | Webhook/Slack/Teams channels |
| `IncidentsController` | `GET /api/incidents`, `GET …/{id}`, `POST …/{id}/acknowledge`, `POST …/{id}/resolve` | J (writes J+W) | incidents |
| `SecurityController` | `GET /api/security/overview` · `events?hours&category&severity&status&ip&applicationId&includeInfo&page`, `POST …/events/{id}/status`, `GET/POST /api/security/indicators`, `DELETE …/{id}` | J (writes J+W) | security events and the organization's own block list (IP/CIDR no wider than /8, or process name; ≤1000). Another organization's ids give 404; status and list changes are audited |
| `MonitorsController` | `GET/POST /api/monitors`, `PUT/DELETE …/{id}`, `POST …/{id}/check`, `GET …/{id}/results?hours=` | J (writes J+W) | uptime monitors (≤20 per organization): `Http`/`Tcp`/`Ping`/`Dns`, interval 60..3600 s, failure threshold 1..10; private addresses refused |
| `VulnerabilitiesController` | `GET /api/vulnerabilities/overview` · `findings?status&source&severity&page`, `POST …/findings/{id}/status` (Open\|Ignored), `GET/POST …/manifests`, `DELETE …/manifests/{id}`; `POST /api/ingest/dependencies` | J (writes J+W); ingest **K** | findings and dependency files (package-lock.json, packages.lock.json, .csproj, requirements*.txt, composer.lock; ≤100 files per organization, ≤2000 packages each) |
| `DashboardsController` | `GET/POST /api/dashboards`, `PUT/DELETE …/{id}` | J (writes J+W) | private or shared dashboards, ≤20 widgets; the browser fetches widget data from the existing APIs |
| `ReportsController` | `GET /api/reports/{type}?days=1..31`, `GET/POST /api/reports/schedules`, `DELETE …/{id}` | J (schedules J+A) | Performance, Infrastructure, Security, Incidents, Usage; schedules email members only |
| `AiController` | `GET /api/ai`, `PUT /api/ai` `{enabled}`, `POST /api/ai/ask` `{question, hours, incidentId?, securityEventId?, traceId?}` | J (PUT J+A) | assistant: 409 unless a server key exists and the organization opted in; 502 on model failure; rate limit `ai` |
| `SupportController` | `GET/POST /api/support/tickets`, `GET …/{id}`, `POST …/{id}/reply`; `GET /api/admin/tickets`, `GET …/{id}`, `POST …/{id}/reply` | J (any member) / **SA** | support requests (≤20 open per organization); staff replies are emailed to the creator; reachable when suspended or plan expired |
| `InvoicesController` | `GET /api/billing/invoices`; `GET /api/admin/invoices`, `POST /api/admin/organizations/{id}/invoices`, `PUT /api/admin/invoices/{id}/status` | J+A / **SA** | manual invoicing and revenue per currency; audited; an organization with invoices cannot be deleted |
| `IncidentsController` (workflow) | `POST /api/incidents/{id}/investigate` · `close` (only after resolved), `PUT …/{id}/assignee` `{userId}` | J+W | assignee must be a member and is emailed; audited. Statuses: Open, Acknowledged, Investigating, Resolved, Closed |
| (minimal) | `GET /health` | – | health check incl. Postgres |

DTOs/requests live in `Backend/dSecure.API/Contracts/Contracts.cs` (and small records beside `TracesController`).

### 5.2 Data model  (`Backend/dSecure.Domain`, mapped in `AppDbContext`)
| Table | Entity (file) | Notes |
|---|---|---|
| `organizations`, `users`, `organization_members`, `refresh_tokens` | `Entities.cs` | `organizations.LogRetentionDays` null = server default; `organizations` also `IsPlatform` (the operator's own org, excluded from customer counts), `SuspendedAt/SuspendedReason`, super-admin limits `MaxMembers`, `MaxApplications`, `LogRetentionMaxDays` (null = none); `organizations` also `Plan` (text enum `PlanTier`: Trial/Starter/Team/Business/Internal) and `PlanEndsAt` (null = no end; expired = no valid plan); `users` also `IsSuperAdmin`, `DisabledAt/DisabledReason`; roles Viewer<Developer<Administrator<Owner; `users.EmailVerifiedAt` null = cannot sign in |
| `email_verification_tokens` | `EmailVerificationToken` (`Email.cs`) | token hash, expiry, `UsedAt` (consumed or superseded) |
| `password_reset_tokens` | `PasswordResetToken` (`Email.cs`) | token hash, expiry, `UsedAt` |
| `mfa_recovery_codes` | `MfaRecoveryCode` (`Accounts.cs`) | SHA-256 of each code, `UsedAt`; `users` also holds `MfaSecretProtected` (Data Protection), `MfaEnabledAt`, `MfaLastUsedStep` (replay guard), `MfaFailedAttempts`, `MfaLockedUntil` |
| `invitations` | `Invitation` (`Accounts.cs`) | org, email, role, token hash, expiry, `AcceptedAt`/`RevokedAt` |
| `audit_log` | `AuditLogEntry` (`Accounts.cs`) | org, actor id+email, `Action` (constants in `AuditActions`), target, detail, IP; written in the same transaction as the change; no edit/delete path |
| `email_messages` | `EmailMessage` (`Email.cs`) | email outbox: Pending/Sent/Failed, attempts, backoff, `ExpiresAt`; bodies cleared once sent/failed |
| `applications`, `api_keys` | `Entities.cs` | unique name per org+environment; key hash only |
| `logs` | `LogEntry` (`Entities.cs`) | level stored as int; indexed by org/time/app/trace |
| `spans` | `SpanRecord` (`Telemetry.cs`) | OTLP spans; status 2 = error |
| `metric_points` | `MetricPoint` (`Telemetry.cs`) | Gauge / Counter (cumulative) / Histogram (mean) |
| `notification_channels` | `NotificationChannel` (`Alerting.cs`) | URL encrypted; `UrlHint` = host only |
| `security_events` | `SecurityEvent` (`SecurityMonitoring.cs`) | one finding, merged by (organization, fingerprint) with `Count`; category, severity and status as text; evidence masked and cut to 500 chars |
| `threat_indicators` | `ThreatIndicator` (`SecurityMonitoring.cs`) | organization's own entries, or `OrganizationId` null = downloaded public feed |
| `monitors`, `monitor_results` | `UptimeMonitor`, `MonitorResult` (`Monitoring.cs`) | current status on the monitor; one result per check, pruned after `Monitoring:RetentionDays` |
| `vulnerability_findings`, `dependency_manifests` | `VulnerabilityFinding`, `DependencyManifest` (`Vulnerabilities.cs`) | source Dependency/Host/Endpoint; Open/Ignored/Resolved; merged by fingerprint so a later check resolves what disappeared |
| `dashboards`, `report_schedules`, `support_tickets`, `ticket_messages`, `invoices` | `Workspace.cs` | widgets as JSON; schedules hold member emails; `organizations.AiEnabled` is the assistant opt-in |
| `alert_rules` | `AlertRule` (`Alerting.cs`) | signal, comparison, threshold, window, state, `ChannelIds` (uuid[]) |
| `alert_events` | `AlertEvent` (`Alerting.cs`) | Fired/Resolved transition **and** notification outbox |
| `incidents` | `Incident` (`Alerting.cs`) | Open → Acknowledged → Resolved |
| `platform_audit_log` | `PlatformAuditEntry` (`Admin.cs`) | append-only record of super admin actions (actor, `Action` from `PlatformActions`, target, optional organization, detail, IP); written in the same transaction as the change |
| `platform_settings` | `PlatformSettings` (`Admin.cs`) | single row (check constraint `Id = 1`): `MaintenanceMode`, message, who/when |
| `announcements` | `Announcement` (`Admin.cs`) | title, body, severity (text), start/end, archived |
| `infra_hosts` | `InfraHost` (`Infra.cs`) | one row per organization + application + host name; latest reading as columns (CPU/memory/swap/disk-max %, network B/s, load, uptime, processes) and the rest of the latest report (disks, interfaces, top processes, services, checks, Docker containers) in `SnapshotJson` (jsonb, a `HostSnapshot`). Status is computed: **up** if the last report is within max(90 s, 3 × `IntervalSeconds`), else **down** |
| `infra_samples` | `InfraSample` (`Infra.cs`) | one numeric reading per report (CPU, memory, swap, disk max, network, load, processes) for charts, alert windows and uptime %; pruned after `Retention:InfraSampleDays` |
| `kubernetes_clusters` | `KubernetesCluster` (`Infra.cs`) | latest snapshot only (`KubernetesSnapshot` jsonb: nodes, pods, workloads) + counters; **stale** after the same grace rule |
| `DataProtectionKeys` | EF Data Protection | key ring for encrypting channel URLs |

Stores: `PostgresLogStore`, `PostgresTraceStore`, `PostgresMetricStore`, `PostgresApmStore` in `Backend/dSecure.Infrastructure`. **APM adds no tables**: `IApmStore` (`Domain/Apm.cs`) is computed on the fly by `PostgresApmStore` from `spans` (and `logs` for exceptions) with raw SQL that starts from one tenant-scoped CTE. A *request* = entry span (kind server/consumer, or any root span); *error* = span status Error, an `exception` span event, or a log with an exception (log skipped if its trace already has the span exception); *database* = span with `db.system[.name]`; *external* = client span (kind 3) with a host (`server.address`, `net.peer.name`, `peer.service` or host of `url.full`/`http.url`) that has no child span and no `db.system`; *service map edge* = span whose parent is in another service, plus service→database and service→external; *code insight* = internal span or span with `code.*`, ranked by self time (duration minus direct children, floored at 0). Both old and current OTel attribute names are read.

### 5.3 Migrations  (`Backend/dSecure.Infrastructure/Migrations`)
| Migration | Adds |
|---|---|
| `20261211085940_InitialCreate` | accounts, applications, API keys, logs |
| `20261211094141_AddTelemetry` | `spans`, `metric_points` |
| `20261211102158_AddAlerting` | channels, rules, events, incidents, `DataProtectionKeys` |
| `20261211110507_AddEmailVerification` | `users.EmailVerifiedAt` (existing users backfilled as verified), `email_verification_tokens`, `email_messages` |
| `20261214050551_AddLogRetention` | `organizations.LogRetentionDays` (nullable) |
| `20261214052839_AddInfrastructureMonitoring` | `infra_hosts`, `infra_samples`, `kubernetes_clusters` |
| `20261214051804_AddSuperAdmin` | organization suspension + limits + `IsPlatform`, user `IsSuperAdmin`/`DisabledAt`, `platform_audit_log`, `platform_settings` (seeded row), `announcements` |
| `20261214054953_AddPlans` | `organizations.Plan` / `PlanEndsAt`; backfill: platform org → `Internal`, every existing customer org → `Trial` ending 14 days after the migration runs |
| `20261214043609_AddAccountManagement` | MFA columns on `users`, `password_reset_tokens`, `mfa_recovery_codes`, `invitations`, `audit_log` |
| `20261223042619_AddSecurityMonitoring` | `security_events`, `threat_indicators` |
| `20261223…_AddMonitoringWorkspace` | the nine tables above; `alert_rules` suppression/escalation columns, `incidents` assignee/escalation, `organizations.AiEnabled` |

### 5.4 Background services  (`Backend/dSecure.API/Alerting`)
| Service | What it does |
|---|---|
| `RetentionWorker` (hosted, `Backend/dSecure.API/Retention`) | every `Retention:IntervalMinutes` (and at start) runs `RetentionProcessor.RunCycleAsync`: one transaction + `pg_try_advisory_xact_lock`; per organization deletes `logs` older than its retention (own `LogRetentionDays`, else `Retention:DefaultLogDays`, clamped to 1..`MaxLogDays`) in batches of `BatchSize` (≤ `MaxBatchesPerOrganization` per cycle, rest next cycle). Also deletes `infra_samples` older than `Retention:InfraSampleDays` for every organization. Otherwise logs only: spans and metric points are not trimmed |
| `AlertWorker` (hosted) | every `Alerts:IntervalSeconds` runs `AlertEvaluator.RunCycleAsync` |
| `AlertEvaluator` | one transaction + `pg_try_advisory_xact_lock` per cycle: evaluates enabled rules, records transitions (event + incident), delivers pending events (max 5 attempts, per-channel) |
| `WebhookSender` | builds Webhook/Slack/Teams payloads, decrypts the channel URL, posts via the SSRF-guarded client |
| `OutboundPolicy` | address classification + `CreateHandler` (connect-time SSRF guard) |
| `AlertOptions` | config section `Alerts` |
| `SecurityDetector` (`Backend/dSecure.API/SecurityMonitoring`) | not a worker: the ingestion controllers call it right after telemetry is stored. Runs `ThreatRules` (pure, non-backtracking patterns on input cut to 4000 chars), checks caller IPs against block lists (cached 60 s), upserts events (≤200 per batch). A failure is logged and shown in Admin → System, never fails ingestion |
| `ThreatFeeds` (hosted) | every `Security:FeedIntervalHours` downloads `Security:Feeds` (SSRF-guarded client, 5 MB cap) and replaces each feed's entries; a failed or empty download keeps the old ones |
| `MonitorWorker` (hosted, `Monitoring/`) | every 10 s claims due monitors (`SKIP LOCKED`) and runs `MonitorChecker` (public addresses only unless `Monitoring:AllowPrivateTargets`) |
| `VulnerabilityWorker` (hosted, `Vulnerabilities/`) | rechecks stored dependency files against OSV daily (`DependencyScanner`); `ConfigurationChecks` derives findings from host ports and monitor results |
| `ReportWorker` (hosted, `Reports/`) | every 10 min `ReportProcessor` emails due schedules (06:00 UTC, advisory lock) |
| `ClaudeAssistantModel` (`Ai/`) | not a worker: `ContextBuilder` gathers the caller's organization data (≤60k chars) and the Claude API answers (refusal fallbacks on) |

**Super admin (`Backend/dSecure.API/Admin`):**
| Piece | What it does |
|---|---|
| `SuperAdminSeeder` | runs after migrations at start (a failure is logged and the API keeps running): creates the configured `SuperAdmin:Email` account (verified, owner of an `IsPlatform` organization) if missing and `SuperAdmin:Password` is ≥ 8 chars; promotes an existing account with that email; **demotes any other super admin**; never changes an existing password; all audited in `platform_audit_log` |
| `TokenRevalidation` | JWT `OnTokenValidated`, every request: member row must exist, user not disabled, role from DB; adds claims `sa` (super admin, from DB, never for support sessions), `mfa`, `susp` (organization suspended), `plan_expired` (no valid plan); a support token is valid only while its `imp` admin is still an enabled super admin |
| `PlatformGateMiddleware` (after authentication) | support sessions: only GET/HEAD/OPTIONS (403 `impersonation_read_only`); maintenance: 503 `maintenance` for `/api` and `/v1` except `/api/auth`, `/api/admin`, `/api/announcements` and super admins; suspended organization: 403 `org_suspended` except `/api/auth`, `/api/organizations`, `/api/announcements`; organization without a valid plan: **402 `plan_required`** except `/api/auth`, `/api/organization(s)`, `/api/billing`, `/api/announcements` (support sessions are exempt so staff can look). `PlatformSettingsCache` keeps maintenance state 5 s |
| `ApiKeyAuthHandler` | refuses keys of a suspended organization or one without a valid plan (same generic failure as an invalid key) |
| `PlanCatalog` (`Backend/dSecure.API/Billing/PlanCatalog.cs`) | the plans and their limits (members, applications, hosts, log retention): the one place to change them. Trial = Starter limits (5/5/10/14 d), Team 25/25/50/30 d, Business 100/100/250/90 d, Internal unlimited. A super admin's per-organization `MaxMembers`/`MaxApplications` replace the plan's number; `LogRetentionMaxDays` can only lower the plan's retention ceiling. `PlanCatalog.Status` = Trial / Active / Expired. `BillingOptions` = config `Billing` |
| `OrgLimits` | effective `Members` / `Applications` / `Hosts` limits (plan, then super admin override); members count pending invitations when inviting, members only when accepting; used by `InvitationsController`, `ApplicationsController`, `InfraIngestController` (409 with the reason) |
| `WorkerStatusRegistry` | in-memory (per process) last run / error / counts of `alert-evaluator`, `email-sender`, `log-retention`; shown in Admin → System |
| `IPlatformAudit` / `PlatformAudit` | adds a `platform_audit_log` row to the caller's `DbContext` (actor from the token) |

**Email (reusable, `Backend/dSecure.API/Email`):**
| Piece | What it does |
|---|---|
| `IEmailService.Enqueue(EmailRequest)` / `EmailService` | the only way features send email; adds an outbox row to the caller's `DbContext` (committed with the caller's `SaveChanges`); in Development with no SMTP it logs a preview of the message |
| `IEmailTransport` / `SmtpEmailTransport` | MailKit SMTP delivery; `IsConfigured` = `Email:Smtp:Host` + `FromAddress` set; reads options live (`IOptionsMonitor`) |
| `EmailProcessor` | one cycle under `pg_try_advisory_xact_lock`: drops expired messages, and if SMTP is configured sends due ones (batch 20; failures back off 30 s·2ⁿ up to 1 h, `Failed` after `Email:MaxAttempts`); unconfigured SMTP leaves messages `Pending` without burning attempts |
| `EmailWorker` (hosted) | runs `EmailProcessor` every `Email:IntervalSeconds` |
| `EmailTemplates` | HTML + text templates (verification email); `EmailOptions`/`SmtpOptions` = config section `Email`; `AppOptions` (`App:PublicUrl`) |

**Accounts (`Backend/dSecure.API/Accounts`):** `SessionService` (issue/clear refresh cookie, list/revoke sessions), `MfaService` (TOTP verify with replay guard + atomic lockout, recovery codes), `Totp` (RFC 6238), `RolePolicy` (who may change whom), `IAuditLog`/`AuditLog` + `AuditActions` (adds a row to the caller's `DbContext`), `AccountOptions` (config `Account`). `Program.cs` re-reads the member's role from the DB in `JwtBearerEvents.OnTokenValidated`.

Other API pieces: `DevEnvironment.cs` (Development-only `.env` loader + DB connection string), `Otlp/OtlpMapper.cs` (OTLP → domain), `Security/*` (token service, API-key handler, `CurrentUser`, `Policies`), `Protos/**` (official OTLP protos v1.5.0, messages only).

### 5.5 Frontend  (`Frontend/src`)
| Route | Page (file) |
|---|---|
| `/login`, `/register`, `/verify-email` | `pages/AuthPages.tsx` (register ends on a "check your email" screen, login offers "resend verification" on `email_not_verified` and asks for the MFA code on `mfa_*`, `/verify-email?token=` POSTs the token) |
| `/forgot-password`, `/reset-password?token=`, `/accept-invite?token=` | `pages/AuthPages.tsx` (invite page handles signed-out new account, signed-out existing account, and signed-in) |
| `/settings?tab=security\|organization\|team\|audit` | `pages/SettingsPages.tsx` (password, MFA setup with QR + recovery codes, sessions; rename/create/switch org; members, roles, invitations; audit log (admins)) |
| `/` | `LandingPage.tsx` (public product website with persistent light/dark theme switch) |
| `/overview` | `OverviewPage.tsx` (authenticated console) |
| `/applications`, `/applications/:id` | `ApplicationPages.tsx` (also exports `useApplications`; list: health tiles, search/environment filters, 24 h requests and error rate from `/api/apm/services`, links to each app's Logs/APM/Traces/Metrics; detail tabs: Overview (setup checklist, 24 h requests/errors/logs, services), API keys = the keys followed by "How to connect": code-free OpenTelemetry settings + .NET/Node/Python/Java agent commands and a curl fallback (`lib/integration.ts`; the new-key dialog offers the same settings with the key filled in); `?tab=&health=&environment=`) |
| `/apm?tab=&service=&app=&range=` | `ApmPage.tsx` (professional full-width telemetry scope and tab surfaces, URL filters, horizontally usable tables, tabs Services, Service map, Requests, Slow transactions, Errors, Database, External services, Code insights; with no service picked: totals and a "needs attention" list (error rate ≥ 5% or p95 ≥ 1 s); Services has search and sortable columns; picking a service adds KPIs + throughput/error/latency charts and links to its traces and logs) and `ServiceMap.tsx` (`layoutServiceMap` layered layout, SVG, cycle-safe) |
| `/logs?view=&traceId=&search=&app=&levels=&service=&environment=&host=&range=&from=&to=` | `LogsPage.tsx` (Explorer: search, level/app/service/environment/host/custom date filters, live tail = 3 s polling, trace chip, drawer with trace + APM-error links, copy as JSON and "more from this service/host", filters folded behind a button on phones, all filters kept in the URL, CSV/NDJSON export; `filterParams` shared by list/analytics/export) and `LogAnalytics.tsx` (Analytics tab: stacked volume chart, level totals, noisiest services, top error patterns) |
| `/admin/*` | `pages/AdminPages.tsx` (super admins only; asks for MFA when required): Overview (KPIs + growth/ingestion charts), Customers (professional full-width Organizations/Users workspace with search, status filters, summary cards and responsive tables; detail dialogs with suspend, limits, disable, verify, sign-out, password reset with confirmation/reason, "view as" with reason), Usage & storage, System (health, jobs, queues, maintenance), Announcements, Audit log. `components/PlatformBanners.tsx` shows the support-session bar (exit restores the admin by refreshing the cookie), maintenance notice, announcements and the "organization suspended" page; `store/gate.ts`; nav item "Admin" only for super admins |
| `/infrastructure/*` | `pages/InfrastructurePage.tsx` (tabs Dashboard, Hosts, Containers, Services & checks, Kubernetes, Setup; `?app=` filter; 15 s refresh), `InfraHostPages.tsx` (host list + detail with CPU/memory/network/disk/load charts, uptime %, disks, interfaces, processes, services, checks, containers), `InfraKubernetes.tsx` (clusters, nodes, workloads, pods), `InfraSetup.tsx` ("Add a server": pick Windows/Linux/Docker/Kubernetes, create a key, run the generated installer (`lib/agentInstall.ts`: double-click `.cmd`, pasted shell script, on-the-spot Docker image, manifest with a download init container), then wait for the host to appear; installers download prebuilt files from `<site>/downloads/…`, never `dotnet publish`), `InfraShared.tsx`; helpers `lib/infra.ts`, `lib/infraRules.ts`, types `lib/infraTypes.ts`; alert rule form supports the `HostMetric` / `HostsDown` signals |
| `/monitors` · `/vulnerabilities` | `pages/MonitorsPage.tsx` (status tiles, check now, 24 h response chart, certificate/DNS details) · `pages/VulnerabilitiesPage.tsx` (severity tiles, dependency upload, findings with ignore/reopen) |
| `/dashboards` · `/reports` | `pages/DashboardsPage.tsx` (widget editor, range, compare with previous period, sharing) · `pages/ReportsPage.tsx` (view, CSV, print/PDF, email schedules) |
| `/assistant?incident=&event=&trace=` · `/support?new=billing` | `pages/AssistantPage.tsx` (opt-in notice, ask; history is in memory only) · `pages/SupportPage.tsx` (also exports `Tickets`, used by `/admin/tickets`) |
| `/admin/revenue` · `/admin/tickets` | `pages/Invoices.tsx` (`RevenueTab`; `MyInvoices` in Settings → Plan & billing). Types and print/CSV helpers in `lib/workspace.ts` |
| `/settings?tab=billing` | `pages/BillingTab.tsx` (plan, trial countdown, usage vs limits, plans for sale, "Contact sales" from `Billing:ContactUrl`). `components/PlatformBanners.tsx` also shows the trial-ending banner (last 7 days) and `PlanRequiredNotice` (page replaced on 402 `plan_required`, Settings stays open); `store/gate.ts` knows `plan_required`. Admin → Customers shows a Plan column and a Plan form (plan, days, note, "End access now") in the organization dialog |
| `/traces?app=&service=&traceId=&errors=&min=&range=`, `/traces/:traceId` | `TracePages.tsx` (URL filters, duration bars; detail: KPI tiles, own time per service (`selfTimeByService`), next-error button, copy trace ID, span waterfall that fits phones) |
| `/metrics?metric=&agg=&app=&range=` | `MetricsPage.tsx` (metric search, latest/lowest/mean/highest of the plotted points, Recharts area chart, client-side CSV download) |
| `/alerts` | `AlertPages.tsx` → `AlertsPage` (tabs: Rules, History, Notification channels) |
| `/incidents` | `AlertPages.tsx` → `IncidentsPage` |

Shared: `components/Layout.tsx` (responsive sidebar/drawer nav), `components/ui.tsx` (Logo, Button, Field, Card, PageHeader, Tabs, StatTile, mobile-safe Modal, Badge, …), `components/DataTable.tsx` (table from 1024 px, cards below; optional column sorting and expandable rows), `lib/url.ts` (`useUrlParams`, `useTextParam`: filters in the query string), `lib/api.ts` (axios + single-flight token refresh), `pages/SecurityPage.tsx` (route `/security`, nav under Respond: event timeline with filters, triage, overview tiles; Threat intelligence tab), `public/` (`favicon.svg` = the logo, `favicon.ico`, PWA icons, `manifest.json`, `robots.txt`; no service worker), `pages/HelpPage.tsx` (route `/help`, "User guide" pinned at the bottom of the menu; lazy-loaded; renders the guide with `react-markdown` + `remark-gfm`, raw HTML not allowed; stays open when the organization is locked), `lib/live.tsx` (header **Live** control: Off/5/10/30 s, default 10 s; queries opt in with `meta: LIVE` or `LIVE_HEAVY` (≥15 s); pauses in hidden tabs; Logs/Traces refresh page 1 only), `lib/types.ts` (API types), `store/auth.ts`, `store/ui.ts` (theme + toasts). Design system: colour/shadow tokens for light and dark in `index.css` (indigo-violet accent), Inter bundled via `@fontsource-variable/inter` (from our own origin, so the CSP stays `'self'`); restyle through tokens and `ui.tsx`, not per page. Sidebar is grouped Monitor/Explore/Respond/Workspace; sign-in pages use a two-column brand layout. Mobile: the console uses a navigation drawer below `md`, compact headers/padding and 36 px controls on touch screens. Applications, APM, Traces and Logs use `DataTable`; other plain tables scroll sideways below 1024 px (`index.css`; `data-responsive` opts a table out). Dialogs scroll.
Adding a page = route in `App.tsx` + nav item in `Layout.tsx` + a row here.

### 5.6 Configuration
| Key | Default | Meaning |
|---|---|---|
| `ConnectionStrings:Postgres` | dev: built from `.env` `DB_*` | database |
| `.env` `DB_*`, `JWT_KEY`, `SMTP_*` | see `.env.example` | **Development only**: `DevEnvironment.cs` loads `.env` (searched upward from the working dir; real env vars win), builds `ConnectionStrings__Postgres` from `DB_*` and maps `JWT_KEY`→`Jwt__Key`, `SMTP_*` (and `EMAIL_FROM_ADDRESS`/`EMAIL_FROM_NAME` aliases)→`Email__Smtp__*`, `EMAIL_VERIFICATION_MINUTES`→`Email__VerificationMinutes`. No credentials remain in `appsettings*.json`. Not used in Docker/production |
| `Jwt:Key` (**required, ≥32 chars; dev: `JWT_KEY` in `.env`**), `Jwt:AccessTokenMinutes`, `Jwt:RefreshTokenDays` | – / 15 / 14 | tokens |
| `Auth:SecureCookies` | true (false in Dev) | refresh cookie `Secure` |
| `Account:PasswordResetMinutes` / `InvitationDays` / `MfaIssuer` / `MfaMaxFailedAttempts` / `MfaLockoutMinutes` | 60 / 7 / dSecure / 5 / 15 | reset-link and invitation lifetime, name shown in authenticator apps, MFA lockout |
| `Auth:RequireEmailVerification` | true | false = new accounts are verified immediately (local dev only) |
| `App:PublicUrl` | empty (Dev: `http://localhost:3000`) | **always required** (startup fails otherwise); base of links in verification/reset/invitation emails, never taken from the request |
| `Email:Enabled` / `IntervalSeconds` / `MaxAttempts` / `VerificationMinutes` | true / 10 / 8 / 1440 | background email sender; lifetime of the emailed verification link |
| `Email:Smtp:Host` `Port` `Security` `Username` `Password` `FromAddress` `FromName` `TimeoutSeconds` | empty / 587 / Auto / – / – / – / dSecure / 15 | SMTP; unset Host/FromAddress = emails stay queued. Put the password in env (`Email__Smtp__Password`), user-secrets or `.env` (`SMTP_*`), never in committed files |
| `Database:MigrateOnStartup` | false (true in Dev/Docker) | apply migrations at boot |
| `RateLimit:AuthPerMinute` / `IngestPerMinute` | 20 / 600 | per IP / per key |
| `Proxy:TrustForwardedHeaders`, `Https:Redirect` | false | proxy / HTTPS behaviour |
| `Alerts:Enabled` / `IntervalSeconds` | true / 30 | background evaluator |
| `Retention:Enabled` / `IntervalMinutes` / `DefaultLogDays` / `MaxLogDays` / `BatchSize` / `MaxBatchesPerOrganization` | true / 60 / 30 / 365 / 5000 / 100 | log cleanup. **Existing logs older than the default are deleted at the first cycle after upgrade.** `MaxLogDays` stands in for a subscription limit until plans exist |
| `SuperAdmin:Email` / `Password` / `DisplayName` / `PlatformOrganizationName` | empty / empty / Platform Admin / dSecure Platform | the platform operator account (see seeder). Dev: `.env` `SUPERADMIN_EMAIL` / `SUPERADMIN_PASSWORD`; docker-compose passes the same names. **The password belongs only in `.env`/environment/secret store, never in committed files** and is used only to create the account |
| `SuperAdmin:RequireMfa` / `ImpersonationMinutes` | true (false in Dev) / 30 | admin API needs MFA on the account; lifetime of a support session (1..120) |
| `Billing:TrialDays` / `Billing:ContactUrl` | 14 / empty | free-trial length for new sign-ups (0 = no trial, max 90); link behind "Contact sales" (only `https://`/`mailto:` are rendered). docker-compose: `BILLING_TRIAL_DAYS` / `BILLING_CONTACT_URL` |
| `Retention:InfraSampleDays` | 30 | host readings kept for every organization |
| `Monitoring:Enabled` / `AllowPrivateTargets` / `RetentionDays` | true / **false** / 30 | uptime checks; allowing private targets removes the SSRF guard |
| `Vulnerabilities:Enabled` / `OsvUrl` | true / https://api.osv.dev | dependency lookups (compose: `VULNERABILITY_SCAN`) |
| `Reports:Enabled` | true | scheduled report emails |
| `Ai:ApiKey` / `Model`; `RateLimit:AiPerMinute` | empty (off) / claude-opus-5-6; 6 | assistant (compose: `AI_API_KEY`, `AI_MODEL`). The key belongs only in `.env`/environment |
| `BACKUP_KEEP_DAYS` (compose prod) | 14 | daily dumps kept by the `backup` service |
| `Agent:*` (agent only, `Agent/dSecure.Agent/appsettings.json` or `Agent__*` env vars) | – | `ServerUrl`, `ApiKey` (both required, agent exits otherwise), `IntervalSeconds` (30, 5..3600), `HostName`, `ProcPath` (/proc; `/host/proc` in a container), `Services` (names), `Checks` (`Name`, `Target` = host:port or http(s) URL), `HostMetrics:Enabled`, `Docker:Enabled`, `Kubernetes:Enabled` / `ClusterName` / `IntervalSeconds` (60). Treat `ApiKey` as a secret |
| `VITE_INGEST_URL` (frontend, build time) | empty | backend address shown in the integration snippets; empty = `http://localhost:5157` in development, the site's own address when deployed |
| `Logs:MaxExportRows` | 50000 | rows per export download |
| `Security:Enabled` / `FeedsEnabled` / `FeedIntervalHours` / `Feeds` / `EventDays` | true / true / 12 / Feodo Tracker + Spamhaus DROP (`appsettings.json`) / 90 | threat detection and public block lists (the server makes outbound HTTPS requests for them) |
| `Alerts:AllowPrivateWebhookTargets` | **false** | SSRF guard off switch; only for local testing |
| `Alerts:PublicUrl` | empty | link in notifications |
| `.env` (`POSTGRES_PASSWORD`, `JWT_KEY`, `SECURE_COOKIES`, `APP_PUBLIC_URL`, `SMTP_*`) | see `.env.example` | docker-compose |

### 5.7 Tests
| File | Covers |
|---|---|
| `Tests/dSecure.IntegrationTests/ApiTests.cs` | tenant isolation, ingestion/keys, key hashing, refresh rotation/reuse, logout, registration rules, viewer 403 |
| `…/OtlpTests.cs` | OTLP traces/metrics/logs (gzip, span tree), tenant isolation, aggregation, rejection of bad input |
| `…/AlertTests.cs` | notify-once + tenant-scoped evaluation + no re-send, secret not exposed, tenancy + viewer 403, SSRF address classification and connect-time block |
| `…/EmailTests.cs` | login blocked until the emailed link is used (guessed token rejected, link reusable), expired link rejected, outbox waits while SMTP is unconfigured and is sent (body cleared) once configured |
| `…/AccountTests.cs` | password reset single use + ends sessions + no account probing; MFA required / replay / recovery-code single use / disable needs password+code; MFA lockout; sessions (own only, revoke others); invitation role + single use + invited address only + cross-org; role hierarchy, last owner, org isolation, removed member cut off at once; audit log scoping + admin-only |
| `…/LogManagementTests.cs` | service/host/exact-trace filters, facets, analytics (levels, buckets, services, numbers-stripped patterns), CSV (quoting + formula-injection guard) and NDJSON export + audit; another organization sees nothing via facets/stats/export; retention deletes only expired logs of the right organization (default vs chosen days), range-checked and admin-only (bite-checked: org filter, CSV guard, tenant scope) |
| `…/ApmTests.cs` | APM views from a real OTLP multi-service trace (service stats, endpoints, slow threshold, error grouping incl. log exceptions + dedupe, normalised DB statements, external vs instrumented callee, service-map edges, code self time); APM data never crosses organizations and needs login (bite-checked by removing the org filter) |
| `…/AdminTests.cs` | super admin access (anonymous 401, customer 403, MFA-required refusal); suspension (members 403 `org_suspended`, API key refused, lifted again, audited); disabled user (sign-in 403, existing token dead at once); impersonation (reason required, read-only, no admin rights, no cookie, visible in both audit logs); limits enforced (apps, members, retention ceiling); platform views cover every organization + announcements; `MaintenanceTests`: customers/ingestion 503, sign-in/health/admin unaffected (bite-checked: disabled check, suspended key check, read-only gate) |
| `…/InfraTests.cs` | agent report → host (key required, clamped numbers, stale report does not overwrite, per-organization isolation incl. 404s, viewer cannot delete); silent host is `down` and `HostsDown`/`HostMetric` rules fire and recover; containers + Kubernetes reports (unhealthy pod rules, isolation); retention prunes old readings only; `AgentParserTests`: Kubernetes quantities, /proc parsing, Docker CPU/memory maths (bite-checked: org scope, stale-report guard, retention) |
| `…/BillingTests.cs` | new sign-up gets a 14-day trial; ended plan → 402 `plan_required` for the console and refused API key while `/api/billing` + `/api/auth/me` still work; customer cannot assign a plan; super admin assigns a plan and the same token/key work again (audited); limits follow the plan (app limit, `Internal` only for platform org); a second organization gets no new trial (bite-checked: expiry claim, API-key plan check, no-extra-trial) |
| `…/SecurityTests.cs` | failed sign-ins escalate to brute force across batches; secrets masked in evidence; events and triage are per organization and viewer read-only; a listed IP flags only its owner and fires the security alert (bite-checked: tenant filter, masking) |
| `…/WorkspaceTests.cs` | monitors never reach private addresses; findings tenant-isolated and resolved on upgrade; data reaches the assistant only after opt-in and only the caller's; email/schedule/assignment stay in the organization and escalation is sent once; support requests private (bite-checked: address guard, opt-in check, ticket tenant filter) |
| `…/ApiFactory.cs` | test host: throwaway DB per class; alert + email workers off, private webhooks allowed; `RegisterTenantAsync` does the real register → verify (token read from the outbox) → login |
| `Frontend/src/test/app.test.tsx`, `telemetry.test.ts`, `serviceMap.test.ts`, `logAnalytics.test.ts` | landing page entry points, login form, single-flight refresh, waterfall row builder, value formatting, service-map layering and cycle safety |

Counts: backend 67, frontend 17. If no local role `dsecure` accepts the default password, point `DSECURE_TEST_PG` at a throwaway `initdb` cluster.

### 5.8 Packages worth knowing
- EF Core / Npgsql pinned to exact 10.0.x versions (floating versions caused skew). `Microsoft.Bcl.Cryptography` 10.0.16 fixes NU1903.
- `Microsoft.AspNetCore.DataProtection.EntityFrameworkCore` (Infrastructure): channel-URL encryption.
- `MailKit` 5.1.0 (API): SMTP client (instead of the discouraged `System.Net.Mail.SmtpClient`; v5 sends via `SendRequest`).
- `Anthropic` 13.25.0 (API): official SDK for the assistant.
- `Google.Protobuf` + `Grpc.Tools` (messages only): OTLP decoding from the official `.proto` files.
- `qrcode.react` (Web): renders the MFA enrolment QR code client-side (the secret never goes to a third party). TOTP itself is hand-written (`Totp.cs`, ~60 lines, RFC 6238) so no auth package is needed.
- `Microsoft.Extensions.Hosting.WindowsServices` / `.Systemd` / `Microsoft.Extensions.Http` / `System.ServiceProcess.ServiceController` 10.0.0 (Agent): run as a Windows service or systemd unit, `IHttpClientFactory`, read Windows service state. No other package: CPU/memory/network/Docker/Kubernetes are read from /proc, Win32 (`GetSystemTimes`, `GlobalMemoryStatusEx`), `NetworkInterface`, the Docker socket/pipe and the Kubernetes REST API directly.
- Web: `react-markdown` + `remark-gfm` (user guide page), `@fontsource-variable/inter` (UI font, self-hosted), `recharts`, `react-hook-form` + `zod`, `lucide-react`, `@tanstack/react-query`, `zustand`, `vitest`.

### 5.9 Infrastructure
- `docker-compose.yml`: `postgres` (default) and `--profile full` (`api` + `web`/nginx on 8088). API image: `Backend/dSecure.API/Dockerfile` (non-root).
- **VPS production:** `docker-compose.prod.yml` (Caddy HTTPS on 80/443 with `deploy/Caddyfile`, nothing else published, restart policies, `deploy/nginx-realip.conf` for real client IPs, one-shot `agent-downloads` service from `Agent/dSecure.Agent/Downloads.Dockerfile` that fills `/downloads/`), `.env.prod.example` (`SITE_ADDRESS`, …), steps in `DEPLOY.md`.
- **Backups:** the prod compose `backup` service runs `deploy/backup.sh` (daily `pg_dump` into the `backups` volume, `BACKUP_KEEP_DAYS`); restore steps in `DEPLOY.md`. Dump and restore checked against a local PostgreSQL, not inside the container. `.gitattributes` keeps `*.sh` on LF.
- `docker-compose.yml` passes `SUPERADMIN_EMAIL` / `SUPERADMIN_PASSWORD` from `.env` to the API as `SuperAdmin__Email` / `SuperAdmin__Password` (empty = no operator account).
- **Agent distribution (no source code for customers):** `scripts/publish-agent.ps1 [-Version] [-Image] [-Out dist/agent]` builds self-contained `dsecure-agent-linux-x64.tar.gz`, `dsecure-agent-win-x64.zip`, `kubernetes.yaml` (image substituted) and `SHA256SUMS` into git-ignored `dist/agent`; `docker-compose.yml` mounts it read-only into the web container and `Frontend/nginx.conf` serves it at `/downloads/`. `Frontend/vite.config.ts` pins `build.sourcemap: false` and serves `dist/agent` at `/downloads/` in development. Checked: both archives built, Windows build starts from a clean folder, no `.cs`/`.csproj`/`.pdb` inside.
- **Host agent** (`Agent/dSecure.Agent`): built by the script above (or `dotnet publish … -r linux-x64|win-x64 --self-contained -o <dir>` for development), configured by `Agent__ServerUrl` + `Agent__ApiKey` (+ optional services, probes). `Agent/dSecure.Agent/Dockerfile` builds an image (used for the cluster collector); `Agent/deploy/kubernetes.yaml` (the template the script copies to `/downloads/kubernetes.yaml`) = namespace, secret placeholder, read-only ClusterRole, Deployment (`HostMetrics` and `Docker` off, `Kubernetes` on). Smoke-tested on Windows against a real API and Docker; the Linux and Kubernetes code paths are covered by parser tests and a clean Linux publish only.
- `Frontend/nginx.conf`: serves the SPA, proxies `/api/` and `/v1/` to the API, 4 MB body limit, shared `security-headers.conf` (CSP).
- **External app wired to dSecure:** `E:\sunshine\StationsPortal2\ServiceStationPortal.Web` (Serilog sink `dSecureSink` + OpenTelemetry, key set in `Infrastructure/dSecureSettings.cs`). Its API key is **not** recorded here and must not be committed.

---------------------------------------------------------------------------------------------------

## 6. Plans

| Plan | Status | Detail |
|---|---|---|
| Chunk 1 — accounts, apps, API keys, logs | done | – |
| Chunk 2 — OTLP, traces, metrics | done | – |
| Chunk 3 — alerts, channels, incidents | done | – |
| **Chunk 4 (proposed)** — `AdddSecure()` .NET SDK, partitioning + retention for `logs`/`spans`/`metric_points` | not started | dashboards and the email channel are done |
| Rest of plan.md (uptime, vulnerabilities, dashboards, reports, assistant, support, invoices) | done (partial, see §7) | 2026-12-23 |
| Super admin portal (plan.md §14) | done (partial, see §7) | operator console without billing |
| Infrastructure monitoring (plan.md §4) | done (see §7 for limits) | host agent + `/infrastructure` |
| ClickHouse stores | later | – |

`plan.md` (repo root) is reserved for detailed plans and is currently empty. When a plan is written there, add a one-line row here with its status.

## 7. Known gaps
- OTLP JSON and gRPC are not supported (http/protobuf only). Histograms are stored as the interval mean (no buckets/percentiles); counters are cumulative (no rate).
- Security: detection is pattern matching on the telemetry customers send, at ingestion only (nothing is blocked, older data is not re-scanned). It needs client IPs in spans (`client.address`) or log properties (`ClientIp` etc.). Dependency and port checks are listed separately under Vulnerabilities; there is no file or command-line telemetry from the agent (ransomware/malware indicators come from log text and process names in the top-process list only), no behavioural baselines, built-in rules cannot be edited or tuned, repeated dismissed findings reappear in the next time bucket, evidence is masked but the stored logs themselves are not.
- Retention covers `logs` only (no per-plan limits yet, only `Retention:MaxLogDays`); no retention or partitioning on `spans`/`metric_points`; deleted logs are not archived; no ClickHouse implementations.
- Logs: search is a case-insensitive substring over message/exception (no field queries, regex or full-text index, so large windows scan); live tail is 3-second polling of the newest page, not a push stream; analytics patterns use the newest 5,000 warnings/errors and strip digits/ids only; exports are capped and synchronous (no scheduled/large background export); log alert rules match by level + message text only (no service/host/pattern grouping).
- APM is computed live from raw spans (no pre-aggregation, no retention): heavy windows on large tables will be slow until partitioning/rollups exist; queries time out after 20 s. Percentiles are exact over the window. Throughput is requests ÷ window length (understates a service that started mid-window). No Apdex/SLOs, no baselines/regression detection, no per-endpoint drill-down page (use the trace links), no deployment markers, service map has no message-queue/gRPC edges and shows only the selected window. Error groups come from exception events and logs, grouped by a digit/id-stripped message; no resolve/ignore/assign workflow. Code insights only cover code the customer instrumented (no profiler). Slow-transaction "typical" is the window median, not a stored baseline.
- No metric tag filters/group-by, "for N minutes" conditions, no-data alerts, multi-step escalation, incident notes.
- Data Protection key ring is stored in the same database as the encrypted URLs (not vault-protected).
- No admin view of the email outbox. No CI pipeline.
- Account gaps: no organization/account deletion or data export, no per-organization "require MFA" policy, no ownership-transfer shortcut (promote another owner, then they demote you), MFA recovery codes can only be regenerated by turning MFA off and on, failed sign-ins are not audited, the audit log has no retention/export, session/IP list shows the last-seen IP only, MFA setup has no SMS/WebAuthn.
- A revoked session's already-issued access token still works for up to `Jwt:AccessTokenMinutes` (15); membership/role changes are immediate.
- Unverified accounts are never cleaned up, and a mistyped address cannot be corrected (registering it again gives 409).
- `docs/ARCHITECTURE.md` and `DEVELOPMENT_STATUS.md` are currently absent from the workspace.

- Super admin: **not built** because the platform has no such concept yet: subscriptions/MRR/churn/refunds/payment gateways/discounts/coupons (manual invoices and revenue totals exist), per-plan features and limits beyond the three manual per-organization limits (members, applications, log-retention ceiling), cost monitoring, support chat (support requests exist), security threat admin (blocked IPs, brute-force dashboards, anomaly detection), agent/release/update management, email-template editing, multiple admin roles (there is exactly one super admin, set in configuration), admin-set passwords/force password reset, account/organization deletion and data export. Worker status is per API process (in memory), so with several instances Admin → System shows only the instance that answered; no CPU/RAM metrics, no alerting on platform health; per-organization usage counts rows (no bytes) and "active" = an API key used in 7 days. Disabled workers show as `degraded`.
- Super admin: a support session ends when the browser reloads (no refresh token); the admin's own session is restored from its cookie. Maintenance mode blocks ingestion (exporters retry) rather than queueing. A suspended organization's already-running background alerts still evaluate. The seeded password is a starting value: it is never reset by configuration, so rotate it in the app. The dev admin account was created from `.env` on 2026-12-14 with MFA not yet enabled (`RequireMfa` is false in Development).
- Disabled and unverified lists are not paged by cursor (page numbers; ok at current scale).

- Infrastructure: **Windows and Linux only** (no macOS, no BSD). Windows reports no swap and no load average; per-process CPU is percent of one core (can exceed 100); process owner is not collected; per-process / per-disk history is not stored (only the latest top processes and disks, plus whole-host series). Network = all non-loopback interfaces summed; connectivity = the configured TCP/HTTP probes only (no ping/traceroute, no cross-host mesh). Services are the names the user lists (no discovery). Docker: Linux-container stats maths, no image/volume/network inventory, no container logs or events; reads the local engine only (no remote TLS hosts, no Swarm). Kubernetes: latest snapshot only (no history or events), needs the in-cluster agent + RBAC, usage only with metrics-server, no custom resources/jobs/ingress/PVC views, no per-container detail, node pod counts exclude finished pods. A host agent that is deleted or renamed leaves a "down" host until it is removed in the UI. No agent auto-update or remote config; no buffering while the server is unreachable (those readings are lost). Host alerts evaluate the whole fleet (Avg/Max over all hosts; the message does not name the host) and there is no per-host, per-disk or per-container rule. Uptime % = reports received ÷ expected from the host's own interval, not an external probe. Lists load every host's snapshot into memory (fine to a few thousand hosts). `infra_samples` has no partitioning or downsampling.

- Plans: **no online payment** (no Stripe/Razorpay): a super admin assigns the plan manually after a sale, there are no prices, invoices, renewals, proration, dunning or self-service upgrade/cancel; "Contact sales" is a link. Trial is once per sign-up, but nothing stops one person registering with several email addresses (no card/phone check). Plan limits cover members, applications, hosts and log retention only (no ingestion volume/GB quota, no spans/metrics retention, no feature gating per plan); the host limit is checked when a host first reports (lowering a plan does not remove existing hosts); an expired organization's background alerts still evaluate; plan numbers are code constants (changing them needs a deploy). Existing customer organizations were given a fresh 14-day trial by migration `AddPlans`. The agent binary is .NET and decompilable (it contains nothing secret); the API/web images contain compiled code, not source.
- Newer features: uptime checks come from one location (no multi-region), 20 per organization, no status page. Vulnerability checks cover dependency versions, listening ports (Linux agent) and website settings only (no SAST, container or penetration scanning). Assistant: never run against the real Claude API (no key here), no conversation storage, billed to the operator's key, no per-organization quota beyond the rate limit. Reports: PDF is the browser's print-to-PDF; emails carry no attachment. Invoices are manual records: no payment gateway, refunds, discounts or coupons; no plan editor or per-plan feature switches. No super-admin roles, email-template editor, or remote agent update.

## 8. Changelog (newest first, one line per task)
- 2026-12-23 — Rest of plan.md: uptime monitoring, vulnerability findings, custom dashboards, reports, opt-in AI assistant, email alert channel + suppression/escalation/baseline, incident assignment and statuses, support requests, manual invoices and revenue, PHP snippet, daily database backups; migration `AddMonitoringWorkspace` (not applied to the dev database); user guide and test scenarios updated. 67 backend and 17 frontend tests pass; new screens driven in headless Edge against a throwaway API. Not built: see §7.
- 2026-12-23 — User guide is now in the app (`/help`, bottom of the menu); moved it to `Frontend/src/content/USER_GUIDE.md` so the web image build includes it, and removed the operator-only parts.
- 2026-12-23 — Added `docs/USER_GUIDE.md` and `docs/TEST_SCENARIOS.md` (133 scenarios; data script run against a throwaway API); security rules now also read the caller address from `net.peer.ip`.
- 2026-12-23 — Security monitoring (plan.md §5): detection at ingestion, `security_events`/`threat_indicators` (migration `AddSecurityMonitoring`, not yet applied to the dev database), public block lists, `/security` page, `SecurityEvents` alert signal; 2 backend tests (bite-checked) → 62 passing on a temporary PostgreSQL. New logo, favicon, PWA icons and manifest. UI checked with mocked data only.
- 2026-12-23 — Premium visual refresh: new light/dark colour tokens, bundled Inter font, restyled buttons, cards, tabs, stat tiles, tables, dialogs, grouped sidebar, header, brand sign-in layout, Overview tiles; fixed faded preview text on the light landing page. Build and 17 tests pass; checked with mocked data in headless Edge (dark, light, 375 px).
- 2026-12-23 — Real-time view across hosts, containers, services, Kubernetes, logs, traces, APM, metrics, alerts and applications via one header Live control; new agent installers report every 10 s (Kubernetes 15 s), OpenTelemetry settings export metrics every 10 s. Polling, not push.
- 2026-12-23 — Added VPS deployment (`docker-compose.prod.yml`, Caddy HTTPS, real client IPs, agent downloads built on the server, `.env.prod.example`, `DEPLOY.md`). Compose config validated; images not built or run here.
- 2026-12-23 — Infrastructure setup is now a guided "Add a server" flow with generated installers (key filled in) for Windows, Linux, Docker and Kubernetes and a live "connected" check; dev server serves the agent downloads; agent packages rebuilt under the dSecure names. Windows file checked for syntax and Linux script with `bash -n`; no installer was run on a real server, Docker or cluster.
- 2026-12-23 — Moved the connection instructions onto the application's API keys tab (below the keys) and removed the separate Integration tab.
- 2026-12-23 — Connecting another application now needs no code: the application page and new-key dialog give OpenTelemetry environment settings pointing at the backend (`VITE_INGEST_URL`) plus per-language agent commands; dev server also proxies `/v1`. Agent commands taken from the OpenTelemetry zero-code docs, not run here.
- 2026-12-23 — Made Applications, APM, Traces, Logs and Metrics more useful and responsive (card layouts on phones/tablets via new `DataTable`, filters in the URL, app 24 h health + Overview tab, APM summary/search/sort/drill-downs, trace time-by-service + next error, log drawer quick filters, metric stats/search/CSV), fixed a CSS rule that stopped desktop tables filling their width and phone overflow on Overview; frontend only. Build and 17 tests pass; checked in headless Edge at 375 px and 1366 px against mocked API responses, not against a real backend.
- 2026-12-23 — Redesigned the platform-admin Customers & users section with full-width summary cards, clearer Organizations/Users switching, structured search/status toolbar, primary create actions and responsive organization/user tables; frontend production build/typecheck passes.
- 2026-12-23 — Improved APM and Trace pages: added clearer full-width scope/filter surfaces, live-refresh status, organized tab/table surfaces, responsive horizontal table scrolling, trace detail KPI summary cards and an overflow-safe waterfall; frontend production build/typecheck passes.
- 2026-12-22 — Added platform-admin edit/delete for customer organizations and users: `PUT/DELETE /api/admin/organizations/{id}` and `PUT/DELETE /api/admin/users/{id}`, platform audit records, session cleanup, and protected confirmation dialogs. Platform organization and configured super-admin accounts cannot be deleted; backend/frontend builds pass.
- 2026-12-22 — Removed in-page platform-admin tab navigation: Overview, Customers & users, Subscriptions & usage, System health, Announcements, and Audit log are now separate routed pages reached from the sidebar, each with its own page title/subtitle. Frontend build/typecheck passes.
- 2026-12-22 — Added platform-admin provisioning: `POST /api/admin/users` creates verified users (optionally adding them to an organization with a selected role) and `POST /api/admin/organizations` creates organizations with an existing owner and plan/trial settings; Customers & Users includes Add user/Add organization dialogs. Backend and frontend builds pass.
- 2026-12-22 — Refactored platform-admin navigation: super admins now get a dedicated operator menu (Overview, Customers & Users, Subscriptions & Usage, System Health, Announcements, Audit log) instead of tenant telemetry/application menus; super-admin routes outside `/admin` or `/settings` redirect to `/admin`. Frontend build/typecheck passes.
- 2026-12-22 — Completed the NexGuard → dSecure rename: removed the final legacy `Backend/NexGuard.API` directory after reopening the workspace, corrected all dSecure physical project paths, and verified no NexGuard/nexguard/NEXGUARD text remains; solution and frontend builds pass.
- 2026-12-22 — Renamed the product and code branding to dSecure across visible UI, namespaces, assemblies, solution/project names, Docker/package configuration, scripts, and documentation.
- 2026-12-22 — Improved whole-app mobile responsiveness: authenticated console navigation becomes a mobile drawer, desktop sidebar is restored at `md`, header/sidebar controls compact for narrow screens, main padding/dialog sizing are mobile-safe, and wide tables scroll inside the page instead of widening the viewport; frontend production build/typecheck passes.
- 2026-12-22 — Added super-admin password reset for customer accounts: `PUT /api/admin/users/{id}/password` hashes the supplied password, revokes the user's sessions, and records the reset reason in the platform audit log; `/admin` Customers → user dialog now has a reset-password action with confirmation and reason validation. Platform-admin accounts remain managed through server configuration.
- 2026-12-14 — SaaS access: plans (`Trial`/`Starter`/`Team`/`Business`/`Internal`) on organizations (migration `AddPlans`, `PlanCatalog`, `Billing:*`), 14-day trial on sign-up, 402 `plan_required` lock + refused API keys when no valid plan, plan-based member/application/host/retention limits, `GET /api/billing` + Settings → Plan & billing page + trial banner, super admin `PUT /api/admin/organizations/{id}/plan` + Plan column/form (manual assignment, no payment provider yet); source-free agent install: `scripts/publish-agent.ps1` → `dist/agent`, served at `/downloads/` by nginx, Setup page and README rewritten (no `dotnet publish`), sourcemaps pinned off; 3 backend tests (bite-checked) → 60, frontend builds/typechecks, UI not exercised in a browser. **The migration is not yet applied to the dev database** (runs at next API start in Development; the running API must be restarted).
- 2026-12-14 — Infrastructure monitoring: new `Agent/dSecure.Agent` (CPU/RAM/disk/network/processes/services/TCP+HTTP probes/Docker/Kubernetes, Windows + Linux, service/systemd ready, Dockerfile + `Agent/deploy/kubernetes.yaml`), ingestion `POST /api/ingest/infra|kubernetes`, `GET /api/infra/*`, tables `infra_hosts`/`infra_samples`/`kubernetes_clusters` (migration `AddInfrastructureMonitoring`, applied to the dev database), alert signals `HostMetric`/`HostsDown`, sample retention (`Retention:InfraSampleDays`), `/infrastructure` UI + Setup guide; 5 backend tests (bite-checked) → 57, 2 frontend tests → 17. Verified end to end on this Windows machine (agent → API → data incl. real Docker containers); the temporary smoke-test host/app were removed. UI built/typechecked, not exercised in a browser; the running API must be restarted to serve the new endpoints.
- 2026-12-14 — Super admin portal: configured platform operator account (`SuperAdmin:*`, seeded at start, MFA required outside Development), `/admin` console (overview + growth, customers/organizations/users, suspend/disable/verify/sign-out, per-organization limits, read-only audited impersonation, usage + storage, system health/jobs/queues, maintenance mode, announcements, platform audit log), request gate (suspension, maintenance, read-only support sessions), per-request disabled-user/role/MFA revalidation, migration `AddSuperAdmin`; 6 backend tests (bite-checked) → 52 total. Dev account created in the dev database from the git-ignored `.env`; UI built/typechecked but not exercised in a real browser; the running API must be restarted to pick up the endpoints.
- 2026-12-14 — Log management: service/environment/host/exact-trace/custom-date filters + facets, Analytics tab (`/api/logs/stats`), CSV/NDJSON export (audited, formula-injection safe), per-organization log retention (`RetentionWorker`, Settings control, `PUT /api/organization/log-retention`, migration `AddLogRetention`; **default 30 days will delete older existing logs at first run**), log→trace→APM-error links; search/alerts/levels/live tail already existed. 3 backend tests (bite-checked) + 1 frontend test file. UI typechecked/built but not exercised in a real browser.
- 2026-12-14 — APM: new `/apm` page and `/api/apm/*` (services with p50/p95/p99 + throughput + error rate, requests, slow transactions vs typical, error tracking from spans and logs, database statements, external services, service map, code self-time insights), computed from existing `spans`/`logs` by `PostgresApmStore` (no migration); 2 backend tests (bite-checked) + 1 frontend test file; plan.md §2 already carried a ✅ before this work. UI built and typechecked but not exercised in a real browser (no browser tool); running API must be restarted to pick up the endpoints.
- 2026-12-14 — Account management: password recovery (reset link + change), TOTP MFA with recovery codes and lockout, sessions list/revoke, organization rename/create/switch, members + role hierarchy (last-owner guard), email invitations (existing and new accounts), append-only audit log (auth, org, members, apps, keys, channels, rules), application edit/move-environment (`PUT`), Settings page + auth pages; JWT role now re-read from membership per request; `App:PublicUrl` always required; migration `AddAccountManagement`; 7 new tests (bite-checked); `qrcode.react` added. UI not checked in a real browser (no browser tool in this session).
- 2026-12-14 — Real SMTP credentials set in git-ignored `.env`; `DevEnvironment.cs` also maps `EMAIL_FROM_*` aliases and `EMAIL_VERIFICATION_MINUTES`; verification-link lifetime is now configurable (`Email:VerificationMinutes`, default 1440, was a 24 h constant) and the email text shows it. `DEV_EMAIL_PROVIDER` is unused (SMTP is picked automatically once host + from address are set).
- 2026-12-14 — Moved the last committed credential (dev `Jwt:Key`) out of `appsettings.Development.json` into `.env` (`JWT_KEY`); `DevEnvironment.cs` now also maps `SMTP_*` → `Email__Smtp__*`; README/Agent.md updated.
- 2026-12-14 — Diagnosed "address already in use" on :5157 at API start: an earlier `dSecure.API.exe` (healthy) was still running; no code change. Stop the old instance (Ctrl+C in its terminal) before starting another, or run on a different port.
- 2026-12-14 — Dev database is now the remote `nexmonitor_dev` server; credentials live only in the git-ignored `.env` (`DB_*`), loaded in Development by new `DevEnvironment.cs`; removed the connection string/password from `appsettings.Development.json`; `.env.example`, README updated; migrations applied there, API on :5157 healthy. (Earlier the same day: tried the local PG 17 on 5432, role/db `dsecure` still exist there and remain the default for integration tests.)
- 2026-12-11 — Reusable SMTP email service (outbox + MailKit worker; emails wait until credentials are added) and mandatory email verification: register → emailed link → `verify-email` → login; migration `AddEmailVerification`; verify/resend endpoints, `/verify-email` page, `EmailTests`; compose/.env/README updated.
- 2026-12-11 — Added a professional public dSecure landing page at `/` with product positioning, platform capabilities, proof points, responsive navigation, and `/overview` now hosting the authenticated console.
- 2026-12-11 — Added light/dark landing-page styling and a theme toggle that follows the shared persisted theme setting, including system theme resolution.
- 2026-12-11 — Fixed the build after the folder rename (`src`→`Backend`, `web`→`Frontend`, `tests`→`Tests`): solution, test project references, API Dockerfile, compose and `.dockerignore` now use the new paths; docs updated. Dev Postgres volume predated the dSecure rename (role/db `nexmonitor`), so a `dsecure` role and database were added to it.
- 2026-12-11 — Renamed the application and .NET projects to dSecure; removed the optional sample service and smoke-test script and updated the docs that remain.
- 2026-12-11 — Added `Agent.md` (this file) and `CLAUDE.md` pointer; documentation rule adopted for all future changes.
- 2026-12-11 — Chunk 3: alert rules, evaluator worker, notification channels (Webhook/Slack/Teams, SSRF guard, encrypted URLs), incidents; Alerts + Incidents pages; migration `AddAlerting`; 18 new tests; smoke test 30 steps.
- 2026-12-11 — Wired `ServiceStationPortal.Web` (external app) to dSecure: Serilog sink + OpenTelemetry (OTLP) with a key-gated, no-op-by-default setup.
- 2026-12-11 — Chunk 2: OTLP/HTTP protobuf receiver, trace explorer with waterfall, metrics explorer; migration `AddTelemetry`; nginx `/v1/` proxy.
- 2026-12-11 — Chunk 1: accounts, organizations, applications, API keys, log ingestion + explorer, Docker stack, smoke test.
