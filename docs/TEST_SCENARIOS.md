# dSecure Test Scenarios

Manual acceptance tests for every feature. The data-sending commands and their main results were checked against a real API on 2026-12-23; the screen-by-screen steps have not been run yet.
Run them on a **test installation**, never on production data:
several scenarios send attack strings, delete records and suspend organizations.

**How to record results:** mark each row Pass / Fail / Blocked, with the build and date.

## 0. Test setup

### 0.1 What you need
- A running dSecure (web address, called `WEB`; local development: `http://localhost:3000`) and its API address (`API`; local: `http://localhost:5157`).
- Email configured (for verification, reset and invitations). In development without SMTP, the message text is printed in the API console.
- A super admin account for section 14.
- Python 3.9+ to send test data. For traces and metrics also run:
  ```bash
  pip install opentelemetry-sdk opentelemetry-exporter-otlp-proto-http
  ```

### 0.2 Test accounts
Create two organizations, **Org A** and **Org B** (two different emails). In Org A invite one **Viewer** and one **Developer**.
In Org A register the application **Shop** (Production) and create an API key. Do the same in Org B.

### 0.3 Test data script
Save this as `send_test_data.py`, then set the address and key:

```powershell
# PowerShell
$env:DSECURE_URL = "http://localhost:5157"; $env:DSECURE_KEY = "nxm_your_key"
```
```bash
# bash
export DSECURE_URL=http://localhost:5157 DSECURE_KEY=nxm_your_key
```

Run `python send_test_data.py <command>` with `logs`, `attacks`, `bruteforce`, `host`, `cluster`, `traces` or `metrics`.

