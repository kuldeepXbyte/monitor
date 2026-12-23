import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import clsx from 'clsx'
import { CheckCircle2, Container, Download, KeyRound, Loader2, Monitor, Network, Terminal } from 'lucide-react'
import { useState, type ReactNode } from 'react'
import { Link } from 'react-router-dom'
import { Button, Card, CopyButton, ErrorState, Field, selectClass } from '../components/ui'
import { dockerScript, invalidEntries, isClusterName, kubernetesManifest, linuxScript, splitList, windowsInstallerFile, windowsScript, type InstallOptions } from '../lib/agentInstall'
import { api, errorMessage } from '../lib/api'
import type { InfraHost, KubernetesCluster } from '../lib/infraTypes'
import { ingestUrl } from '../lib/integration'
import type { CreatedApiKey } from '../lib/types'
import { canWrite, useAuth } from '../store/auth'
import { toast } from '../store/ui'
import { useApplications } from './ApplicationPages'

const PLATFORMS = [
  { key: 'windows', label: 'Windows', hint: 'Server or PC', icon: Monitor },
  { key: 'linux', label: 'Linux', hint: 'Ubuntu, Debian, RHEL…', icon: Terminal },
  { key: 'docker', label: 'Docker', hint: 'Linux Docker host', icon: Container },
  { key: 'kubernetes', label: 'Kubernetes', hint: 'Whole cluster', icon: Network },
] as const
type Platform = (typeof PLATFORMS)[number]['key']

function download(name: string, text: string) {
  const url = URL.createObjectURL(new Blob([text], { type: 'application/octet-stream' }))
  const a = document.createElement('a')
  a.href = url
  a.download = name
  a.click()
  URL.revokeObjectURL(url)
}

function Step({ n, title, children }: { n: number; title: string; children: ReactNode }) {
  return (
    <Card className="p-3 sm:p-4">
      <h2 className="mb-3 flex items-center gap-2 text-sm font-semibold">
        <span className="grid h-6 w-6 shrink-0 place-items-center rounded-full bg-accent text-xs text-accent-fg">{n}</span>
        {title}
      </h2>
      {children}
    </Card>
  )
}

function Code({ title, code }: { title: string; code: string }) {
  return (
    <div className="min-w-0">
      <div className="mb-1 flex items-center justify-between gap-2">
        <span className="text-xs font-medium text-muted">{title}</span>
        <CopyButton text={code} />
      </div>
      <pre className="max-h-64 overflow-auto rounded-md border border-line bg-bg p-3 font-mono text-xs leading-relaxed">{code}</pre>
    </div>
  )
}

/** Polls until something that was not reporting when the key was made starts reporting. */
function Waiting({ kubernetes, alreadyUp }: { kubernetes: boolean; alreadyUp: string[] }) {
  const q = useQuery({
    queryKey: ['setup-waiting', kubernetes],
    refetchInterval: 5000,
    queryFn: async () =>
      (await api.get<(InfraHost | KubernetesCluster)[]>(kubernetes ? '/infra/kubernetes/clusters' : '/infra/hosts')).data,
  })
  if (q.error) return <ErrorState message={errorMessage(q.error)} onRetry={() => void q.refetch()} />
  const found = q.data?.filter((x) => x.status === 'up' && !alreadyUp.includes(x.id)) ?? []
  if (!found.length)
    return (
      <div role="status" className="flex items-start gap-2 text-[13px]">
        <Loader2 className="mt-0.5 h-4 w-4 shrink-0 animate-spin text-accent" aria-hidden />
        <div>
          <p>Waiting for data… this page updates by itself.</p>
          <p className="mt-1 text-xs text-muted">
            Nothing after two minutes? Check that the machine can open <span className="break-all font-mono">{ingestUrl}</span>, and that your plan has room for another host.
          </p>
        </div>
      </div>
    )
  return (
    <div role="status" className="flex flex-wrap items-center gap-2 text-[13px]">
      <CheckCircle2 className="h-5 w-5 text-emerald-500" aria-hidden />
      <span className="font-medium">Connected: {found.map((x) => x.name).join(', ')}</span>
      <Link className="text-accent hover:underline" to={kubernetes ? `/infrastructure/kubernetes/${found[0].id}` : `/infrastructure/hosts/${found[0].id}`}>
        Open it
      </Link>
    </div>
  )
}

