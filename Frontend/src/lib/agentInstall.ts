/**
 * Builds the ready-to-run installers for the host agent, with the server address and API key already filled in.
 * Every value placed in a script is checked against an allow-list first (`invalidEntries`, `isClusterName`), so typed text
 * can never become a command.
 */

/** Seconds between host reports: low enough to watch live. */
const REPORT_SECONDS = 10

export interface InstallOptions {
  /** This web app: serves the agent downloads at /downloads/. */
  site: string
  /** The backend the agent reports to. */
  server: string
  apiKey: string
  /** Windows service names / systemd units to watch. */
  services: string[]
  /** `host:port` or http(s) URLs to probe. */
  checks: string[]
}

const SERVICE = /^[A-Za-z0-9_.@-]{1,128}$/
const CHECK = /^(https?:\/\/[A-Za-z0-9._~:/?&=%+#@-]{1,300}|[A-Za-z0-9.-]{1,255}:\d{1,5})$/

/** Splits a comma or new-line separated list. */
export const splitList = (text: string) => text.split(/[,\n]/).map((s) => s.trim()).filter(Boolean)
export const invalidEntries = (items: string[], kind: 'service' | 'check') => items.filter((i) => !(kind === 'service' ? SERVICE : CHECK).test(i))
export const isClusterName = (name: string) => /^[A-Za-z0-9_.-]{1,100}$/.test(name)

/** The agent's settings as environment variables. */
function env(o: InstallOptions): [string, string][] {
  return [
    ['Agent__ServerUrl', o.server],
    ['Agent__ApiKey', o.apiKey],
    ['Agent__IntervalSeconds', String(REPORT_SECONDS)],
    ...o.services.map((s, i): [string, string] => [`Agent__Services__${i}`, s]),
    ...o.checks.flatMap((c, i): [string, string][] => [
      [`Agent__Checks__${i}__Name`, c],
      [`Agent__Checks__${i}__Target`, c],
    ]),
  ]
}

const psList = (items: string[]) => `@(${items.map((i) => `'${i}'`).join(', ')})`

export function windowsScript(o: InstallOptions): string {
  return `$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$dir = Join-Path $env:ProgramFiles 'dSecureAgent'
$zip = Join-Path $env:TEMP 'dsecure-agent.zip'
Write-Host 'Downloading the dSecure agent...'
Invoke-WebRequest '${o.site}/downloads/dsecure-agent-win-x64.zip' -OutFile $zip -UseBasicParsing
if (Get-Service dSecureAgent -ErrorAction SilentlyContinue) {
  Stop-Service dSecureAgent -Force
  sc.exe delete dSecureAgent | Out-Null
  Start-Sleep -Seconds 3
}
New-Item -ItemType Directory -Force $dir | Out-Null
Expand-Archive $zip -DestinationPath $dir -Force
Remove-Item $zip
$settings = @{ Agent = @{
  ServerUrl = '${o.server}'
  ApiKey = '${o.apiKey}'
  IntervalSeconds = ${REPORT_SECONDS}
  Services = ${psList(o.services)}
  Checks = @(${psList(o.checks)} | ForEach-Object { @{ Name = $_; Target = $_ } })
} }
$file = Join-Path $dir 'appsettings.json'
$settings | ConvertTo-Json -Depth 5 | Set-Content $file -Encoding UTF8
# The file holds the API key: administrators and the service only.
icacls $file /inheritance:r /grant:r '*S-1-5-18:F' '*S-1-5-32-544:F' | Out-Null
New-Service -Name dSecureAgent -DisplayName 'dSecure Agent' -BinaryPathName ('"' + (Join-Path $dir 'dSecure.Agent.exe') + '"') -StartupType Automatic | Out-Null
sc.exe failure dSecureAgent reset= 86400 actions= restart/5000/restart/30000/restart/60000 | Out-Null
Start-Service dSecureAgent
Write-Host 'Done. This server appears in dSecure within a minute.' -ForegroundColor Green`
}

/**
 * A double-clickable file: asks for administrator rights, copies the PowerShell below its batch header to a temporary
 * .ps1, runs it and deletes it. (Piping the file into `iex` instead is refused by Windows security software.)
 */
export function windowsInstallerFile(o: InstallOptions): string {
  const header = [
    '@echo off',
    'net session >nul 2>&1 || (powershell -NoProfile -Command "Start-Process -Verb RunAs -FilePath \'%~f0\'" & exit /b)',
    'set "PS1=%TEMP%\\dsecure-install.ps1"',
    'more +HEADER_LINES "%~f0" > "%PS1%"',
    'powershell -NoProfile -ExecutionPolicy Bypass -File "%PS1%"',
    'del "%PS1%"',
    'pause',
    'exit /b',
  ]
  return [...header, ...windowsScript(o).split('\n')].join('\r\n').replace('HEADER_LINES', String(header.length))
}

export function linuxScript(o: InstallOptions): string {
  return `sudo bash <<'DSECURE'
set -euo pipefail
command -v curl >/dev/null || { echo "curl is required"; exit 1; }
id dsecure >/dev/null 2>&1 || useradd --system --no-create-home --shell /usr/sbin/nologin dsecure
# Lets the agent read Docker containers, when Docker is installed.
getent group docker >/dev/null && usermod -aG docker dsecure
mkdir -p /opt/dsecure-agent
curl -fsSL '${o.site}/downloads/dsecure-agent-linux-x64.tar.gz' | tar -xz -C /opt/dsecure-agent
chmod +x /opt/dsecure-agent/dSecure.Agent
( umask 077; cat > /etc/dsecure-agent.env <<'ENV'
${env(o).map(([k, v]) => `${k}=${v}`).join('\n')}
ENV
)
cat > /etc/systemd/system/dsecure-agent.service <<'UNIT'
[Unit]
Description=dSecure host agent
After=network-online.target

[Service]
ExecStart=/opt/dsecure-agent/dSecure.Agent
EnvironmentFile=/etc/dsecure-agent.env
User=dsecure
Restart=always

[Install]
WantedBy=multi-user.target
UNIT
systemctl daemon-reload
systemctl enable dsecure-agent
systemctl restart dsecure-agent
echo "Done. This server appears in dSecure within a minute."
DSECURE`
}

/** Runs the agent as a container on a Linux Docker host. The image is built on the spot from the published download. */
export function dockerScript(o: InstallOptions): string {
  return `docker build --no-cache -t dsecure-agent - <<'DOCKERFILE'
FROM mcr.microsoft.com/dotnet/runtime-deps:10.0
ADD ${o.site}/downloads/dsecure-agent-linux-x64.tar.gz /tmp/agent.tar.gz
RUN mkdir /app && tar -xzf /tmp/agent.tar.gz -C /app && chmod +x /app/dSecure.Agent && rm /tmp/agent.tar.gz
WORKDIR /app
ENTRYPOINT ["/app/dSecure.Agent"]
DOCKERFILE
docker rm -f dsecure-agent 2>/dev/null
docker run -d --name dsecure-agent --restart unless-stopped --network host \\
  -v /var/run/docker.sock:/var/run/docker.sock -v /proc:/host/proc:ro \\
  -e Agent__ProcPath=/host/proc -e Agent__HostName="$(hostname)" \\
${env(o).map(([k, v]) => `  -e '${k}=${v}'`).join(' \\\n')} \\
  dsecure-agent`
}

/** One file for `kubectl apply`: the download is fetched by an init container, so no private image is needed. */
export function kubernetesManifest(o: InstallOptions & { cluster: string }): string {
  return `apiVersion: v1
kind: Namespace
metadata: { name: dsecure }
---
apiVersion: v1
kind: Secret
metadata: { name: dsecure-agent, namespace: dsecure }
type: Opaque
stringData:
  api-key: "${o.apiKey}"
---
apiVersion: v1
kind: ServiceAccount
metadata: { name: dsecure-agent, namespace: dsecure }
---
apiVersion: rbac.authorization.k8s.io/v1
kind: ClusterRole
metadata: { name: dsecure-agent }
rules:
  - { apiGroups: [""], resources: ["nodes", "pods"], verbs: ["get", "list"] }
  - { apiGroups: ["apps"], resources: ["deployments", "statefulsets", "daemonsets"], verbs: ["get", "list"] }
  - { apiGroups: ["metrics.k8s.io"], resources: ["nodes", "pods"], verbs: ["get", "list"] }
---
apiVersion: rbac.authorization.k8s.io/v1
kind: ClusterRoleBinding
metadata: { name: dsecure-agent }
roleRef: { apiGroup: rbac.authorization.k8s.io, kind: ClusterRole, name: dsecure-agent }
subjects:
  - { kind: ServiceAccount, name: dsecure-agent, namespace: dsecure }
---
apiVersion: apps/v1
kind: Deployment
metadata: { name: dsecure-agent, namespace: dsecure }
spec:
  replicas: 1
  selector:
    matchLabels: { app: dsecure-agent }
  template:
    metadata:
      labels: { app: dsecure-agent }
    spec:
      serviceAccountName: dsecure-agent
      securityContext: { runAsNonRoot: true, runAsUser: 1654 }
      volumes:
        - { name: agent, emptyDir: {} }
      initContainers:
        - name: download
          image: curlimages/curl:8.11.1
          command: ["sh", "-c", "curl -fsSL '${o.site}/downloads/dsecure-agent-linux-x64.tar.gz' | tar -xz -C /agent && chmod +x /agent/dSecure.Agent"]
          volumeMounts: [{ name: agent, mountPath: /agent }]
      containers:
        - name: agent
          image: mcr.microsoft.com/dotnet/runtime-deps:10.0
          command: ["/agent/dSecure.Agent"]
          workingDir: /agent
          volumeMounts: [{ name: agent, mountPath: /agent }]
          env:
            - { name: Agent__ServerUrl, value: "${o.server}" }
            - { name: Agent__ApiKey, valueFrom: { secretKeyRef: { name: dsecure-agent, key: api-key } } }
            - { name: Agent__Kubernetes__Enabled, value: "true" }
            - { name: Agent__Kubernetes__IntervalSeconds, value: "15" }
            - { name: Agent__Kubernetes__ClusterName, value: "${o.cluster}" }
            - { name: Agent__HostMetrics__Enabled, value: "false" }
            - { name: Agent__Docker__Enabled, value: "false" }
            - { name: DOTNET_EnableDiagnostics, value: "0" }
          resources:
            requests: { cpu: 50m, memory: 96Mi }
            limits: { memory: 256Mi }
          securityContext: { allowPrivilegeEscalation: false, readOnlyRootFilesystem: true, capabilities: { drop: ["ALL"] } }
`
}