```python
import json, os, sys, time, urllib.request

URL = os.environ["DSECURE_URL"].rstrip("/")
KEY = os.environ["DSECURE_KEY"]

def post(path, body):
    req = urllib.request.Request(URL + path, json.dumps(body).encode(), {"Content-Type": "application/json", "X-API-Key": KEY})
    with urllib.request.urlopen(req, timeout=30) as r:
        print(path, r.status)

def logs(*entries):
    post("/api/ingest/logs", {"logs": list(entries)})

def log(level, message, **extra):
    return {"level": level, "message": message, "service": "shop-api", "host": "web-01", **extra}

def send_logs():
    logs(*[log("info", f"Order {i} created") for i in range(1, 11)],
         log("warning", "Stock is low for item 42"),
         *[log("error", f"Payment failed for order {i}", exception="TimeoutException: gateway did not answer") for i in range(1, 7)])

def send_attacks():
    logs(log("warning", "GET /search?q=1' OR '1'='1", properties={"ClientIp": "203.0.113.7"}),
         log("warning", "GET /c?text=<script>alert(1)</script>"),
         log("warning", "GET /download?file=../../../etc/passwd"),
         log("warning", "usermod -aG sudo intern"),
         log("error", "Executed: vssadmin delete shadows /all"),
         log("error", "Miner connecting to stratum+tcp://pool.example:3333"),
         log("info", "Connecting with password=SuperSecret123"),
         log("info", "Request received", properties={"ClientIp": "198.51.100.20"}))

def send_bruteforce():
    logs(*[log("warning", f"Failed password for user{i} from 203.0.113.99") for i in range(12)])

def send_host():
    post("/api/ingest/infra", {
        "host": {"name": "test-host-01", "platform": "linux", "osDescription": "Test Linux", "cpuCores": 4,
                 "memoryTotalBytes": 8_000_000_000, "intervalSeconds": 10, "ipAddress": "10.0.0.5", "agentVersion": "test"},
        "cpuPercent": 97, "memoryUsedBytes": 7_200_000_000, "uptimeSeconds": 3600, "processCount": 120,
        "netRxBytesPerSec": 1000, "netTxBytesPerSec": 500, "swapUsedBytes": 0, "swapTotalBytes": 0,
        "disks": [{"mount": "/", "fileSystem": "ext4", "totalBytes": 100_000_000_000, "usedBytes": 91_000_000_000}],
        "topProcesses": [{"pid": 101, "name": "xmrig", "cpuPercent": 90, "memoryBytes": 1_000_000}],
        "services": [{"name": "nginx", "status": "Stopped"}],
        "checks": [{"name": "database", "kind": "tcp", "target": "db:5432", "up": False, "error": "refused"}],
        "containers": [{"id": "abc123", "name": "shop", "image": "shop:1", "state": "running", "cpuPercent": 5,
                        "memoryBytes": 100_000_000, "memoryLimitBytes": 500_000_000, "netRxBytesPerSec": 0, "netTxBytesPerSec": 0, "restartCount": 0}]})

def send_cluster():
    post("/api/ingest/kubernetes", {
        "clusterName": "test-cluster", "version": "1.31", "intervalSeconds": 15,
        "nodes": [{"name": "node-1", "ready": True, "cpuCapacityCores": 4, "memoryCapacityBytes": 8_000_000_000, "podCount": 2, "podCapacity": 110}],
        "pods": [{"namespace": "shop", "name": "web-1", "node": "node-1", "phase": "Running", "readyContainers": 1, "totalContainers": 1, "restarts": 0},
                 {"namespace": "shop", "name": "web-2", "node": "node-1", "phase": "Pending", "readyContainers": 0, "totalContainers": 1, "restarts": 7, "reason": "CrashLoopBackOff"}],
        "workloads": [{"namespace": "shop", "kind": "Deployment", "name": "web", "desired": 2, "ready": 1}]})

def resource(name):
    from opentelemetry.sdk.resources import Resource
    return Resource.create({"service.name": name})

def send_traces():
    from opentelemetry import trace
    from opentelemetry.sdk.trace import TracerProvider
    from opentelemetry.sdk.trace.export import BatchSpanProcessor
    from opentelemetry.exporter.otlp.proto.http.trace_exporter import OTLPSpanExporter
    from opentelemetry.trace import SpanKind as K, Status, StatusCode

    providers = {}
    for name in ("shop-api", "payment-api"):
        providers[name] = TracerProvider(resource=resource(name))
        providers[name].add_span_processor(BatchSpanProcessor(OTLPSpanExporter(endpoint=URL + "/v1/traces", headers={"X-API-Key": KEY})))
    shop, pay = (p.get_tracer("test") for p in providers.values())

    def server(path, status, ip="192.0.2.10", method="GET"):
        return {"http.request.method": method, "url.path": path, "client.address": ip, "http.response.status_code": status}

    for i in range(10):
        failed = i % 5 == 0
        with shop.start_as_current_span("POST /checkout", kind=K.SERVER, attributes=server("/checkout", 500 if failed else 200, method="POST")) as root:
            with shop.start_as_current_span("SELECT orders", kind=K.CLIENT, attributes={"db.system": "postgresql", "db.statement": f"SELECT * FROM orders WHERE id = {i}"}):
                time.sleep(0.05)
            with shop.start_as_current_span("charge card", kind=K.CLIENT, attributes={"server.address": "payment-api"}):
                with pay.start_as_current_span("POST /charge", kind=K.SERVER, attributes=server("/charge", 200, method="POST")):
                    time.sleep(0.05)
            with shop.start_as_current_span("send receipt", kind=K.CLIENT, attributes={"server.address": "mail.example.com", "url.full": "http://mail.example.com/send"}):
                time.sleep(1.2 if i == 3 else 0.02)
            if failed:
                root.record_exception(RuntimeError("card declined"))
                root.set_status(Status(StatusCode.ERROR, "card declined"))
    with shop.start_as_current_span("GET /.env", kind=K.SERVER, attributes=server("/.env", 404, "203.0.113.50")):
        pass
    for p in providers.values():
        p.shutdown()
    print("traces sent")

def send_metrics():
    from opentelemetry.sdk.metrics import MeterProvider
    from opentelemetry.sdk.metrics.export import PeriodicExportingMetricReader
    from opentelemetry.exporter.otlp.proto.http.metric_exporter import OTLPMetricExporter

    reader = PeriodicExportingMetricReader(OTLPMetricExporter(endpoint=URL + "/v1/metrics", headers={"X-API-Key": KEY}), 1000)
    provider = MeterProvider(resource=resource("shop-api"), metric_readers=[reader])
    meter = provider.get_meter("test")
    gauge, counter = meter.create_gauge("shop.queue.length"), meter.create_counter("shop.orders")
    for i in range(10):
        gauge.set(i * 3)
        counter.add(1)
        time.sleep(1)
    provider.shutdown()
    print("metrics sent")

{"logs": send_logs, "attacks": send_attacks, "bruteforce": send_bruteforce, "host": send_host,
 "cluster": send_cluster, "traces": send_traces, "metrics": send_metrics}[sys.argv[1]]()
```

