# dSecure User Guide

dSecure brings your application logs, traces, metrics, servers, alerts and security events into one place.

## Contents
1. [Key concepts](#1-key-concepts)
2. [Getting started](#2-getting-started)
3. [Connect your application](#3-connect-your-application)
4. [Finding your way around](#4-finding-your-way-around)
5. [Overview and applications](#5-overview-and-applications)
6. [Logs](#6-logs)
7. [Traces](#7-traces)
8. [Metrics](#8-metrics)
9. [Application performance (APM)](#9-application-performance-apm)
10. [Infrastructure](#10-infrastructure)
11. [Uptime monitoring](#11-uptime-monitoring)
12. [Dashboards](#12-dashboards)
13. [Security](#13-security)
14. [Vulnerabilities](#14-vulnerabilities)
15. [Alerts and incidents](#15-alerts-and-incidents)
16. [Assistant (AI)](#16-assistant-ai)
17. [Reports](#17-reports)
18. [Support](#18-support)
19. [Settings: account, organization and team](#19-settings-account-organization-and-team)
20. [Plans, limits and invoices](#20-plans-limits-and-invoices)
21. [Troubleshooting](#21-troubleshooting)
22. [What dSecure does not do](#22-what-dsecure-does-not-do)

---

## 1. Key concepts

| Term | Meaning |
|---|---|
| **Organization** | Your company's private workspace. Nothing in it is visible to other organizations. |
| **Application** | One service you monitor, in one environment (for example *Orders API*, Production). |
| **API key** | The secret an application or server uses to send data. Shown **once**. |
| **Telemetry** | The data sent to dSecure: logs, traces, metrics and server reports. |
| **Alert rule** | A condition dSecure checks regularly. |
| **Incident** | Opened when a rule fires, resolved when it recovers. |
| **Security event** | Something suspicious found in your telemetry. Repeats are merged and counted. |
| **Monitor** | A website, port, server name or DNS name that dSecure checks from outside. |
| **Vulnerability** | A known weakness: an outdated package, an exposed port or a website setting. |

### Roles
| Can do | Viewer | Developer | Administrator | Owner |
|---|:--:|:--:|:--:|:--:|
| View all telemetry and dashboards | ✔ | ✔ | ✔ | ✔ |
| Manage applications, API keys, alerts, channels, incidents, security events, block list, monitors, dashboards, vulnerability findings | | ✔ | ✔ | ✔ |
| Manage members and invitations, view the audit log and invoices, set log retention, rename the organization, schedule report emails, switch the assistant on | | | ✔ | ✔ |

Everyone, including Viewers, can open support requests. An organization always keeps at least one Owner. Nobody can change their own role.

## 2. Getting started

### Create your account
1. Open your dSecure address and choose **Create an account**.
2. Enter your name, organization name, work email and a password (8–128 characters).
3. Open the verification email and follow the link (valid for 24 hours). You cannot sign in until you do.
4. **Sign in.** New organizations start with a free trial (14 days by default).

Did not receive the email? The sign-in page offers **Send it again**. Forgot your password? Use the link on the sign-in page; the reset link is valid for 60 minutes.

### Turn on two-factor authentication (recommended)
**Settings → Security → Two-factor authentication → Start.** Scan the QR code with an authenticator app, enter the code, and **save the recovery codes** somewhere safe. Each code works once. After 5 wrong codes, sign-in with a code is locked for 15 minutes.

### Install as an app
dSecure can be installed from the browser (address bar **Install** icon, or **Add to Home Screen** on a phone). It needs a connection; there is no offline mode.

## 3. Connect your application

### Step 1: register it
**Applications → Register application.** Give it a name and environment.

### Step 2: create a key
Open the application → **API keys** → **Generate**. Copy the key or the ready-made settings now: the key cannot be shown again. Lost it? Revoke it and create another.

### Step 3: send data (no code changes)
dSecure accepts standard **OpenTelemetry** over HTTP (protobuf). The **API keys** tab shows these settings with your address filled in, and the agent commands for .NET, Node.js, Python, Java and PHP:

```bash
OTEL_EXPORTER_OTLP_ENDPOINT=https://your-dsecure-address
OTEL_EXPORTER_OTLP_PROTOCOL=http/protobuf      # gRPC and JSON are not supported
OTEL_EXPORTER_OTLP_HEADERS=X-API-Key=<your key>
OTEL_SERVICE_NAME=my-service
OTEL_TRACES_EXPORTER=otlp
OTEL_METRICS_EXPORTER=otlp
OTEL_LOGS_EXPORTER=otlp
OTEL_METRIC_EXPORT_INTERVAL=10000
```

No agent for your language? Post logs directly:

```bash
curl -X POST https://your-dsecure-address/api/ingest/logs \
  -H "Content-Type: application/json" -H "X-API-Key: <your key>" \
  -d '{"logs":[{"level":"error","message":"Payment failed","service":"orders","host":"web-1"}]}'
```
Up to 1,000 entries and 2 MB per request. Levels: `trace`, `debug`, `info`, `warning`, `error`, `critical`.

> Never put passwords, tokens or personal data in logs. dSecure stores what you send.

## 4. Finding your way around
The sidebar is grouped into **Monitor** (Overview, Applications, APM, Infrastructure, Uptime, Dashboards), **Explore** (Logs, Traces, Metrics), **Respond** (Security, Vulnerabilities, Alerts, Incidents) and **Workspace** (Assistant, Reports, Support, Settings). On a phone, open it with the menu button.

The top bar has:
- **Live**: how often data on screen refreshes (Off, 5, 10 or 30 seconds). It pauses when the tab is hidden. Heavy views refresh no faster than every 15 seconds, and lists refresh only on their first page.
- **Theme**: light, dark or follow your system.
- **Sign out.**

Filters are kept in the page address, so you can bookmark or share a view with a colleague.

## 5. Overview and applications
- **Overview** shows your applications, how many are sending data, the last 24 hours of logs and errors, and recent errors.
- **Applications** lists each application with its status: **Receiving data** (something in the last 5 minutes), **No recent data**, or **Waiting for data**. Search, filter by environment, and jump to its logs, APM, traces or metrics.
- An application's **Overview** tab has a setup checklist and 24-hour health. Removing an application archives it and revokes its keys.

## 6. Logs
**Explorer** tab:
- Search text in messages and exceptions, or paste a trace ID.
- Filter by time range, application, level, service, environment and host.
- Select a row to see the message, exception and properties, open its trace, copy it as JSON, or show more from the same service or host.
- **Live tail** refreshes the newest entries every 3 seconds.
- **Export CSV** or **NDJSON** downloads the matching logs (up to 50,000 by default). Exports are recorded in the audit log.

**Analytics** tab: volume over time by level, totals, noisiest services and the most frequent warning and error patterns.

Logs older than your retention period are **permanently deleted** (see [section 19](#19-settings-account-organization-and-team)).

## 7. Traces
A trace follows one request through your services.
- Filter by service, application, time range, minimum duration, **Errors only**, or a trace ID.
- Open a trace to see its duration, spans, time spent per service and the **span waterfall**. Jump between errors, inspect attributes and events, and copy the trace ID.

## 8. Metrics
Pick a metric, an aggregation (Avg, Sum, Min, Max, Count), an application and a time range. The page shows the chart and the latest, lowest, mean and highest points, and downloads them as CSV. Counters arrive as running totals, so **Max** is usually what you want for them.

## 9. Application performance (APM)
APM is calculated from your traces; no extra setup.

| Tab | Answers |
|---|---|
| **Services** | Which service is slow or failing? Throughput, error rate, average and p95/p99. |
| **Service map** | Who calls whom, including databases and external services. |
| **Requests** | Which endpoints cost the most time? |
| **Slow transactions** | Which requests were slow compared with the usual? |
| **Errors** | Errors grouped by similar message. |
| **Database** | Which queries are slow or frequent? |
| **External services** | Which third parties are slow or failing? |
| **Code insights** | Where time goes inside instrumented code. |

Without a service selected you also see services that **need attention** (error rate 5 % or more, or p95 of 1 second or more). p95 means 95 % of requests were faster than this.

## 10. Infrastructure
Install the dSecure agent to monitor servers (Windows or Linux), Docker containers and Kubernetes.

### Add a server
**Infrastructure → Add a server**:
1. Choose **Windows**, **Linux**, **Docker** or **Kubernetes**.
2. Optionally list services to watch and addresses to check.
3. Create the connection key.
4. Run the generated installer: a downloaded file on Windows (run it and approve the administrator prompt), a pasted script on Linux or Docker, a manifest on Kubernetes.
5. Wait for the page to confirm the connection.

The installer contains your API key. Delete the file afterwards.

### What you see
- **Dashboard**: hosts up and down, average CPU and memory, nearly full disks, stopped services, failing checks.
- **Hosts**: each server's CPU, memory, network, disk and load over time, uptime, processes, services, checks and containers.
- **Containers**, **Services & checks**, **Kubernetes** (nodes, workloads, pods).

A host is **down** after three missed reports (at least 90 seconds). Deleting a host removes its history.

## 11. Uptime monitoring
**Uptime → New monitor** checks something from the dSecure server, so you hear about an outage even when your application cannot report it.

| Type | Address example | Up when |
|---|---|---|
| Website or API | `https://example.com/health` | It answers with a successful status (or the one you expect) and contains your text, if you gave one |
| Port | `db.example.com:5432` | A connection can be opened |
| Ping | `server.example.com` | It replies |
| DNS | `example.com` | The name resolves |

Choose how often to check (60 seconds to 1 hour) and after how many failures in a row it counts as **down**. Select a monitor's name to see 24 hours of response times and recent failures. **Check now** runs it immediately.

For HTTPS addresses you also see when the certificate expires and who issued it. DNS monitors show the answer and when it last changed.

Limits: 20 monitors per organization. Only public addresses can be checked. Checks come from one location (your dSecure server).

To be told about outages, create an alert rule on **Uptime monitors down** or **Days until a certificate expires** ([section 15](#15-alerts-and-incidents)).

## 12. Dashboards
**Dashboards → New dashboard**, name it and add up to 20 widgets: requests, request errors, response time (p95), log volume, any custom metric, servers up and down, security events, uptime monitors, open vulnerabilities and open incidents. Reorder them, make a widget full width, or limit a chart to one application.

- **Share with everyone in the organization** lets colleagues see it; otherwise only you do.
- The time range at the top (1 hour to 7 days) applies to the charts and security events.
- **Compare with the period before** draws the previous period as a dashed line.

## 13. Security
dSecure inspects your logs, requests and server reports **as they arrive** and lists what looks suspicious.

| Category | Detected when |
|---|---|
| Brute force | 10 failed sign-ins from one source within a 10-minute window |
| SQL injection, XSS, malicious request | Attack patterns in a request address or log message |
| Unauthorized access | 20 refused requests (401/403) or access-denied messages from one source in 10 minutes |
| Privilege escalation | A log reports a user being added to an administrator group |
| Malware | Known malicious process names, or your own listed process names |
| Ransomware | Messages showing backup deletion or ransom-note activity |
| Vulnerability | Secrets written to logs; unencrypted (`http://`) calls to outside services |
| IP reputation | A request from an address on a public block list or your own |
| Suspicious activity | Scanner tools; 30 unknown pages or 20 server errors from one address in 10 minutes |

**Event timeline**: filter by time, application, category, severity, status or source address. Open an event to see the evidence (passwords and tokens are masked), then **Acknowledge**, **Dismiss** or **Reopen** it. Events below a threshold have severity **Info** and are hidden unless you choose *Info*. Events are kept 90 days.

**Threat intelligence**: add IP addresses, ranges (no wider than /8) or process names to your block list, and see which public lists are loaded. Listing something **raises an event; it does not block it**.

**Get notified**: create an alert rule with **Alert on → Security events** and choose the minimum severity.

**Requirement:** for address-based detection your application must send the caller's address (`client.address` on server spans, or a `ClientIp` log property).

## 14. Vulnerabilities
**Vulnerabilities** lists known weaknesses, their severity and how to fix them.

| Where it comes from | What you do |
|---|---|
| **Packages** | Upload `package-lock.json`, `packages.lock.json`, a `.csproj`, `requirements.txt` or `composer.lock` for an application. Package names and versions are checked against the public [OSV](https://osv.dev) database, and again every day. |
| **Servers** | Nothing: the agent reports listening ports, and risky ones (databases, Redis, Telnet, the Docker API and so on) are listed. Linux only. |
| **Websites and APIs** | Add an uptime monitor: plain HTTP, certificates that are invalid or about to expire, and missing security headers are listed. |

Upload from your build pipeline, so the list follows what you deploy:

```bash
jq -Rs '{fileName:"package-lock.json", content:.}' package-lock.json | \
  curl -X POST https://your-dsecure-address/api/ingest/dependencies \
    -H "Content-Type: application/json" -H "X-API-Key: <your key>" --data-binary @-
```

**Ignore** a finding you accept (and **Reopen** it later). A finding is marked **Resolved** by itself when a new upload or check no longer shows it. A listed port is open on the server; whether the internet can reach it depends on your firewall.

This is a check of versions and settings, not a penetration test: it does not scan your source code or container images.

## 15. Alerts and incidents

### 1. Add a notification channel
**Alerts → Notification channels → Add channel**: Email, Slack, Microsoft Teams or a generic webhook. Use **Send test** to check it. Email goes only to members of your organization (up to 10 per channel). Webhook addresses are stored encrypted and never shown again.

### 2. Create a rule
**Alerts → Rules → New rule.**

| Alert on | Use it for |
|---|---|
| Log count | "5 or more errors in 5 minutes", optionally containing some text |
| Metric value | A metric's average, sum, minimum, maximum or count |
| Traces with errors | Number of failing traces |
| Request latency (ms) | Average or maximum request time |
| Host metric | CPU, memory, swap, disk or load across your hosts |
| Hosts not reporting | A server has gone silent |
| Security events | Open events of a chosen severity or worse |
| Uptime monitors down | More monitors are down than the threshold (use 0 for any) |
| Days until a certificate expires | Use *is below* 14 to be warned two weeks ahead |

Set the comparison, threshold, time window, severity and channels. Rules are checked every 30 seconds by default.

- **Is above usual by (%)** finds unusual behaviour without a fixed limit: it compares the current window with the 24 windows before it. Available for log count, traces with errors, and averages of metrics, host metrics and request latency.
- **Repeat at most every** stops a flapping rule from notifying again and again. Skipped notifications show as *Suppressed* in History.
- **Escalate if unacknowledged after** sends one more notification, to the channels you choose, if the incident is still *Open*.

### 3. Respond
A rule notifies once when it starts firing and once when it recovers, and opens an **incident**. Under **Incidents** you can **assign** it to a member (they get an email), **Acknowledge** it, mark it **Investigating**, **Resolve** it and finally **Close** it. It resolves automatically on recovery. **Explain** asks the assistant about it. **Alerts → History** shows every notification and whether it was delivered.

## 16. Assistant (AI)
Ask questions in plain language: *what needs my attention?*, *why are these errors happening?*, *how can I make the slowest endpoint faster?* **Explain** links on incidents and security events open the assistant on that item.

- It is available only if your provider has set it up, and **off until an Administrator switches it on** for your organization.
- When on, each question sends a summary of your organization's telemetry (log messages, error texts, service and host names, incidents, security findings) to Anthropic, the maker of the Claude model. Keep personal data and secrets out of your logs.
- It only reads: it cannot change anything.
- Answers can be wrong. Check important conclusions against the data. Conversations are not saved.

## 17. Reports
**Reports** summarizes **Performance, Infrastructure, Security, Incidents** or **Usage** for the last 24 hours, 7 days or 31 days.
- **CSV** downloads the tables. **Print / PDF** opens the print window, where you can save as PDF.
- Administrators can **schedule** a report by email: daily, Mondays (weekly) or the 1st of the month, at 06:00 UTC, to members of the organization.

## 18. Support
**Support → New request** sends a question, problem or billing request to your provider. Replies appear in the same conversation and you get an email. Do not include passwords or API keys. Support stays available when your plan has ended.

## 19. Settings: account, organization and team

| Tab | What you can do |
|---|---|
| **Security** | Change password, two-factor authentication, see and sign out sessions |
| **Organization** | Rename, set log retention, create or switch organizations |
| **Team** | Invite people by email, change roles, remove members. Invitations expire after 7 days. |
| **Plan & billing** | Your plan, usage against limits, trial days left, invoices (Administrators) |
| **Audit log** | Who did what (Administrators and Owners) |

Removing a member cuts off their access immediately.

## 20. Plans, limits and invoices

| Plan | Members | Applications | Hosts | Log retention |
|---|--:|--:|--:|--:|
| Trial / Starter | 5 | 5 | 10 | 14 days |
| Team | 25 | 25 | 50 | 30 days |
| Business | 100 | 100 | 250 | 90 days |

Your provider may set different limits for your organization. When a plan ends, the console is locked and incoming data is refused until a plan is assigned; existing data is kept. There is no online payment. To upgrade, downgrade or cancel, choose **Request a plan change** (or **Contact sales**). Invoices appear under **Settings → Plan & billing**; open one to print it or save it as PDF.

## 21. Troubleshooting

| Problem | Check |
|---|---|
| Application shows *Waiting for data* | Endpoint address, `X-API-Key` header, protocol `http/protobuf`, and that the key is not revoked |
| `401` when sending | Wrong or revoked key, suspended organization or ended plan |
| `415` when sending traces | Your exporter uses gRPC or JSON; switch to `http/protobuf` |
| `429` | Too many requests; batch your data |
| No APM data | Traces must be arriving, and the chosen time range must include them |
| No security events from requests | Caller addresses are not being sent; attempts may be below the threshold (choose *Info*) |
| No verification or invitation email | Check spam; ask your administrator whether email is configured |
| Alert never notifies | Rule enabled, channel selected, **Send test** works, check **History** |
| "Plan required" | Your trial or plan has ended |
| Monitor shows *Blocked* | The address is private or internal; only public addresses can be checked |
| Dependency file not accepted | It must be one of the listed files, with exact versions |
| Assistant not available | Your provider has not set it up, or an Administrator has not switched it on |

## 22. What dSecure does not do
- It **does not block** attacks, and it is not an antivirus. It does not watch files, and it does not scan source code or container images.
- Uptime checks come from one location, not from several regions.
- No online payment; plans are switched on by your provider.
- No metric tag filtering or "for N minutes" alert conditions.
- Log search is plain text, not a query language.
- Only logs have a selectable retention period; traces and metrics are not trimmed automatically.
- The agent supports Windows and Linux, not macOS.