/** Guided agent install: pick a system, create the key, run one thing. */
export function InfraSetup() {
  const user = useAuth((s) => s.user)
  const apps = useApplications()
  const qc = useQueryClient()
  const [platform, setPlatform] = useState<Platform>('windows')
  const [appChoice, setAppChoice] = useState('')
  const [services, setServices] = useState('')
  const [checks, setChecks] = useState('')
  const [cluster, setCluster] = useState('production')
  const [created, setCreated] = useState<{ secret: string; upHosts: string[]; upClusters: string[] } | null>(null)

  const appId = appChoice || apps.data?.[0]?.id || ''
  const kubernetes = platform === 'kubernetes'

  const create = useMutation({
    mutationFn: async () => {
      // What already reports, so the last step can tell the new machine apart.
      const [hosts, clusters] = await Promise.all([api.get<InfraHost[]>('/infra/hosts'), api.get<KubernetesCluster[]>('/infra/kubernetes/clusters')])
      const key = await api.post<CreatedApiKey>(`/applications/${appId}/api-keys`, { name: `agent-${platform}-${new Date().toISOString().slice(0, 16)}` })
      const up = (list: (InfraHost | KubernetesCluster)[]) => list.filter((x) => x.status === 'up').map((x) => x.id)
      return { secret: key.data.secret, upHosts: up(hosts.data), upClusters: up(clusters.data) }
    },
    onSuccess: (r) => {
      setCreated(r)
      void qc.invalidateQueries({ queryKey: ['api-keys', appId] })
      void qc.invalidateQueries({ queryKey: ['applications'] })
    },
    onError: (e) => toast.error(errorMessage(e)),
  })

  const serviceList = splitList(services)
  const checkList = splitList(checks)
  const badServices = invalidEntries(serviceList, 'service')
  const badChecks = invalidEntries(checkList, 'check')
  const badCluster = kubernetes && !isClusterName(cluster)
  const ready = !badServices.length && !badChecks.length && !badCluster

  const options: InstallOptions | null = created && ready
    ? { site: window.location.origin, server: ingestUrl, apiKey: created.secret, services: serviceList, checks: checkList }
    : null
  const localOnly = /\/\/(localhost|127\.0\.0\.1)/.test(`${window.location.origin} ${ingestUrl}`)

  return (
    <div className="space-y-3">
      <Step n={1} title="What do you want to monitor?">
        <div className="grid grid-cols-2 gap-2 lg:grid-cols-4" role="radiogroup" aria-label="System to monitor">
          {PLATFORMS.map(({ key, label, hint, icon: Icon }) => (
            <button
              key={key}
              role="radio"
              aria-checked={platform === key}
              onClick={() => setPlatform(key)}
              className={clsx('flex items-center gap-2.5 rounded-lg border p-3 text-left', platform === key ? 'border-accent bg-accent/10' : 'border-line hover:bg-panel2')}
            >
              <Icon className="h-5 w-5 shrink-0 text-accent" aria-hidden />
              <span className="min-w-0">
                <span className="block text-[13px] font-medium">{label}</span>
                <span className="block truncate text-[11px] text-muted">{hint}</span>
              </span>
            </button>
          ))}
        </div>

        {kubernetes ? (
          <Field className="mt-3 max-w-sm" label="Cluster name" value={cluster} onChange={(e) => setCluster(e.target.value)} error={badCluster ? 'Use letters, numbers, dot, dash or underscore.' : undefined} />
        ) : (
          <details className="mt-3">
            <summary className="cursor-pointer text-xs text-accent">Also watch services or websites (optional)</summary>
            <div className="mt-2 grid gap-3 md:grid-cols-2">
              <Field
                label="Services, separated by commas"
                placeholder={platform === 'windows' ? 'W3SVC, MSSQLSERVER' : 'nginx, postgresql'}
                value={services}
                onChange={(e) => setServices(e.target.value)}
                error={badServices.length ? `Not a service name: ${badServices.join(', ')}` : undefined}
              />
              <Field
                label="Addresses to check (URL or host:port)"
                placeholder="https://example.com, db.local:5432"
                value={checks}
                onChange={(e) => setChecks(e.target.value)}
                error={badChecks.length ? `Not a URL or host:port: ${badChecks.join(', ')}` : undefined}
              />
            </div>
          </details>
        )}
      </Step>

      <Step n={2} title="Create the connection key">
        {!canWrite(user) ? (
          <p className="text-[13px] text-muted">Your role is read-only. Ask a Developer or Administrator of your organization to add the server.</p>
        ) : apps.error ? (
          <ErrorState message={errorMessage(apps.error)} onRetry={() => void apps.refetch()} />
        ) : apps.data && !apps.data.length ? (
          <p className="text-[13px]">
            First <Link to="/applications" className="text-accent hover:underline">register an application</Link>: servers are grouped under one.
          </p>
        ) : (
          <div className="flex flex-wrap items-end gap-2">
            <label className="grid w-full gap-1 text-xs text-muted sm:w-64">
              Group under application
              <select className={`${selectClass} w-full`} value={appId} onChange={(e) => { setAppChoice(e.target.value); setCreated(null) }}>
                {apps.data?.map((a) => (
                  <option key={a.id} value={a.id}>
                    {a.name} ({a.environment})
                  </option>
                ))}
              </select>
            </label>
            <Button variant="primary" loading={create.isPending} disabled={!appId} onClick={() => create.mutate()}>
              <KeyRound className="h-3.5 w-3.5" /> {created ? 'Create a new key' : 'Create key'}
            </Button>
            {created && (
              <span className="flex items-center gap-1 text-xs text-emerald-500">
                <CheckCircle2 className="h-4 w-4" aria-hidden /> Key created and filled in below
              </span>
            )}
          </div>
        )}
      </Step>

      <Step n={3} title="Install">
        {!options ? (
          <p className="text-[13px] text-muted">{created ? 'Correct the fields marked in step 1.' : 'Create the key first. Your installer appears here, ready to run.'}</p>
        ) : (
          <div className="space-y-3">
            {platform === 'windows' && (
              <>
                <p className="text-[13px]">Download the installer, copy it to the server and double-click it. Choose <b>Yes</b> when Windows asks for administrator rights.</p>
                <Button variant="primary" onClick={() => download('install-dsecure-agent.cmd', windowsInstallerFile(options))}>
                  <Download className="h-3.5 w-3.5" /> Download Windows installer
                </Button>
                <p className="text-xs text-muted">If Windows SmartScreen appears, choose “More info”, then “Run anyway”. Delete the file afterwards: it contains your key.</p>
                <details>
                  <summary className="cursor-pointer text-xs text-accent">Prefer to paste into PowerShell (run as administrator)?</summary>
                  <div className="mt-2">
                    <Code title="PowerShell" code={windowsScript(options)} />
                  </div>
                </details>
              </>
            )}
            {platform === 'linux' && (
              <>
                <p className="text-[13px]">Copy this, paste it into the server’s terminal and press Enter. It installs a service that starts with the machine.</p>
                <Code title="Terminal (needs sudo and systemd)" code={linuxScript(options)} />
              </>
            )}
            {platform === 'docker' && (
              <>
                <p className="text-[13px]">Paste into a terminal on the Docker host. It builds a small agent container and starts it; your containers appear automatically.</p>
                <Code title="Terminal" code={dockerScript(options)} />
                <p className="text-xs text-muted">Disk figures from a container describe the container, not the host. For host disks, use the Linux option instead (it sees containers too). On Windows with Docker Desktop, use the Windows option.</p>
              </>
            )}
            {platform === 'kubernetes' && (
              <>
                <p className="text-[13px]">
                  Download the file, then run <code className="rounded bg-panel2 px-1 font-mono text-xs">kubectl apply -f dsecure-agent.yaml</code>
                </p>
                <Button variant="primary" onClick={() => download('dsecure-agent.yaml', kubernetesManifest({ ...options, cluster }))}>
                  <Download className="h-3.5 w-3.5" /> Download Kubernetes file
                </Button>
                <p className="text-xs text-muted">One small read-only pod per cluster. The file contains your key. CPU and memory figures need metrics-server.</p>
              </>
            )}
            {localOnly && (
              <p className="rounded-md border border-amber-500/40 bg-amber-500/10 p-2.5 text-xs">
                This dSecure address is <b>localhost</b>, so only this computer can reach it. To add other machines, open dSecure by its network or public address.
              </p>
            )}
          </div>
        )}
      </Step>

      <Step n={4} title="See it connect">
        {created ? (
          <Waiting kubernetes={kubernetes} alreadyUp={kubernetes ? created.upClusters : created.upHosts} />
        ) : (
          <p className="text-[13px] text-muted">This step turns green when your server starts sending.</p>
        )}
      </Step>

      <p className="text-xs text-muted">
        Next: get notified about high CPU, full disks or silent servers under <Link to="/alerts" className="text-accent hover:underline">Alerts</Link>.
      </p>
    </div>
  )
}