## 1. Accounts and sign-in

| ID | Scenario | Steps | Expected result | Result |
|---|---|---|---|---|
| AUTH-01 | Register | Create an account with a new email | “Check your email” screen; no session |  |
| AUTH-02 | Sign in before verifying | Sign in with the new account | Refused; option to resend the email |  |
| AUTH-03 | Verify email | Follow the emailed link, sign in | Signed in; trial plan active |  |
| AUTH-04 | Reuse verification link | Open the same link again | Rejected |  |
| AUTH-05 | Weak input | Register with a 7-character password; with a used email | Validation error each time |  |
| AUTH-06 | Wrong password | Sign in with a wrong password | Generic error; no hint whether the email exists |  |
| AUTH-07 | Forgot password | Request reset, use link, sign in | New password works; old one fails; reused link rejected |  |
| AUTH-08 | Rate limit | Submit a wrong password more than 20 times in a minute | 429 Too many requests |  |
| AUTH-09 | Sign out | Sign out, press Back | No protected data; sign-in required |  |

## 2. Two-factor authentication and sessions

| ID | Scenario | Steps | Expected result | Result |
|---|---|---|---|---|
| MFA-01 | Enable | Settings → Security → Start, scan QR, enter code | Enabled; 10 recovery codes shown once |  |
| MFA-02 | Sign in with code | Sign out and in | Code requested; correct code signs in |  |
| MFA-03 | Recovery code | Use a recovery code twice | First succeeds, second fails |  |
| MFA-04 | Lockout | Enter 5 wrong codes | Locked for 15 minutes |  |
| MFA-05 | Disable | Turn off with password and code | Disabled; wrong password refused |  |
| MFA-06 | Sessions | Sign in from two browsers; sign out the other one | Other browser must sign in again (within 15 minutes) |  |
| MFA-07 | Change password | Change it while two browsers are signed in | Other sessions end; current one stays |  |

## 3. Organization, team and roles

| ID | Scenario | Steps | Expected result | Result |
|---|---|---|---|---|
| ORG-01 | Rename | Settings → Organization → Rename | New name shown everywhere |  |
| ORG-02 | Second organization | Create another organization and switch | Data is separate; no new free trial |  |
| ORG-03 | Invite new person | Team → invite, open link signed out | Account created and joined with the chosen role |  |
| ORG-04 | Invite wrong account | Open an invitation while signed in as a different email | Cannot accept |  |
| ORG-05 | Revoke invitation | Revoke, then open its link | Invitation not available |  |
| ORG-06 | Viewer is read-only | As Viewer, try to register an application, create a rule, dismiss a security event | Actions hidden or refused |  |
| ORG-07 | Developer limits | As Developer, try to invite or open the audit log | Not allowed |  |
| ORG-08 | Last owner | As the only Owner, have an Administrator try to demote or remove them | Refused |  |
| ORG-09 | Remove member | Remove the Viewer while they are signed in | Their next action fails immediately |  |
| ORG-10 | Audit log | Settings → Audit log after the steps above; use the filter | Actions listed with who and when |  |

## 4. Applications and API keys

| ID | Scenario | Steps | Expected result | Result |
|---|---|---|---|---|
| APP-01 | Register | Register **Shop** | Listed as *Waiting for data* |  |
| APP-02 | Duplicate name | Register the same name and environment again | Refused |  |
| APP-03 | Edit | Change the name and environment | Saved |  |
| APP-04 | Key shown once | Generate a key, close, reopen the tab | Only a masked prefix; never the full key |  |
| APP-05 | Connection help | Open API keys tab | Settings and .NET/Node/Python/Java commands shown |  |
| APP-06 | Receiving | `send_test_data.py logs` | Status *Receiving data*; checklist and 24 h numbers update |  |
| APP-07 | No recent data | Wait more than 5 minutes | Status *No recent data* |  |
| APP-08 | Search and filter | Search by name; click the health tiles; filter environment | List narrows correctly; URL keeps the filter |  |
| APP-09 | Revoke key | Revoke the key, send logs | 401; earlier data remains |  |
| APP-10 | Remove application | Delete it | Gone from the list; its keys refused |  |

