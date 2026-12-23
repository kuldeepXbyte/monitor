import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import clsx from 'clsx'
import { Trash2 } from 'lucide-react'
import { useMemo, useState, type ReactNode } from 'react'
import { CartesianGrid, Line, LineChart, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom'
import { Badge, Button, Card, EmptyState, ErrorState, Skeleton, selectClass, timeAgo } from '../components/ui'
import { api, errorMessage } from '../lib/api'
import { LIVE, LIVE_HEAVY } from '../lib/live'
import { formatBytes, formatRate, formatUptime, pct } from '../lib/infra'
import type { InfraHost, InfraHostDetail, InfraSeries } from '../lib/infraTypes'
import { canWrite, useAuth } from '../store/auth'
import { toast } from '../store/ui'
import { CHART_TOOLTIP, StatusBadge, UsageBar, td, th, useInfraApp } from './InfraShared'

function Loading() {
  return <Card className="p-4"><Skeleton className="h-40 w-full" /></Card>
}

// ---------------------------------------------------------------------------------------------- list

type SortKey = 'name' | 'status' | 'cpu' | 'memory' | 'disk' | 'lastseen'

export function HostsTab() {
  const { app, search } = useInfraApp()
  const [params, setParams] = useSearchParams()
  const status = params.get('status') ?? ''
  const platform = params.get('platform') ?? ''
  const text = params.get('q') ?? ''
  const sort = (params.get('sort') ?? 'status') as SortKey
  const set = (k: string, v: string) => {
    const next = new URLSearchParams(params)
    if (v) next.set(k, v)
    else next.delete(k)
    setParams(next, { replace: true })
  }

  const q = useQuery({
    queryKey: ['infra-hosts', app, status, platform, text, sort],
    queryFn: async () => (await api.get<InfraHost[]>('/infra/hosts', { params: { applicationId: app, status: status || undefined, platform: platform || undefined, search: text || undefined, sort } })).data,
    meta: LIVE,
  })

  return (
    <div className="space-y-3">
      <div className="flex flex-wrap items-center gap-2">
        <input value={text} onChange={(e) => set('q', e.target.value)} placeholder="Search name or IP" aria-label="Search hosts" className="h-8 w-56 rounded-md border border-line bg-panel px-2 text-[13px]" />
        <select value={status} onChange={(e) => set('status', e.target.value)} aria-label="Status" className={selectClass}>
          <option value="">Any status</option><option value="up">Up</option><option value="down">Down</option>
        </select>
        <select value={platform} onChange={(e) => set('platform', e.target.value)} aria-label="Platform" className={selectClass}>
          <option value="">Any platform</option><option>Linux</option><option>Windows</option><option>Other</option>
        </select>
        <select value={sort} onChange={(e) => set('sort', e.target.value)} aria-label="Sort by" className={selectClass}>
          <option value="status">Sort: down first</option><option value="name">Sort: name</option><option value="cpu">Sort: CPU</option>
          <option value="memory">Sort: memory</option><option value="disk">Sort: disk</option><option value="lastseen">Sort: last seen</option>
        </select>
      </div>
      {q.isLoading ? <Loading /> : q.error ? <Card><ErrorState message={errorMessage(q.error)} onRetry={() => void q.refetch()} /></Card> : !q.data?.length ? (
        <Card>
          <EmptyState title="No hosts match" hint="Install the host agent to see servers here, or clear the filters."
            action={<Link to={`/infrastructure/setup${search}`}><Button>How to install the agent</Button></Link>} />
        </Card>
      ) : (
        <Card className="overflow-x-auto p-0">
          <table className="w-full">
            <thead>
              <tr>
                <th className={th}>Status</th><th className={th}>Host</th><th className={th}>CPU</th><th className={th}>Memory</th><th className={th}>Disk</th>
                <th className={th}>Network</th><th className={th}>Uptime</th><th className={th}>Last seen</th><th className={th}>Containers</th><th className={th}>Issues</th>
              </tr>
            </thead>
            <tbody>
              {q.data.map((h) => {
                const down = h.status === 'down'
                return (
                  <tr key={h.id} className={clsx('border-t border-line hover:bg-panel2', down && 'opacity-70')}>
                    <td className={td}><StatusBadge status={h.status} /></td>
                    <td className={td}>
                      <Link to={`/infrastructure/hosts/${h.id}${search}`} className="font-medium text-accent hover:underline">{h.name}</Link>
                      <div className="text-[11px] text-muted">{h.platform}{h.osDescription ? ` · ${h.osDescription}` : ''}{h.applicationName ? ` · ${h.applicationName}` : ''}</div>
                    </td>
                    <td className={clsx(td, 'w-36')}>{down ? '—' : <UsageBar percent={h.cpuPercent} label={`CPU ${h.name}`} />}</td>
                    <td className={clsx(td, 'w-36')}>{down ? '—' : <UsageBar percent={h.memoryPercent} label={`Memory ${h.name}`} />}</td>
                    <td className={clsx(td, 'w-36')}><UsageBar percent={h.diskMaxPercent} label={`Disk ${h.name}`} /></td>
                    <td className={clsx(td, 'whitespace-nowrap text-[12px]')}>{down ? '—' : `↓ ${formatRate(h.netRxBytesPerSec)} · ↑ ${formatRate(h.netTxBytesPerSec)}`}</td>
                    <td className={td}>{down ? '—' : formatUptime(h.uptimeSeconds)}</td>
                    <td className={clsx(td, 'whitespace-nowrap')}>{timeAgo(h.lastSeenAt)}</td>
                    <td className={td}>{h.containersTotal == null ? '—' : `${h.containersRunning}/${h.containersTotal}`}</td>
                    <td className={td}>
                      <div className="flex flex-wrap gap-1">
                        {h.servicesStopped > 0 && <Badge tone="red">{h.servicesStopped} stopped</Badge>}
                        {h.checksFailing > 0 && <Badge tone="red">{h.checksFailing} check{h.checksFailing > 1 ? 's' : ''} failing</Badge>}
                        {h.servicesStopped === 0 && h.checksFailing === 0 && <span className="text-muted">—</span>}
                      </div>
                    </td>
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

// ---------------------------------------------------------------------------------------------- detail

const RANGES = [
  { key: '1h', label: '1 hour', ms: 3_600_000 },
  { key: '6h', label: '6 hours', ms: 6 * 3_600_000 },
  { key: '24h', label: '24 hours', ms: 24 * 3_600_000 },
  { key: '7d', label: '7 days', ms: 7 * 24 * 3_600_000 },
]

function ChartCard({ title, children, empty }: { title: string; children: ReactNode; empty?: boolean }) {
  return (
    <Card className="p-3">
      <div className="mb-1 text-[11px] uppercase tracking-wide text-muted">{title}</div>
      <div className="h-44" role="img" aria-label={`${title} over time`}>
        {empty ? <div className="grid h-full place-items-center text-[13px] text-muted">No data in this range</div> : (
          <ResponsiveContainer width="100%" height="100%">{children as React.ReactElement}</ResponsiveContainer>
        )}
      </div>
    </Card>
  )
}

interface LineSpec { key: string; name: string; color: string }

function TimeChart({ title, data, lines, format, percent }: {
  title: string; data: Record<string, number | null>[]; lines: LineSpec[]; format?: (v: number) => string; percent?: boolean
}) {
  const fmt = format ?? ((v: number) => v.toFixed(1))
  return (
    <ChartCard title={title} empty={data.length === 0}>
      <LineChart data={data} margin={{ top: 4, right: 8, bottom: 0, left: 0 }}>
        <CartesianGrid stroke="var(--line)" vertical={false} />
        <XAxis dataKey="t" type="number" scale="time" domain={['dataMin', 'dataMax']} stroke="var(--muted)" fontSize={10} tickLine={false}
          tickFormatter={(t: number) => new Date(t).toLocaleString([], { hour: '2-digit', minute: '2-digit', ...(data.length && (data[data.length - 1].t as number) - (data[0].t as number) > 2 * 86_400_000 ? { month: 'short', day: 'numeric' } : {}) })} />
        <YAxis stroke="var(--muted)" fontSize={10} tickLine={false} width={48} domain={percent ? [0, 100] : [0, 'auto']} tickFormatter={fmt} />
        <Tooltip contentStyle={CHART_TOOLTIP} labelFormatter={(t) => new Date(Number(t)).toLocaleString()} formatter={(v) => fmt(Number(v))} />
        {lines.map((l) => <Line key={l.key} type="monotone" dataKey={l.key} name={l.name} stroke={l.color} strokeWidth={2} dot={false} connectNulls isAnimationActive={false} />)}
      </LineChart>
    </ChartCard>
  )
}

export function HostDetailPage() {
  const { id } = useParams()
  const { search } = useInfraApp()
  const navigate = useNavigate()
  const qc = useQueryClient()
  const user = useAuth((s) => s.user)
  const [range, setRange] = useState('1h')

  const detail = useQuery({
    queryKey: ['infra-host', id],
    queryFn: async () => (await api.get<InfraHostDetail>(`/infra/hosts/${id}`)).data,
    meta: LIVE,
  })
  const series = useQuery({
    queryKey: ['infra-series', id, range],
    queryFn: async () => {
      const ms = RANGES.find((r) => r.key === range)!.ms
      const to = new Date()
      return (await api.get<InfraSeries>(`/infra/hosts/${id}/series`, { params: { from: new Date(to.getTime() - ms).toISOString(), to: to.toISOString() } })).data
    },
    meta: LIVE_HEAVY,
  })
  const remove = useMutation({
    mutationFn: async () => api.delete(`/infra/hosts/${id}`),
    onSuccess: () => { toast.success('Host removed'); void qc.invalidateQueries({ queryKey: ['infra-hosts'] }); navigate(`/infrastructure/hosts${search}`) },
    onError: (e) => toast.error(errorMessage(e)),
  })

  const rows = useMemo(
    () => (series.data?.points ?? []).map((p) => ({ t: new Date(p.time).getTime(), cpu: p.cpu, memory: p.memory, swap: p.swap, disk: p.disk, rx: p.netRx, tx: p.netTx, load: p.load1 })),
    [series.data],
  )

  if (detail.isLoading) return <Loading />
  if (detail.error) return <Card><ErrorState message={errorMessage(detail.error)} onRetry={() => void detail.refetch()} /></Card>
  const { host: h, snapshot: s } = detail.data!
  const down = h.status === 'down'

  return (
    <div className="space-y-3">
      <div className="flex flex-wrap items-start justify-between gap-3">
        <div>
          <Link to={`/infrastructure/hosts${search}`} className="text-[12px] text-muted hover:text-fg">← All hosts</Link>
          <div className="flex items-center gap-2"><h2 className="text-base font-semibold">{h.name}</h2><StatusBadge status={h.status} /></div>
          <div className="text-[12px] text-muted">
            {[h.osDescription ?? h.platform, h.architecture, `${h.cpuCores} cores`, `${formatBytes(h.memoryTotalBytes)} RAM`, h.ipAddress, h.applicationName && `app ${h.applicationName}`].filter(Boolean).join(' · ')}
          </div>
          <div className="text-[12px] text-muted">
            Uptime {down ? '—' : formatUptime(h.uptimeSeconds)} · last seen {timeAgo(h.lastSeenAt)} · reports every {h.intervalSeconds}s · agent {h.agentVersion ?? 'unknown'} · {h.processCount} processes
          </div>
        </div>
        <div className="flex items-center gap-2">
          <select value={range} onChange={(e) => setRange(e.target.value)} aria-label="Time range" className={selectClass}>
            {RANGES.map((r) => <option key={r.key} value={r.key}>Last {r.label}</option>)}
          </select>
          {canWrite(user) && (
            <Button variant="danger" aria-label={`Remove ${h.name}`} loading={remove.isPending}
              onClick={() => { if (confirm(`Remove ${h.name} and its history? A running agent will register it again.`)) remove.mutate() }}>
              <Trash2 className="h-3.5 w-3.5" /> Remove
            </Button>
          )}
        </div>
      </div>

      {down && (
        <div role="alert" className="rounded-md border border-red-500/40 bg-red-500/10 p-3 text-[13px] text-red-600 dark:text-red-400">
          This host has not reported since {new Date(h.lastSeenAt).toLocaleString()}. The values below are the last ones received.
        </div>
      )}

      <div className="grid grid-cols-2 gap-3 md:grid-cols-5">
        {[['CPU', h.cpuPercent], ['Memory', h.memoryPercent], ['Swap', h.swapPercent], ['Fullest disk', h.diskMaxPercent]].map(([label, v]) => (
          <Card key={label as string} className="p-3">
            <div className="text-[11px] uppercase tracking-wide text-muted">{label as string}</div>
            <div className="font-mono text-xl font-semibold tabular-nums">{pct(v as number)}</div>
            <UsageBar percent={v as number} label={label as string} />
          </Card>
        ))}
        <Card className="p-3">
          <div className="text-[11px] uppercase tracking-wide text-muted">Uptime ({range})</div>
          <div className={clsx('font-mono text-xl font-semibold tabular-nums', series.data && series.data.uptimePercent < 99 && 'text-amber-500')}>
            {series.data ? `${series.data.uptimePercent.toFixed(series.data.uptimePercent >= 99.95 ? 1 : 2)}%` : '—'}
          </div>
          <div className="text-[11px] text-muted">reports received ÷ expected</div>
        </Card>
      </div>

      {series.error ? <Card><ErrorState message={errorMessage(series.error)} onRetry={() => void series.refetch()} /></Card> : (
        <div className="grid gap-3 md:grid-cols-2">
          <TimeChart title="CPU %" data={rows} percent format={(v) => `${v.toFixed(0)}%`} lines={[{ key: 'cpu', name: 'CPU', color: '#38bdf8' }]} />
          <TimeChart title="Memory and swap %" data={rows} percent format={(v) => `${v.toFixed(0)}%`}
            lines={[{ key: 'memory', name: 'Memory', color: '#a78bfa' }, { key: 'swap', name: 'Swap', color: '#f59e0b' }]} />
          <TimeChart title="Network (bytes/s)" data={rows} format={(v) => formatRate(v)}
            lines={[{ key: 'rx', name: 'Received', color: '#34d399' }, { key: 'tx', name: 'Sent', color: '#f472b6' }]} />
          <TimeChart title="Fullest disk %" data={rows} percent format={(v) => `${v.toFixed(0)}%`} lines={[{ key: 'disk', name: 'Disk', color: '#ef4444' }]} />
          <TimeChart title="Load average (1 min)" data={rows} lines={[{ key: 'load', name: 'Load', color: '#94a3b8' }]} />
        </div>
      )}

      {s ? <SnapshotSections snapshot={s} /> : <Card><EmptyState title="No detail yet" hint="The next report from the agent will fill in disks, processes and services." /></Card>}
    </div>
  )
}

function SnapshotSections({ snapshot: s }: { snapshot: NonNullable<InfraHostDetail['snapshot']> }) {
  const [sort, setSort] = useState<'cpu' | 'memory'>('cpu')
  const [filter, setFilter] = useState('')
  const procs = useMemo(() => {
    const t = filter.trim().toLowerCase()
    return s.topProcesses
      .filter((p) => !t || p.name.toLowerCase().includes(t) || (p.user ?? '').toLowerCase().includes(t) || String(p.pid) === t)
      .sort((a, b) => (sort === 'cpu' ? b.cpuPercent - a.cpuPercent : b.memoryBytes - a.memoryBytes))
  }, [s.topProcesses, sort, filter])

  return (
    <>
      <div className="grid gap-3 md:grid-cols-2">
        <Card className="overflow-x-auto p-0">
          <div className="px-3 pt-3 text-[11px] uppercase tracking-wide text-muted">Disks</div>
          {!s.disks.length ? <p className="p-3 text-[13px] text-muted">No disks reported.</p> : (
            <table className="w-full">
              <thead><tr><th className={th}>Mount</th><th className={th}>Used</th><th className={th}>Free</th><th className={th}>Size</th></tr></thead>
              <tbody>
                {s.disks.map((d) => (
                  <tr key={d.mount} className="border-t border-line">
                    <td className={td}><span className="font-mono text-[12px]">{d.mount}</span>{d.fileSystem && <span className="ml-1 text-[11px] text-muted">{d.fileSystem}</span>}</td>
                    <td className={clsx(td, 'w-40')}><UsageBar percent={(100 * d.usedBytes) / d.totalBytes} label={`Disk ${d.mount}`} /></td>
                    <td className={td}>{formatBytes(d.totalBytes - d.usedBytes)}</td>
                    <td className={td}>{formatBytes(d.totalBytes)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </Card>
        <Card className="overflow-x-auto p-0">
          <div className="px-3 pt-3 text-[11px] uppercase tracking-wide text-muted">Network interfaces</div>
          {!s.interfaces.length ? <p className="p-3 text-[13px] text-muted">No interfaces reported.</p> : (
            <table className="w-full">
              <thead><tr><th className={th}>Interface</th><th className={th}>Received</th><th className={th}>Sent</th><th className={th}>Errors</th></tr></thead>
              <tbody>
                {s.interfaces.map((n) => (
                  <tr key={n.name} className="border-t border-line">
                    <td className={clsx(td, 'font-mono text-[12px]')}>{n.name}</td><td className={td}>{formatRate(n.rxBytesPerSec)}</td>
                    <td className={td}>{formatRate(n.txBytesPerSec)}</td><td className={clsx(td, n.errors > 0 && 'text-amber-500')}>{n.errors}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </Card>
      </div>

      <Card className="overflow-x-auto p-0">
        <div className="flex flex-wrap items-center justify-between gap-2 px-3 pt-3">
          <div className="text-[11px] uppercase tracking-wide text-muted">Top processes</div>
          <div className="flex gap-2">
            <input value={filter} onChange={(e) => setFilter(e.target.value)} placeholder="Filter name, user or PID" aria-label="Filter processes" className="h-7 w-52 rounded-md border border-line bg-panel px-2 text-[12px]" />
            <select value={sort} onChange={(e) => setSort(e.target.value as 'cpu' | 'memory')} aria-label="Sort processes" className={selectClass}>
              <option value="cpu">By CPU</option><option value="memory">By memory</option>
            </select>
          </div>
        </div>
        {!procs.length ? <p className="p-3 text-[13px] text-muted">{s.topProcesses.length ? 'No process matches.' : 'No process data reported.'}</p> : (
          <table className="w-full">
            <thead><tr><th className={th}>PID</th><th className={th}>Name</th><th className={th}>User</th><th className={th}>CPU</th><th className={th}>Memory</th></tr></thead>
            <tbody>
              {procs.map((p) => (
                <tr key={p.pid} className="border-t border-line">
                  <td className={clsx(td, 'font-mono text-[12px]')}>{p.pid}</td><td className={td}>{p.name}</td><td className={clsx(td, 'text-muted')}>{p.user ?? '—'}</td>
                  <td className={clsx(td, 'tabular-nums')}>{p.cpuPercent.toFixed(1)}%</td><td className={clsx(td, 'tabular-nums')}>{formatBytes(p.memoryBytes)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </Card>

      <div className="grid gap-3 md:grid-cols-2">
        <Card className="overflow-x-auto p-0">
          <div className="px-3 pt-3 text-[11px] uppercase tracking-wide text-muted">Services</div>
          {!s.services.length ? <p className="p-3 text-[13px] text-muted">No services watched on this host.</p> : (
            <table className="w-full"><tbody>
              {[...s.services].sort((a, b) => Number(a.status === 'Running') - Number(b.status === 'Running')).map((v) => (
                <tr key={v.name} className="border-t border-line first:border-0">
                  <td className={clsx(td, 'font-medium')}>{v.name}</td>
                  <td className={td}><Badge tone={v.status === 'Running' ? 'green' : v.status === 'Stopped' ? 'red' : 'amber'}>{v.status}</Badge></td>
                  <td className={clsx(td, 'text-muted')}>{v.detail}</td>
                </tr>
              ))}
            </tbody></table>
          )}
        </Card>
        <Card className="overflow-x-auto p-0">
          <div className="px-3 pt-3 text-[11px] uppercase tracking-wide text-muted">Availability checks</div>
          {!s.checks.length ? <p className="p-3 text-[13px] text-muted">No checks configured on this host.</p> : (
            <table className="w-full"><tbody>
              {s.checks.map((c) => (
                <tr key={c.name} className="border-t border-line first:border-0">
                  <td className={td}><span className="font-medium">{c.name}</span> <Badge>{c.kind}</Badge><div className="font-mono text-[11px] text-muted">{c.target}</div></td>
                  <td className={td}>{c.up ? <Badge tone="green">up</Badge> : <><Badge tone="red">down</Badge><div className="text-[11px] text-red-500">{c.error}</div></>}</td>
                  <td className={td}>{c.latencyMs == null ? '—' : `${c.latencyMs.toFixed(0)} ms`}</td>
                </tr>
              ))}
            </tbody></table>
          )}
        </Card>
      </div>

      {s.containers && (
        <Card className="overflow-x-auto p-0">
          <div className="px-3 pt-3 text-[11px] uppercase tracking-wide text-muted">Containers{s.dockerVersion ? ` · Docker ${s.dockerVersion}` : ''}</div>
          {!s.containers.length ? <p className="p-3 text-[13px] text-muted">No containers on this host.</p> : (
            <table className="w-full">
              <thead><tr><th className={th}>Name</th><th className={th}>State</th><th className={th}>CPU</th><th className={th}>Memory</th><th className={th}>Restarts</th></tr></thead>
              <tbody>
                {s.containers.map((c) => (
                  <tr key={c.id} className="border-t border-line">
                    <td className={td}><div className="font-medium">{c.name}</div><div className="max-w-xs truncate text-[11px] text-muted">{c.image}</div></td>
                    <td className={td}><Badge tone={c.state === 'running' ? 'green' : 'neutral'}>{c.state}</Badge></td>
                    <td className={clsx(td, 'tabular-nums')}>{c.state === 'running' ? `${c.cpuPercent.toFixed(1)}%` : '—'}</td>
                    <td className={clsx(td, 'tabular-nums')}>{c.state === 'running' ? `${formatBytes(c.memoryBytes)}${c.memoryLimitBytes > 0 ? ` / ${formatBytes(c.memoryLimitBytes)}` : ''}` : '—'}</td>
                    <td className={td}>{c.restartCount}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </Card>
      )}
    </>
  )
}
