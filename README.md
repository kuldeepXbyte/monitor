# dSecure

Observability platform. Implemented so far: **Chunk 1** (accounts, organizations, applications, API keys, log ingestion + explorer)
**Chunk 2** (OpenTelemetry/OTLP ingestion of logs, metrics and traces; trace explorer with waterfall; metrics explorer; **APM** page: services, requests, slow transactions, errors, database, external services, service map and code insights, all derived from the traces/logs you already send)
and **Chunk 3** (alert rules, notification channels, incidents).

| Part | Tech |
|---|---|
| `Backend/dSecure.API` | ASP.NET Core (.NET 10), EF Core, JWT + refresh-token rotation, API-key auth |
| `Backend/dSecure.Domain` / `Infrastructure` | Entities, `ILogStore` abstraction, PostgreSQL implementation, migrations |
| `Frontend/` | React + TypeScript + Vite + Tailwind, TanStack Query, Zustand, React Hook Form + Zod |
| `Tests/dSecure.IntegrationTests` | API tests against a real PostgreSQL |

**Documentation:** [User guide](Frontend/src/content/USER_GUIDE.md) · [Test scenarios](docs/TEST_SCENARIOS.md) · [Deployment](DEPLOY.md)

## Prerequisites
.NET 10 SDK, Node 20+, a local PostgreSQL 16+ (Docker Desktop only for the optional full stack).

## Run locally (development)

```bash
# 1. PostgreSQL: copy .env.example to .env and fill DB_HOST / DB_PORT / DB_NAME / DB_USER / DB_PASSWORD
#    (the API reads .env in Development; .env is git-ignored). Any reachable PostgreSQL 16+ works.

# 2. API  -> http://localhost:5157   (applies migrations on start in Development)
dotnet run --project Backend/dSecure.API --launch-profile http

# 3. Web  -> http://localhost:3000   (proxies /api to the API)
cd Frontend && npm install && npm run dev
```

Open http://localhost:3000 â†’ **Create an account** â†’ **Register application** â†’ **Generate key** (copy it; it is shown once).

### Send logs with an API key
Open **Logs** in the UI: search and filter by level, application, service, environment, host, trace and date; **Live tail**; an **Analytics** tab (volume by level, noisiest services, top error patterns); **Export CSV/NDJSON**. Logs older than your organization's retention (default 30 days, changeable in Settings → Organization) are deleted automatically. Or send logs with curl:

```bash
curl -X POST http://localhost:5157/api/ingest/logs \
  -H "Content-Type: application/json" -H "X-API-Key: nxm_xxxxxxxx" \
  -d '{"logs":[{"level":"error","message":"Payment failed","service":"orders","host":"web-1"}]}'
```

## Run everything in Docker
```bash
cp .env.example .env        # set JWT_KEY (>= 32 random chars); never commit .env
docker compose --profile full up --build
# UI + API behind nginx: http://localhost:8088
```
When serving over HTTPS set `SECURE_COOKIES=true`.