## 5. Logs

| ID | Scenario | Steps | Expected result | Result |
|---|---|---|---|---|
| LOG-01 | Ingest | `logs` command, open Logs | 17 entries with correct levels, service and host |  |
| LOG-02 | Search | Search `Payment failed` | 6 errors |  |
| LOG-03 | Filters | Filter by level Error, then service, host, application, time range | Only matching rows |  |
| LOG-04 | Details | Open an error | Message, exception, properties; *Copy as JSON* works |  |
| LOG-05 | Related | *More from this service / host* | Filter applied |  |
| LOG-06 | Live tail | Turn on Live tail, send logs again | New rows appear within about 3 seconds |  |
| LOG-07 | Analytics | Open Analytics | Chart, level totals, top services, a “Payment failed” pattern counted 6 |  |
| LOG-08 | Export | Export CSV and NDJSON with a filter | Files contain only matching rows; audit entry added |  |
| LOG-09 | Formula safety | Send a log whose message starts with `=1+1`, export CSV | Value is prefixed with an apostrophe |  |
| LOG-10 | Retention | Set retention to 1 day (Administrator) | Saved; logs older than 1 day removed at the next hourly cleanup |  |
| LOG-11 | Bad input | Post an empty `logs` array | 400 |  |

## 6. Traces

| ID | Scenario | Steps | Expected result | Result |
|---|---|---|---|---|
| TRC-01 | Ingest | `traces` command, open Traces | Traces listed with duration and status |  |
| TRC-02 | Errors only | Tick *Errors only* | Only the failed checkouts (2) |  |
| TRC-03 | Duration | Minimum duration > 1 s | The one slow checkout |  |
| TRC-04 | Waterfall | Open a checkout trace | Nested spans across shop-api and payment-api |  |
| TRC-05 | Time by service | Check the panel | Both services listed |  |
| TRC-06 | Errors in trace | Open a failed trace, use next error | Jumps to the failed span; exception event shown |  |
| TRC-07 | Deep link | Copy the trace ID, search it; search it in Logs too | Same trace found |  |

## 7. Metrics

| ID | Scenario | Steps | Expected result | Result |
|---|---|---|---|---|
| MET-01 | Ingest | `metrics` command | `shop.queue.length` and `shop.orders` listed |  |
| MET-02 | Chart | Choose each metric | Chart and latest/lowest/mean/highest values |  |
| MET-03 | Aggregation | Switch Avg, Max, Min | Values change consistently |  |
| MET-04 | Search and CSV | Search `queue`; download CSV | List filtered; CSV matches the chart |  |
| MET-05 | Empty range | Pick a window with no data | Friendly empty message |  |

## 8. APM

| ID | Scenario | Steps | Expected result | Result |
|---|---|---|---|---|
| APM-01 | Services | After `traces`, open APM | shop-api error rate about 20 % of its requests shown; listed as needing attention |  |
| APM-02 | Service detail | Select shop-api | Throughput, error and latency charts; links to logs and traces |  |
| APM-03 | Service map | Open tab | shop-api → payment-api, database and mail.example.com |  |
| APM-04 | Requests | Open tab, change sorting | `/checkout` with counts and percentiles |  |
| APM-05 | Slow transactions | Threshold > 1 s | The slow checkout |  |
| APM-06 | Errors | Open tab | “card declined” grouped with 2 occurrences (plus “gateway did not answer”, 6, from the `logs` command) |  |
| APM-07 | Database | Open tab | One SELECT with numbers replaced, 10 calls |  |
| APM-08 | External services | Open tab | mail.example.com (payment-api is traced, so it is not external) |  |
| APM-09 | Code insights | Open tab after sending your own instrumented app | Internal spans ranked by own time (empty with the script data) |  |

