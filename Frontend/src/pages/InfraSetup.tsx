import { Link } from 'react-router-dom'
import { Badge, Card, CopyButton } from '../components/ui'

function Snippet({ title, code, note }: { title: string; code: string; note?: string }) {
  return (
    <div>
      <div className="mb-1 flex items-center justify-between">
        <div className="text-[13px] font-medium">{title}</div>
        <CopyButton text={code} />
      </div>
      <pre className="overflow-x-auto rounded-md border border-line bg-panel2 p-3 font-mono text-[12px] leading-relaxed"><code>{code}</code></pre>
      {note && <p className="mt-1 text-[12px] text-muted">{note}</p>}
    </div>
  )
}

/** How to install the NexGuard host agent. Never shows a real key: the user creates one under Applications. */
export function InfraSetup() {
  const server = window.location.origin

  const linux = `# download and unpack (no .NET SDK needed)
sudo mkdir -p /opt/nexguard-agent
curl -fsSL ${server}/downloads/nexguard-agent-linux-x64.tar.gz | sudo tar -xz -C /opt/nexguard-agent
sudo chmod +x /opt/nexguard-agent/NexGuard.Agent

# try it in the foreground
export Agent__ServerUrl=${server}
export Agent__ApiKey=<YOUR_API_KEY>
/opt/nexguard-agent/NexGuard.Agent`

  const systemd = `# /etc/systemd/system/nexguard-agent.service
[Unit]
Description=NexGuard host agent
After=network-online.target

[Service]
ExecStart=/opt/nexguard-agent/NexGuard.Agent
Environment=Agent__ServerUrl=${server}
Environment=Agent__ApiKey=<YOUR_API_KEY>
Environment=Agent__Services__0=nginx
Restart=always
User=nexguard

[Install]
WantedBy=multi-user.target

# then:  sudo systemctl daemon-reload && sudo systemctl enable --now nexguard-agent`

  const windowsConfig = `{
  "Agent": {
    "ServerUrl": "${server}",
    "ApiKey": "<YOUR_API_KEY>",
    "IntervalSeconds": 30,
    "Services": [ "W3SVC", "MSSQLSERVER" ],
    "Checks": [ { "Name": "db", "Target": "db.internal:5432" } ]
  }
}`
  const windows = `# download and unpack to C:\\NexGuard (no .NET SDK needed), in an elevated PowerShell
Invoke-WebRequest ${server}/downloads/nexguard-agent-win-x64.zip -OutFile nexguard-agent.zip
Expand-Archive nexguard-agent.zip -DestinationPath C:\\NexGuard

# put appsettings.json (below) next to NexGuard.Agent.exe, then:
sc.exe create NexGuardAgent binPath= "C:\\NexGuard\\NexGuard.Agent.exe" start= auto
sc.exe start NexGuardAgent`

  const options = `Agent__ServerUrl=${server}        # this site
Agent__ApiKey=<YOUR_API_KEY>                # an application's API key (required)
Agent__IntervalSeconds=30                   # seconds between reports
Agent__HostName=web-01                      # optional, default: the machine name
Agent__HostMetrics__Enabled=true            # false for the Kubernetes cluster collector pod

# services to watch (Windows service names / systemd units)
Agent__Services__0=nginx
Agent__Services__1=postgresql

# availability checks: tcp "host:port" or an http(s):// URL
Agent__Checks__0__Name=db
Agent__Checks__0__Target=db.internal:5432
Agent__Checks__1__Name=site
Agent__Checks__1__Target=https://example.com/health

Agent__Docker__Enabled=true                 # default: automatic (used when the Docker engine is reachable)

# Kubernetes (runs inside the cluster)
Agent__Kubernetes__Enabled=true
Agent__Kubernetes__ClusterName=prod`

  const k8s = `# 1. download the manifest
curl -fsSLO ${server}/downloads/kubernetes.yaml
# 2. edit it: set ServerUrl (${server}), the API key (Secret) and the cluster name
# 3. deploy the cluster collector
kubectl apply -f kubernetes.yaml
kubectl -n nexguard get pods`

  return (
    <div className="space-y-4">
      <Card className="space-y-2 p-4 text-[13px]">
        <h2 className="text-sm font-semibold">Install the NexGuard host agent</h2>
        <p className="text-muted">
          The agent is a small .NET program that reports CPU, memory, disks, network, processes, services, Docker containers and (in a cluster) Kubernetes state to NexGuard every
          30 seconds. It supports <Badge tone="green">Linux</Badge> and <Badge tone="green">Windows</Badge> servers; macOS is not supported.
        </p>
        <ol className="list-decimal space-y-1 pl-5">
          <li>Create an API key for an application under <Link to="/applications" className="text-accent hover:underline">Applications</Link> (the key identifies which application the servers belong to). It is shown once.</li>
          <li>Install the agent on each server (below) with that key. The host appears under <b>Hosts</b> within a minute.</li>
          <li>Create alerts for CPU, memory, disk and silent hosts under <Link to="/alerts" className="text-accent hover:underline">Alerts</Link> (“Host metric”, “Hosts not reporting”).</li>
        </ol>
        <p className="text-[12px] text-muted">Replace <code>&lt;YOUR_API_KEY&gt;</code> with your key. Keep it secret; anyone with it can send data for that application.</p>
      </Card>

      <Card className="space-y-4 p-4">
        <h3 className="text-[11px] font-medium uppercase tracking-wide text-muted">Linux</h3>
        <Snippet title="Download and run" code={linux} />
        <Snippet title="Run as a service (systemd)" code={systemd} />
      </Card>

      <Card className="space-y-4 p-4">
        <h3 className="text-[11px] font-medium uppercase tracking-wide text-muted">Windows</h3>
        <Snippet title="Download and install as a Windows service" code={windows} />
        <Snippet title="appsettings.json (next to NexGuard.Agent.exe)" code={windowsConfig} />
      </Card>

      <Card className="space-y-4 p-4">
        <h3 className="text-[11px] font-medium uppercase tracking-wide text-muted">Docker</h3>
        <p className="text-[13px] text-muted">
          Nothing extra to install: when the agent can read the Docker engine (<code>/var/run/docker.sock</code> on Linux, the <code>docker_engine</code> named pipe on Windows) it
          reports every container with CPU, memory, network and restarts. Run the agent as a user that may access the socket (for example in the <code>docker</code> group).
        </p>
      </Card>

      <Card className="space-y-4 p-4">
        <h3 className="text-[11px] font-medium uppercase tracking-wide text-muted">Kubernetes</h3>
        <Snippet title="Deploy the cluster collector" code={k8s} note="One collector pod per cluster reads nodes, pods and workloads through the Kubernetes API with a read-only service account. Run the agent as a DaemonSet as well if you want host metrics for each node." />
      </Card>

      <Card className="space-y-4 p-4">
        <h3 className="text-[11px] font-medium uppercase tracking-wide text-muted">All settings</h3>
        <Snippet title="Environment variables (or the Agent section of appsettings.json)" code={options} />
      </Card>
    </div>
  )
}
