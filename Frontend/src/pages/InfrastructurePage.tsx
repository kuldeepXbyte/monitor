import { useQuery } from '@tanstack/react-query'
import clsx from 'clsx'
import { Link, Navigate, NavLink, Route, Routes, useSearchParams } from 'react-router-dom'
import { Badge, Button, Card, EmptyState, ErrorState, PageHeader, Skeleton, selectClass, timeAgo } from '../components/ui'
import { api, errorMessage } from '../lib/api'
import { formatBytes, pct } from '../lib/infra'
import type { InfraContainer, InfraOverview, InfraServices, HostRef } from '../lib/infraTypes'
import { HostDetailPage, HostsTab } from './InfraHostPages'
import { KubernetesDetailPage, KubernetesTab } from './InfraKubernetes'
import { InfraSetup } from './InfraSetup'
import { Stat, UsageBar, td, th, useInfraApp } from './InfraShared'
import { useApplications } from './ApplicationPages'

const TABS = [
  { to: '/infrastructure', label: 'Dashboard', end: true },
  { to: '/infrastructure/hosts', label: 'Hosts', end: false },
  { to: '/infrastructure/containers', label: 'Containers', end: false },
  { to: '/infrastructure/services', label: 'Services & checks', end: false },
  { to: '/infrastructure/kubernetes', label: 'Kubernetes', end: false },
  { to: '/infrastructure/setup', label: 'Add a server', end: false },
]

/** Infrastructure monitoring: servers, containers, services and Kubernetes reported by the dSecure host agent. */
export default function InfrastructurePage() {
  const apps = useApplications()
  const [params, setParams] = useSearchParams()
  const { search } = useInfraApp()
  const app = params.get('app') ?? ''

  return (
    <div className="space-y-4">
      <PageHeader
        title="Infrastructure"
        subtitle="Servers, containers, services and Kubernetes clusters reported by the dSecure host agent."
        actions={
          <select
            aria-label="Application"
            className={selectClass}
            value={app}
            onChange={(e) => {
              const next = new URLSearchParams(params)
              if (e.target.value) next.set('app', e.target.value)
              else next.delete('app')
              setParams(next, { replace: true })
            }}
          >
            <option value="">All applications</option>
            {apps.data?.map((a) => <option key={a.id} value={a.id}>{a.name}</option>)}
          </select>
        }
      />
      <nav className="flex gap-1 overflow-x-auto whitespace-nowrap border-b border-line" aria-label="Infrastructure sections">
        {TABS.map((t) => (
          <NavLink
            key={t.to}
            to={{ pathname: t.to, search }}
            end={t.end}
            className={({ isActive }) => clsx('-mb-px border-b-2 px-3 py-2 text-[13px]', isActive ? 'border-accent text-fg' : 'border-transparent text-muted hover:text-fg')}
          >
            {t.label}
          </NavLink>
        ))}
      </nav>
      <Routes>
        <Route index element={<Dashboard />} />
        <Route path="hosts" element={<HostsTab />} />
        <Route path="hosts/:id" element={<HostDetailPage />} />
        <Route path="containers" element={<ContainersTab />} />
        <Route path="services" element={<ServicesTab />} />
        <Route path="kubernetes" element={<KubernetesTab />} />
        <Route path="kubernetes/:id" element={<KubernetesDetailPage />} />
        <Route path="setup" element={<InfraSetup />} />
        <Route path="*" element={<Navigate to="/infrastructure" replace />} />
      </Routes>
    </div>
  )
}

function Loading() {
  return <Card className="p-4"><Skeleton className="h-40 w-full" /></Card>
}

// ---------------------------------------------------------------------------------------------- dashboard

function TopList({ title, rows, search }: { title: string; rows: HostRef[]; search: string }) {
  return (
    <Card className="p-3">
      <div className="mb-2 text-[11px] uppercase tracking-wide text-muted">{title}</div>
      {rows.length === 0 ? <p className="text-[13px] text-muted">No reporting hosts.</p> : (
        <ul className="space-y-1.5">
          {rows.map((h) => (
            <li key={h.id} className="flex items-center gap-3 text-[13px]">
              <Link to={`/infrastructure/hosts/${h.id}${search}`} className="w-36 truncate text-accent hover:underline" title={h.name}>{h.name}</Link>
              <UsageBar percent={h.value} label={`${title} ${h.name}`} className="flex-1" />
            </li>
          ))}
        </ul>
      )}
    </Card>
  )
}