## 9. Infrastructure

| ID | Scenario | Steps | Expected result | Result |
|---|---|---|---|---|
| INF-01 | Report | `host` command | test-host-01 appears with CPU 97 %, disk 91 %, one container |  |
| INF-02 | Dashboard | Open Infrastructure | 1 stopped service, 1 failing check, 1 nearly full disk |  |
| INF-03 | Host detail | Open the host; change chart range | Charts, disks, processes, services, checks, containers |  |
| INF-04 | Down | Stop sending for 90 seconds | Host shown *down* |  |
| INF-05 | Containers and services | Open those tabs; search and filter | Items listed and filtered |  |
| INF-06 | Kubernetes | `cluster` command | 1 node, 2 pods, 1 unhealthy, 1 degraded workload |  |
| INF-07 | Windows installer | Add a server → Windows on a test machine | Installs as a service; page confirms connection |  |
| INF-08 | Linux installer | Same on a systemd Linux machine | Service running; host appears |  |
| INF-09 | Docker installer | Same on a Docker host | Agent container running; containers listed |  |
| INF-10 | Kubernetes installer | Apply the manifest on a test cluster | Cluster appears |  |
| INF-11 | Delete host | Delete test-host-01 | Removed with history; audit entry |  |

## 10. Security

| ID | Scenario | Steps | Expected result | Result |
|---|---|---|---|---|
| SEC-01 | Attack patterns | `attacks` command, open Security | SQL injection, XSS, path traversal, privilege change, ransomware, malware, secret-in-log events |  |
| SEC-02 | Masking | Open the “Secret written to logs” event | Evidence shows `password=***` |  |
| SEC-03 | Brute force | `bruteforce` command once | High “Brute force” event from 203.0.113.99 with 12 hits (if the send straddled a 10-minute boundary, send again) |  |
| SEC-04 | Probe | `traces` command | “Probe for sensitive files” (Low) for /.env; “Unencrypted call to mail.example.com” |  |
| SEC-05 | Malware process | `host` command | Critical event for process `xmrig` |  |
| SEC-06 | Block list | Threat intelligence → add `198.51.100.0/24`, wait 1 minute, run `attacks` | IP reputation event for 198.51.100.20 |  |
| SEC-07 | Bad block list | Add `0.0.0.0/0` or `abc` | Refused |  |
| SEC-08 | Public feeds | Open Threat intelligence on a server with internet access | Feeds listed with address counts |  |
| SEC-09 | Filters | Filter by category, severity, source address, status | Timeline narrows correctly |  |
| SEC-10 | Triage | Acknowledge, dismiss, reopen | Status changes; leaves or joins the Open list; audit entry |  |
| SEC-11 | Alert | Create a *Security events* rule (High+) with a webhook, run `attacks` | Notification and incident within a minute |  |
| SEC-12 | No false alarm | Send only the `logs` command in a fresh organization | No security events |  |

## 11. Alerts, channels and incidents

| ID | Scenario | Steps | Expected result | Result |
|---|---|---|---|---|
| ALR-01 | Add channel | Add a Slack, Teams or webhook channel; *Send test* | Test message received; address not shown again |  |
| ALR-02 | Private address | Add `http://127.0.0.1/x` on a production setting | Refused |  |
| ALR-03 | Log rule | Error count ≥ 5 in 5 min, then `logs` | Fires once, incident opens |  |
| ALR-04 | No repeats | Wait several cycles | No duplicate notification |  |
| ALR-05 | Recovery | Send nothing for more than 5 minutes | Resolved notification; incident resolved |  |
| ALR-06 | Metric rule | `shop.queue.length` Max > 20, then `metrics` | Fires |  |
| ALR-07 | Trace rules | Traces with errors ≥ 1; latency Max > 1000 ms; `traces` | Both fire |  |
| ALR-08 | Host rules | Host metric CPU Max > 90; `host`. Then *Hosts not reporting* > 0 and stop sending | Both fire |  |
| ALR-09 | Incident actions | Acknowledge, then resolve | Status and times recorded |  |
| ALR-10 | Delivery failure | Point a channel at a URL answering 500 | Retried 5 times, then *Failed* in History |  |
| ALR-11 | Edit, disable, delete | Change a rule; disable; delete | Disabled rules do not fire; deleting resolves its incidents |  |