## Running dSecure as a paid service (SaaS)
You host the server; customers get an account, a plan and the **agent download**, never the source code.
- **Keep the repository private.** Build the API and web images in your own CI from it and deploy them from a private registry (or `docker compose --profile full up --build` on your server). Customers only ever reach the running site.
- **Plans.** Every new sign-up gets a free trial (`Billing__TrialDays`, default 14). When a trial or paid period ends, the organization is locked (HTTP 402 `plan_required`, API keys refused) until a plan is assigned; its data is kept. A plan sets limits (members, applications, hosts, log retention); they live in `Backend/dSecure.API/Billing/PlanCatalog.cs`. After a sale, a super admin opens **Admin → Customers → the organization → Plan** and assigns Starter / Team / Business for N days (or no end date). `Billing__ContactUrl` is where the customer's **Settings → Plan & billing** page sends them to buy. There is no online payment yet (see Agent.md §7).
- **The host agent is a download.** Run `./scripts/publish-agent.ps1 -Version 1.0.0 -Image <your-registry>/dsecure-agent:1.0.0` after each agent release. It writes self-contained Linux/Windows builds, the Kubernetes manifest and checksums to `dist/agent`, which the web container serves at `/downloads/`; the Infrastructure → Setup page links to those files. For the Kubernetes collector also `docker build -f Agent/dSecure.Agent/Dockerfile -t <your-registry>/dsecure-agent:1.0.0 .` and push it (use `imagePullSecrets` if the registry is private).
- **What is and is not protected.** The browser receives a minified bundle without source maps; the server runs only in your infrastructure. The agent binary is .NET and can be decompiled by anyone who downloads it, so keep nothing secret in it (it has none: it only holds the customer's own API key).

## Email (SMTP) and account verification
New accounts must verify their email before they can sign in: registering sends a link (single use; valid 24 h by default, `Email__VerificationMinutes`) to
`<App:PublicUrl>/verify-email?token=â€¦`. All email goes through one reusable service (`IEmailService.Enqueue`) into an
outbox table and is sent by a background worker, so **you can run without SMTP now and add it later**: emails wait as
`Pending` and are delivered automatically once SMTP is configured (restart the API after changing environment variables).

| Setting (env var) | Meaning |
|---|---|
| `Email__Smtp__Host`, `Email__Smtp__Port` (587) | your SMTP server |
| `Email__Smtp__Security` | `Auto` (default), `StartTls`, `SslOnConnect`, `None` |
| `Email__Smtp__Username` / `Email__Smtp__Password` | login; leave empty if the server needs none |
| `Email__Smtp__FromAddress` / `Email__Smtp__FromName` | sender (required together with Host) |
| `App__PublicUrl` | public address of the web UI, used in links in verification, password-reset and invitation emails (always required; Development default `http://localhost:3000`) |
| `Auth__RequireEmailVerification` | `true` by default; `false` = accounts are active immediately (local dev only) |

In Docker set the `SMTP_*` and `APP_PUBLIC_URL` values in `.env`. For `dotnet run`, put the `SMTP_*` values in the git-ignored `.env` (loaded in Development), or use environment variables or
`dotnet user-secrets set "Email:Smtp:Password" "â€¦" --project Backend/dSecure.API`; never commit credentials.
In Development with no SMTP the API log prints the verification link so you can finish sign-up by hand.

## Accounts, teams and security
- **Password recovery:** "Forgot password?" emails a single-use link (`Account__PasswordResetMinutes`, default 60); using it ends all sessions. Signed-in users can change their password under Settings → Security.
- **Two-factor authentication:** Settings → Security → Set up (authenticator app + 10 one-time recovery codes). After 5 wrong codes MFA is locked for 15 minutes (`Account__MfaMaxFailedAttempts`, `Account__MfaLockoutMinutes`).
- **Team:** Settings → Team. Owners/administrators invite people by email (link valid `Account__InvitationDays`, default 7) and change roles (Viewer < Developer < Administrator < Owner; only an owner can create or change owners; an organization always keeps one owner). Removing a member or changing a role takes effect on their next request.
- **Organizations:** rename, create more, switch between those you belong to (Settings → Organization). **Sessions:** list and sign out devices. **Audit log:** Settings → Audit log (administrators), append-only.
- Emails (verification, reset, invitations) all link to `App__PublicUrl`, which is now always required.

## Platform administration (super admin)
A **super admin** is the operator of the whole dSecure installation (not a customer). There is exactly one, set in configuration: put `SUPERADMIN_EMAIL` and `SUPERADMIN_PASSWORD` in `.env` (Development) or `SuperAdmin__Email` / `SuperAdmin__Password` in the environment. On start the API creates that verified account (and a private "dSecure Platform" organization it signs in to) if it does not exist; the password is used only for that first creation and never changed afterwards. Changing `SuperAdmin__Email` moves the role to another account and removes it from the old one. Leave it empty to run with no operator.
- **Portal:** sign in normally; an **Admin** item appears in the sidebar (`/admin`): overview and growth charts, customers (organizations and users: suspend/reactivate, disable/enable, verify email, sign out everywhere, per-organization limits), usage and storage per organization, system health / background jobs / queues, maintenance mode, announcements (a banner for every customer) and the platform audit log.
- **View as a customer:** "View as this user" opens a **read-only** support session (30 min, `SuperAdmin__ImpersonationMinutes`) after you write a reason. It is recorded in the platform audit log **and** in the customer's own audit log.
- **MFA:** the admin API requires the super admin to have two-factor authentication enabled (`SuperAdmin__RequireMfa`, default true; false in Development). Turn it on under Settings → Security.
- Suspending an organization locks its members out and refuses its API keys; disabling a user signs them out at once; maintenance mode returns 503 to every customer API call (including ingestion) until switched off.
- The seeded password is only a starting point: change it after the first sign-in.

## Tests
```bash
docker compose up -d postgres
dotnet test                       # 33 integration tests; creates/drops a throwaway database per run
cd Frontend && npm test                # 9 component/unit tests
```

## Send traces / metrics / logs with OpenTelemetry (no dSecure SDK needed)
Any OpenTelemetry SDK or Collector works with standard settings:
```bash
OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:5157      # or http://localhost:8088 (Docker/nginx)
OTEL_EXPORTER_OTLP_PROTOCOL=http/protobuf               # required: gRPC and JSON are not supported
OTEL_EXPORTER_OTLP_HEADERS=X-API-Key=nxm_xxxxxxxx
OTEL_SERVICE_NAME=my-service
```
Then open **Traces**, **Metrics** and **APM** in the UI. APM needs no extra setup: it reads standard OpenTelemetry span attributes (`http.*`, `db.*`, `server.address`, `exception.*` events, `code.*`). Database and code-level views only fill in if your app is instrumented for them.
Note: counters arrive as cumulative totals, so the Metrics page defaults them to *Max* per bucket; rate/delta calculation is not implemented yet.

## Infrastructure monitoring
Install the **dSecure agent** on each server to see CPU, memory, disks, network, processes, services, uptime and Docker containers under **Infrastructure** in the UI (the *Setup* tab there has copy-paste commands).
```bash
# no source code or .NET SDK needed: download the prebuilt agent from your dSecure site (Windows: dsecure-agent-win-x64.zip)
sudo mkdir -p /opt/dsecure-agent && curl -fsSL https://your-dsecure/downloads/dsecure-agent-linux-x64.tar.gz | sudo tar -xz -C /opt/dsecure-agent
sudo chmod +x /opt/dsecure-agent/dSecure.Agent
Agent__ServerUrl=https://your-dsecure Agent__ApiKey=<YOUR_API_KEY> /opt/dsecure-agent/dSecure.Agent
```
(Operators: the downloads are produced by `scripts/publish-agent.ps1`, see *Running dSecure as a paid service*.)
- The API key is any application's key (Applications → API keys); the host is filed under that application. Windows and Linux are supported (macOS is not). Run it as a systemd unit or a Windows service (`sc.exe create dSecureAgent binPath= "C:\dSecure\dSecure.Agent.exe" start= auto`).
- Optional settings (env vars or `appsettings.json`): `Agent__IntervalSeconds` (30), `Agent__Services__0=nginx` (service state), `Agent__Checks__0__Name=db` + `Agent__Checks__0__Target=db.internal:5432` (TCP, or an `https://` URL for HTTP). Docker is used automatically when its socket/pipe is reachable (`Agent__Docker__Enabled=false` to skip).
- **Kubernetes:** download `https://your-dsecure/downloads/kubernetes.yaml`, edit the key/URL and `kubectl apply -f` it; one read-only collector pod reports nodes, pods and workloads (usage needs metrics-server).
- A host that stays silent for three reporting intervals (min. 90 s) is shown **down**. Alert rules can use *Host metric* (cpu, memory, swap, disk, load) and *Hosts not reporting*. Readings are kept 30 days (`Retention__InfraSampleDays`).

## Security monitoring
The **Security** page shows threats found in the data you already send: brute force, SQL injection, XSS, malicious requests,
unauthorized access, privilege changes, malware and ransomware indicators, secrets written to logs, unencrypted outbound calls
and requests from known bad addresses. To be alerted, create an alert rule with the signal **Security events**.

- Send the caller's address, or IP-based detection cannot work: `client.address` on server spans, or a `ClientIp` log property.
- The server downloads the public block lists in `Security:Feeds` (turn off with `Security__FeedsEnabled=false`).
- It detects, it does not block, and it is not an antivirus.

## Monitoring, vulnerabilities, assistant and the business side
- **Uptime monitors** run from the API server (`Monitoring__Enabled`, private addresses refused). Ping needs `ping` in the image (the Dockerfile installs it).
- **Vulnerabilities:** uploaded dependency files are checked against the public OSV database (`Vulnerabilities__Enabled=false` for a server without internet).
- **Assistant:** set `AI_API_KEY` (`Ai__ApiKey`; usage is billed to that key, model `Ai__Model`). Each organization must also switch it on, after which summaries of its telemetry are sent to Anthropic. The default model needs 30-day data retention on the Anthropic account.
- **Reports** can be emailed on a schedule (`Reports__Enabled`); **Support** requests and **Invoices** are answered and raised in the Admin console. Payments are collected outside dSecure.

## Alerts and incidents
In the UI: **Alerts â†’ Notification channels** (add a Slack/Teams/webhook URL, use *Send test*), then **Alerts â†’ Rules â†’ New rule**,
e.g. "Log count (Error+) is at least 5 in 5 min", choose the channels, and watch **Incidents**.
A rule fires once when its condition becomes true and resolves once when it becomes false; each transition sends one notification per channel
(retried up to 5 times, then marked *Failed* in History). If a window has no data, the rule keeps its current state.
Generic webhooks receive JSON `{event: "alert.fired"|"alert.resolved", ruleName, severity, value, threshold, message, incidentId, timestamp}`.
To try it against a local receiver, run the API with `Alerts__AllowPrivateWebhookTargets=true`.

## Configuration (environment variables)
| Variable | Purpose | Default |
|---|---|---|
| `ConnectionStrings__Postgres` | PostgreSQL connection string | dev: built from `.env` `DB_*` |
| `Jwt__Key` | HMAC signing key, **â‰¥ 32 chars, required** (app refuses to start otherwise) | dev: `JWT_KEY` from `.env` (no key is committed) |
| `Jwt__AccessTokenMinutes` / `Jwt__RefreshTokenDays` | Token lifetimes | 15 / 14 |
| `Auth__SecureCookies` | `Secure` flag on the refresh cookie | `true` (false in Development) |
| `Database__MigrateOnStartup` | Apply EF migrations at boot | `false` (true in Development / Docker) |
| `RateLimit__AuthPerMinute` / `RateLimit__IngestPerMinute` | Per-IP (auth) and per-key (ingest) limits | 20 / 600 |
| `Proxy__TrustForwardedHeaders` | Trust `X-Forwarded-*` (set when behind nginx) | `false` |
| `Https__Redirect` | HSTS + HTTPS redirect outside Development | `false` |
| `POSTGRES_PASSWORD`, `JWT_KEY`, `SECURE_COOKIES` | `.env` values used by docker-compose | see `.env.example` |
| `Alerts__Enabled` | Run the background rule evaluator | `true` |
| `Alerts__IntervalSeconds` | Evaluation interval (clamped to 5â€“3600) | `30` |
| `Alerts__AllowPrivateWebhookTargets` | Let notification channels reach loopback/private addresses. **Leave `false` in production** (SSRF protection); set `true` only to test against a local receiver | `false` |
| `Alerts__PublicUrl` | Base URL of the web UI, added as a link in notifications | empty |
| `Retention__InfraSampleDays` | Days of host readings kept | `30` |
| `Billing__TrialDays` / `Billing__ContactUrl` | Free-trial length for new sign-ups (0-90) / where "Contact sales" on the Billing page points (`https://` or `mailto:`) | `14` / empty |
| `SuperAdmin__Email` / `SuperAdmin__Password` | Platform operator account, created on start if missing (dev: `SUPERADMIN_EMAIL` / `SUPERADMIN_PASSWORD` in `.env`) | empty |
| `SuperAdmin__RequireMfa` / `ImpersonationMinutes` | Admin API needs MFA / support-session lifetime | `true` (false in Development) / `30` |
| `DSECURE_TEST_PG` | Admin connection string for tests | dev Postgres |

## API (Chunk 1)
| Method & path | Auth | Notes |
|---|---|---|
| `POST /api/auth/register` | â€“ | creates user + organization (caller becomes Owner) |
| `POST /api/auth/login` Â· `refresh` Â· `logout` | â€“ / cookie | refresh token is an httpOnly cookie, rotated on every use |
| `GET /api/auth/me` | JWT | |
| `GET/POST /api/applications`, `GET/DELETE /api/applications/{id}` | JWT (writes: Developer+) | delete = archive + revoke keys |
| `GET/POST /api/applications/{id}/api-keys`, `DELETE â€¦/{keyId}` | JWT (writes: Developer+) | secret returned only by POST |
| `POST /api/ingest/logs` | `X-API-Key` | â‰¤ 1000 logs / 2 MB per call; `202` after durable write |
| `POST /v1/traces` Â· `/v1/metrics` Â· `/v1/logs` | `X-API-Key` | **OTLP/HTTP protobuf** (gzip ok, â‰¤ 4 MB); `200` after durable write. JSON and gRPC are not supported |
| `GET /api/traces`, `GET /api/traces/{traceId}` | JWT | search (`service, traceId, errorsOnly, minDurationMs, from, to, applicationId`) and span tree |
| `GET /api/apm/services` · `series` · `endpoints` · `slow-transactions` · `errors` · `database` · `external` · `code` · `service-map` | JWT | read-only APM; `applicationId, service, from, to` (default last hour, max 31 days) plus `sort`, `minDurationMs`, `recent`, `limit` where relevant |
| `GET /api/metrics/names`, `GET /api/metrics/query` | JWT | `name, agg=Avg|Sum|Min|Max|Count, from, to, bucketSeconds, applicationId` |
| `GET /api/logs` | JWT | `applicationId, levels, search, service, environment, host, traceId, from, to, page, pageSize` |
| `GET /api/logs/stats` · `/facets` · `/export?format=csv|ndjson` | JWT | analytics, filter values, download (same filters; export capped at `Logs:MaxExportRows`, audited) |
| `PUT /api/organization/log-retention` | JWT (Administrator+) | `{ "days": 1..365 }` or `{ "days": null }` for the default |
| `GET/POST /api/alert-rules`, `GET/PUT/DELETE /api/alert-rules/{id}` | JWT (writes: Developer+) | signals `LogCount`, `Metric`, `TraceErrors`, `TraceLatency`, `HostMetric`, `HostsDown`; deleting a rule resolves its open incidents |
| `GET /api/alert-events` | JWT | rule fired/resolved history incl. notification delivery status |
| `GET/POST /api/notification-channels`, `DELETE â€¦/{id}`, `POST â€¦/{id}/test` | JWT (writes: Developer+) | Webhook / Slack / Teams; the URL is encrypted at rest and never returned |
| `GET /api/incidents`, `GET /api/incidents/{id}`, `POST â€¦/{id}/acknowledge`, `POST â€¦/{id}/resolve` | JWT (writes: Developer+) | opened when a rule fires, auto-resolved on recovery |
| `GET /api/announcements` | JWT | announcements currently in effect (banner) |
| `GET /api/admin/me` | JWT | am I a super admin, and may I use the portal (MFA)? |
| `GET /api/admin/overview` · `usage` · `system` · `audit` | super admin | platform analytics, per-organization usage + table sizes, health/jobs/queues, platform audit log |
| `GET /api/admin/organizations` · `…/{id}`, `POST …/{id}/suspend` · `unsuspend`, `PUT …/{id}/limits` | super admin | customer organizations; suspend needs a reason; limits = max members/apps + log-retention ceiling |
| `GET /api/admin/users` · `…/{id}`, `POST …/{id}/disable` · `enable` · `revoke-sessions` · `impersonate`, `PUT …/{id}/verification` | super admin | customer accounts; disable and impersonate need a reason |
| `PUT /api/admin/maintenance`, `GET/POST /api/admin/announcements`, `DELETE …/{id}` | super admin | maintenance mode; announcements |
| `POST /api/ingest/infra` · `POST /api/ingest/kubernetes` | API key | host / cluster reports from the dSecure agent |
| `GET /api/infra/overview` · `hosts` · `hosts/{id}` · `hosts/{id}/series` · `containers` · `services` · `kubernetes/clusters[/{id}]` | JWT | infrastructure views (`applicationId` filter); `DELETE /api/infra/hosts/{id}` and `…/kubernetes/clusters/{id}` need Developer+ |
| `GET /health` | â€“ | |

OpenAPI document: `GET /openapi/v1.json` (Development only).

See [Agent.md](Agent.md) for the current project registry.