function Dashboard() {
  const { app, search } = useInfraApp()
  const q = useQuery({
    queryKey: ['infra-overview', app],
    queryFn: async () => (await api.get<InfraOverview>('/infra/overview', { params: { applicationId: app } })).data,
    refetchInterval: 15_000,
  })
  if (q.isLoading) return <Loading />
  if (q.error) return <Card><ErrorState message={errorMessage(q.error)} onRetry={() => void q.refetch()} /></Card>
  const o = q.data!
  if (o.hosts === 0 && o.clusters === 0)
    return (
      <Card>
        <EmptyState
          title="No infrastructure reporting yet"
          hint="Add a Windows or Linux server, a Docker host or a Kubernetes cluster. It shows up here within a minute."
          action={<Link to={`/infrastructure/setup${search}`}><Button variant="primary">Add your first server</Button></Link>}
        />
      </Card>
    )

  return (
    <div className="space-y-3">
      <div className="grid grid-cols-2 gap-3 md:grid-cols-4">
        <Stat label="Hosts up" value={`${o.hostsUp} / ${o.hosts}`} tone={o.hostsDown ? 'red' : 'green'} hint={o.hostsDown ? `${o.hostsDown} not reporting` : 'all reporting'} />
        <Stat label="Avg CPU" value={pct(o.avgCpu)} hint="hosts that are up" />
        <Stat label="Avg memory" value={pct(o.avgMemory)} hint="hosts that are up" />
        <Stat label="Disks ≥ 85 % full" value={o.disksNearlyFull} tone={o.disksNearlyFull ? 'amber' : undefined} />
        <Stat label="Containers" value={`${o.containersRunning} / ${o.containersTotal}`} hint="running / total" />
        <Stat label="Stopped services" value={o.servicesStopped} tone={o.servicesStopped ? 'red' : undefined} />
        <Stat label="Failing checks" value={o.checksFailing} tone={o.checksFailing ? 'red' : undefined} />
        <Stat
          label="Kubernetes"
          value={o.clusters}
          tone={o.clustersStale || o.nodesNotReady || o.podsUnhealthy ? 'amber' : undefined}
          hint={o.clusters ? `${o.nodesNotReady} nodes not ready · ${o.podsUnhealthy} pods unhealthy${o.clustersStale ? ` · ${o.clustersStale} stale` : ''}` : 'no clusters'}
        />
      </div>

      {o.downHosts.length > 0 && (
        <Card className="border-red-500/40 p-3">
          <div className="mb-2 text-[11px] uppercase tracking-wide text-red-500">Not reporting</div>
          <ul className="space-y-1 text-[13px]">
            {o.downHosts.map((h) => (
              <li key={h.id} className="flex justify-between gap-3">
                <Link to={`/infrastructure/hosts/${h.id}${search}`} className="text-accent hover:underline">{h.name}</Link>
                <span className="text-muted">last seen {h.detail ? timeAgo(h.detail) : '—'}</span>
              </li>
            ))}
          </ul>
        </Card>
      )}

      <div className="grid gap-3 md:grid-cols-2">
        <TopList title="Highest CPU" rows={o.topCpu} search={search} />
        <TopList title="Highest memory" rows={o.topMemory} search={search} />
      </div>

      <div className="grid gap-3 md:grid-cols-3">
        <Card className="overflow-x-auto p-0 md:col-span-2">
          <div className="px-3 pt-3 text-[11px] uppercase tracking-wide text-muted">Fullest disks</div>
          {o.fullestDisks.length === 0 ? <p className="p-3 text-[13px] text-muted">No disk data yet.</p> : (
            <table className="w-full">
              <thead><tr><th className={th}>Host</th><th className={th}>Mount</th><th className={th}>Used</th><th className={th}>Free</th></tr></thead>
              <tbody>
                {o.fullestDisks.map((d) => (
                  <tr key={`${d.hostId}${d.mount}`} className="border-t border-line">
                    <td className={td}><Link to={`/infrastructure/hosts/${d.hostId}${search}`} className="text-accent hover:underline">{d.hostName}</Link></td>
                    <td className={clsx(td, 'font-mono text-[12px]')}>{d.mount}</td>
                    <td className={clsx(td, 'w-48')}><UsageBar percent={d.usedPercent} label={`Disk ${d.mount}`} /></td>
                    <td className={td}>{formatBytes(d.freeBytes)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </Card>
        <Card className="p-3">
          <div className="mb-2 text-[11px] uppercase tracking-wide text-muted">Platforms</div>
          <ul className="space-y-1 text-[13px]">
            {o.platforms.map((p) => <li key={p.platform} className="flex justify-between"><span>{p.platform}</span><Badge>{p.count}</Badge></li>)}
          </ul>
        </Card>
      </div>
    </div>
  )
}

// ---------------------------------------------------------------------------------------------- containers

const STATE_TONE: Record<string, 'green' | 'amber' | 'red' | 'neutral'> = { running: 'green', paused: 'amber', restarting: 'amber', exited: 'neutral', dead: 'red', created: 'neutral' }

function ContainersTab() {
  const { app, search } = useInfraApp()
  const [params, setParams] = useSearchParams()
  const state = params.get('state') ?? ''
  const text = params.get('q') ?? ''
  const set = (k: string, v: string) => {
    const next = new URLSearchParams(params)
    if (v) next.set(k, v)
    else next.delete(k)
    setParams(next, { replace: true })
  }
  const q = useQuery({
    queryKey: ['infra-containers', app, state, text],
    queryFn: async () => (await api.get<InfraContainer[]>('/infra/containers', { params: { applicationId: app, state: state || undefined, search: text || undefined } })).data,
    refetchInterval: 15_000,
  })
  return (
    <div className="space-y-3">
      <div className="flex flex-wrap gap-2">
        <input value={text} onChange={(e) => set('q', e.target.value)} placeholder="Search name, image or host" aria-label="Search containers" className="h-8 w-64 rounded-md border border-line bg-panel px-2 text-[13px]" />
        <select value={state} onChange={(e) => set('state', e.target.value)} aria-label="State" className={selectClass}>
          <option value="">All states</option>
          {['running', 'exited', 'paused', 'restarting', 'created', 'dead'].map((s) => <option key={s}>{s}</option>)}
        </select>
      </div>
      {q.isLoading ? <Loading /> : q.error ? <Card><ErrorState message={errorMessage(q.error)} onRetry={() => void q.refetch()} /></Card> : !q.data?.length ? (
        <Card><EmptyState title="No containers" hint="Containers appear when a host agent can reach the Docker engine (/var/run/docker.sock on Linux, the docker_engine pipe on Windows)." /></Card>
      ) : (
        <Card className="overflow-x-auto p-0">
          <table className="w-full">
            <thead><tr><th className={th}>Container</th><th className={th}>Host</th><th className={th}>State</th><th className={th}>CPU</th><th className={th}>Memory</th><th className={th}>Network</th><th className={th}>Restarts</th></tr></thead>
            <tbody>
              {q.data.map(({ hostId, hostName, container: c }) => {
                const memPct = c.memoryLimitBytes > 0 ? (100 * c.memoryBytes) / c.memoryLimitBytes : null
                return (
                  <tr key={`${hostId}${c.id}`} className="border-t border-line">
                    <td className={td}><div className="font-medium">{c.name}</div><div className="max-w-xs truncate text-[11px] text-muted" title={c.image}>{c.image}</div></td>
                    <td className={td}><Link to={`/infrastructure/hosts/${hostId}${search}`} className="text-accent hover:underline">{hostName}</Link></td>
                    <td className={td}><Badge tone={STATE_TONE[c.state] ?? 'neutral'}>{c.state}</Badge><div className="text-[11px] text-muted">{c.status}</div></td>
                    <td className={clsx(td, 'w-40')}>{c.state === 'running' ? <UsageBar percent={Math.min(c.cpuPercent, 100)} label={`CPU ${c.name}`} /> : '—'}</td>
                    <td className={clsx(td, 'w-52')}>
                      {c.state !== 'running' ? '—' : memPct != null ? <><UsageBar percent={memPct} label={`Memory ${c.name}`} /><div className="text-[11px] text-muted">{formatBytes(c.memoryBytes)} of {formatBytes(c.memoryLimitBytes)}</div></> : formatBytes(c.memoryBytes)}
                    </td>
                    <td className={clsx(td, 'whitespace-nowrap text-[12px]')}>↓ {formatBytes(c.netRxBytesPerSec)}/s · ↑ {formatBytes(c.netTxBytesPerSec)}/s</td>
                    <td className={clsx(td, c.restartCount > 3 && 'text-amber-500')}>{c.restartCount}</td>
                  </tr>
                )
              })}
            </tbody>
          </table>
        </Card>
      )}
    </div>
  )
}

// ---------------------------------------------------------------------------------------------- services & checks

function ServicesTab() {
  const { app, search } = useInfraApp()
  const q = useQuery({
    queryKey: ['infra-services', app],
    queryFn: async () => (await api.get<InfraServices>('/infra/services', { params: { applicationId: app } })).data,
    refetchInterval: 15_000,
  })
  if (q.isLoading) return <Loading />
  if (q.error) return <Card><ErrorState message={errorMessage(q.error)} onRetry={() => void q.refetch()} /></Card>
  const { services, checks } = q.data!
  if (!services.length && !checks.length)
    return (
      <Card>
        <EmptyState title="No services or checks configured" hint="Tell the agent which services to watch (Agent__Services__0=nginx) and which endpoints to probe (Agent__Checks__0__Target=db.internal:5432)."
          action={<Link to={`/infrastructure/setup${search}`}><Button>See setup</Button></Link>} />
      </Card>
    )
  const tone = { Running: 'green', Stopped: 'red', Unknown: 'amber' } as const
  return (
    <div className="space-y-3">
      <Card className="overflow-x-auto p-0">
        <div className="px-3 pt-3 text-[11px] uppercase tracking-wide text-muted">Services ({services.length})</div>
        {!services.length ? <p className="p-3 text-[13px] text-muted">No services are being watched.</p> : (
          <table className="w-full">
            <thead><tr><th className={th}>Service</th><th className={th}>Host</th><th className={th}>Status</th><th className={th}>Detail</th></tr></thead>
            <tbody>
              {services.map((s) => (
                <tr key={`${s.hostId}${s.name}`} className="border-t border-line">
                  <td className={clsx(td, 'font-medium')}>{s.name}</td>
                  <td className={td}><Link to={`/infrastructure/hosts/${s.hostId}${search}`} className="text-accent hover:underline">{s.hostName}</Link></td>
                  <td className={td}><Badge tone={tone[s.status]}>{s.status}</Badge></td>
                  <td className={clsx(td, 'text-muted')}>{s.detail}</td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </Card>
      <Card className="overflow-x-auto p-0">
        <div className="px-3 pt-3 text-[11px] uppercase tracking-wide text-muted">Availability checks ({checks.length})</div>
        {!checks.length ? <p className="p-3 text-[13px] text-muted">No checks are configured.</p> : (
          <table className="w-full">
            <thead><tr><th className={th}>Check</th><th className={th}>From host</th><th className={th}>Target</th><th className={th}>Result</th><th className={th}>Latency</th></tr></thead>
            <tbody>
              {checks.map(({ hostId, hostName, check: c }) => (
                <tr key={`${hostId}${c.name}`} className="border-t border-line">
                  <td className={clsx(td, 'font-medium')}>{c.name} <Badge>{c.kind}</Badge></td>
                  <td className={td}><Link to={`/infrastructure/hosts/${hostId}${search}`} className="text-accent hover:underline">{hostName}</Link></td>
                  <td className={clsx(td, 'font-mono text-[12px]')}>{c.target}</td>
                  <td className={td}>{c.up ? <Badge tone="green">up</Badge> : <><Badge tone="red">down</Badge><div className="text-[11px] text-red-500">{c.error}</div></>}</td>
                  <td className={td}>{c.latencyMs == null ? '—' : `${c.latencyMs.toFixed(0)} ms`}</td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </Card>
    </div>
  )
}