## 12. Plans and limits

| ID | Scenario | Steps | Expected result | Result |
|---|---|---|---|---|
| BIL-01 | Trial | Open Plan & billing as a new organization | Trial, days left, limits and usage |  |
| BIL-02 | Application limit | Register a 6th application on Trial | Refused with the reason |  |
| BIL-03 | Member and host limits | Invite past 5 members; report an 11th host | Refused |  |
| BIL-04 | Expired plan | Super admin: *End access now* | Console shows plan required; API key gets 401; Settings still opens |  |
| BIL-05 | Restore | Assign a plan | Access and the same key work again; data intact |  |

## 13. Look, mobile and installation

| ID | Scenario | Steps | Expected result | Result |
|---|---|---|---|---|
| UI-01 | Landing page | Open `WEB` signed out; switch theme | Readable in light and dark |  |
| UI-02 | Theme | Choose light, dark, system; reload | Choice remembered |  |
| UI-03 | Phone | Visit every page at 375 px width | Menu drawer works; no sideways page scrolling |  |
| UI-04 | Live refresh | Set 5 s on Hosts and send `host`; then Off | Updates by itself; stops when Off |  |
| UI-05 | Deep links | Copy a filtered Logs URL into a new tab | Same filters applied |  |
| UI-06 | Logo and icons | Check the tab icon; install the app | dSecure logo; installs and opens on Overview |  |
| UI-07 | Manifest | Open `WEB/manifest.json` and `WEB/robots.txt` | Both load |  |

## 14. Platform administration

| ID | Scenario | Steps | Expected result | Result |
|---|---|---|---|---|
| ADM-01 | Access | Open `/admin` as a normal user | Refused |  |
| ADM-02 | MFA required | Super admin without MFA on a production setting | Asked to set up MFA |  |
| ADM-03 | Overview, usage, health | Open each page | Totals, per-organization usage, jobs healthy |  |
| ADM-04 | Create | Add a user and an organization | Created; audit entry |  |
| ADM-05 | Edit and delete | Edit, then delete a test organization and user | Applied after confirmation; platform organization cannot be deleted |  |
| ADM-06 | Suspend | Suspend Org B with a reason | Org B blocked, its keys refused; unsuspend restores |  |
| ADM-07 | Disable user | Disable a user | Signed out at once; cannot sign in |  |
| ADM-08 | View as | Start a support session | Read-only banner; changes refused; recorded in both audit logs |  |
| ADM-09 | Limits and plan | Set custom limits and a plan | Customer sees them |  |
| ADM-10 | Reset password | Reset a customer password | Old sessions end; new password works |  |
| ADM-11 | Maintenance | Turn on maintenance | Customers see the notice and ingestion gets 503; admin still works |  |
| ADM-12 | Announcement | Publish and archive one | Banner appears, then disappears |  |

## 15. Security of dSecure itself

| ID | Scenario | Steps | Expected result | Result |
|---|---|---|---|---|
| PEN-01 | Organization isolation | As Org B, open the URL of an Org A application, trace and incident | 404 / nothing shown |  |
| PEN-02 | Lists stay separate | Send data as Org A; check every page as Org B | None of it appears |  |
| PEN-03 | Key scope | Send logs with Org B's key while naming Org A's ids in the body | Stored under Org B only |  |
| PEN-04 | Key is not a login | Call `GET API/api/logs` with only `X-API-Key` | 401 |  |
| PEN-05 | Anonymous | Call `GET API/api/applications` with no token | 401 |  |
| PEN-06 | Stored script | Send a log message containing `<script>alert(1)</script>` and open it | Shown as text; nothing runs |  |
| PEN-07 | Oversized request | Send more than 2 MB of logs | Rejected |  |

## 16. Uptime monitoring

| ID | Scenario | Steps | Expected result | Result |
|---|---|---|---|---|
| UP-01 | Add website monitor | Uptime → New monitor, `https://example.com`, Check now | Up, response time, certificate expiry and issuer |  |
| UP-02 | Outage | Point a monitor at a URL that returns 500; set failures to 2 | Down after the second failure; error shown |  |
| UP-03 | Keyword | Require text the page does not contain | Counts as a failure |  |
| UP-04 | Private address | Try `http://127.0.0.1/` and `http://169.254.169.254/` | Refused |  |
| UP-05 | Port, ping, DNS | Add one of each against a public host | Results shown; DNS shows the answer |  |
| UP-06 | Alert | Rule on Uptime monitors down, threshold 0; break a monitor | Incident and notification; resolves on recovery |  |
| UP-07 | Viewer | Open Uptime as a Viewer | No new, edit, delete or check buttons |  |

## 17. Vulnerabilities

| ID | Scenario | Steps | Expected result | Result |
|---|---|---|---|---|
| VULN-01 | Vulnerable package | Upload a `package-lock.json` containing lodash 4.17.15 | Findings with advisory, severity and fixed version |  |
| VULN-02 | Resolve by upgrade | Upload the same file name with a current version | Old findings become Resolved |  |
| VULN-03 | CI upload | Run the curl command from the user guide with an API key | File listed under the key’s application |  |
| VULN-04 | Unsupported file | Upload a random `.txt` | Refused with the supported list |  |
| VULN-05 | Exposed port | Run the agent on a Linux host with Redis listening on all addresses | Critical finding for port 6379 |  |
| VULN-06 | Website headers | Add a monitor for a site without HSTS | Finding listed |  |
| VULN-07 | Ignore / reopen | Ignore a finding, then reopen it | Status changes; counts follow |  |
| VULN-08 | Isolation | Look as Org B | No Org A findings or files |  |

## 18. Dashboards and reports

| ID | Scenario | Steps | Expected result | Result |
|---|---|---|---|---|
| DASH-01 | Create dashboard | Add one widget of each type, pick a metric for the metric widget | All show data or “No data” |  |
| DASH-02 | Sharing | Save one private and one shared; sign in as a colleague | Only the shared one is visible |  |
| DASH-03 | Compare | Tick Compare with the period before | Dashed line and both totals |  |
| DASH-04 | Reports | Open each of the five types | Tables load |  |
| DASH-05 | Download | CSV and Print / PDF | File downloads; print window shows the report only |  |
| DASH-06 | Formula safety | Log an error whose message starts with `=`, export the report CSV | Cell starts with a quote, not run as formula |  |
| DASH-07 | Schedule | Schedule to a member, then to an outside address | Member accepted; outsider refused |  |

## 19. Alert and incident workflow

| ID | Scenario | Steps | Expected result | Result |
|---|---|---|---|---|
| INC-01 | Email channel | Add an Email channel for yourself and Send test | Email arrives |  |
| INC-02 | Outside address | Add an Email channel for a non-member | Refused |  |
| INC-03 | Suppression | Set Repeat at most every 60; make the rule fire, recover, fire | Second time shows Suppressed |  |
| INC-04 | Escalation | Set Escalate after 1 minute; do not acknowledge | One Escalated notification only |  |
| INC-05 | Unusual behaviour | Rule “is above usual by 200%” on log count; send a burst | Fires |  |
| INC-06 | Workflow | Assign, Acknowledge, Investigate, Resolve, Close | Each status shows; assignee gets an email |  |

## 20. Assistant, support and invoices

| ID | Scenario | Steps | Expected result | Result |
|---|---|---|---|---|
| AST-01 | Not set up | Open Assistant on a server without a key | “Not set up” message |  |
| AST-02 | Opt-in | With a key: open as Developer, then as Administrator | Developer cannot switch it on; Administrator can |  |
| AST-03 | Ask | Ask about recent errors; use Explain on an incident | Answer refers to your own data |  |
| AST-04 | Support request | Create one; reply as super admin | Status Answered; email to the creator |  |
| AST-05 | Support when locked | End the plan, open Support | Still works |  |
| AST-06 | Invoice | Super admin raises an invoice and marks it Paid | Customer sees it and can print it; revenue updates |  |
| AST-07 | Delete organization with invoices | Try in Admin → Customers | Refused |  |
