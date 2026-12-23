import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Area, AreaChart, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts'
import { ArrowDown, ArrowUp, Plus, Trash2 } from 'lucide-react'
import { Button, Card, EmptyState, ErrorState, Field, Modal, PageHeader, Skeleton, selectClass } from '../components/ui'
import { api, errorMessage } from '../lib/api'
import { LIVE_HEAVY } from '../lib/live'
import { useGet, type Dashboard, type Monitor, type VulnOverview, type Widget, type WidgetType } from '../lib/workspace'
import { canWrite, useAuth } from '../store/auth'
import { toast } from '../store/ui'
import { useApplications } from './ApplicationPages'

const WIDGETS: Record<WidgetType, string> = {
  requests: 'Requests over time', errors: 'Request errors over time', latency: 'Response time (p95)', logs: 'Log volume', metric: 'Custom metric',
  hosts: 'Servers up / down', security: 'Security events', monitors: 'Uptime monitors', vulnerabilities: 'Open vulnerabilities', incidents: 'Open incidents',
}
const RANGES = [{ hours: 1, label: 'Last hour' }, { hours: 6, label: 'Last 6 hours' }, { hours: 24, label: 'Last 24 hours' }, { hours: 168, label: 'Last 7 days' }]
const num = (n: number) => n.toLocaleString(undefined, { maximumFractionDigits: 1 })

export default function DashboardsPage() {
  const writer = canWrite(useAuth((s) => s.user))
  const q = useGet<Dashboard[]>(['dashboards'], '/dashboards')
  const qc = useQueryClient()
  const [selected, setSelected] = useState<string | null>(null)
  const [hours, setHours] = useState(24)
  const [compare, setCompare] = useState(false)
  const [editing, setEditing] = useState<Dashboard | 'new' | null>(null)
  const current = q.data?.find((d) => d.id === selected) ?? q.data?.[0]
  const remove = useMutation({
    mutationFn: async (id: string) => api.delete(`/dashboards/${id}`),
    onSuccess: () => { setSelected(null); void qc.invalidateQueries({ queryKey: ['dashboards'] }) },
    onError: (e) => toast.error(errorMessage(e)),
  })

  return (
    <div>
      <PageHeader title="Dashboards" subtitle="Build your own view from charts and counters; keep it private or share it with your organization."
        actions={writer ? <Button variant="primary" onClick={() => setEditing('new')}><Plus className="h-3.5 w-3.5" />New dashboard</Button> : undefined} />
      {q.isLoading ? <Skeleton className="h-48" /> : q.error ? <ErrorState message={errorMessage(q.error)} onRetry={() => void q.refetch()} />
        : !current ? <Card><EmptyState title="No dashboards yet" hint="Create one and add the charts you look at every day." /></Card>
        : (
          <>
            <div className="mb-3 flex flex-wrap items-center gap-2">
              <select aria-label="Dashboard" className={selectClass} value={current.id} onChange={(e) => setSelected(e.target.value)}>
                {q.data!.map((d) => <option key={d.id} value={d.id}>{d.name}{d.shared ? ' (shared)' : ''}</option>)}
              </select>
              <select aria-label="Time range" className={selectClass} value={hours} onChange={(e) => setHours(Number(e.target.value))}>
                {RANGES.map((r) => <option key={r.hours} value={r.hours}>{r.label}</option>)}
              </select>
              <label className="flex items-center gap-1.5 text-[13px]"><input type="checkbox" checked={compare} onChange={(e) => setCompare(e.target.checked)} />Compare with the period before</label>
              {writer && <div className="ml-auto flex gap-1.5">
                <Button onClick={() => setEditing(current)}>Edit</Button>
                <Button variant="danger" aria-label="Delete dashboard" onClick={() => { if (confirm(`Delete “${current.name}”?`)) remove.mutate(current.id) }}><Trash2 className="h-3.5 w-3.5" /></Button>
              </div>}
            </div>
            {!current.widgets.length && <Card><EmptyState title="This dashboard is empty" hint="Press Edit to add widgets." /></Card>}
            <div className="grid gap-3 lg:grid-cols-2">
              {current.widgets.map((w, i) => (
                <Card key={i} className={`p-4 ${w.wide ? 'lg:col-span-2' : ''}`}>
                  <h2 className="mb-2 text-[13px] font-semibold">{w.title}</h2>
                  <WidgetBody w={w} hours={hours} compare={compare} />
                </Card>
              ))}
            </div>
          </>
        )}
      {editing && <Editor dashboard={editing === 'new' ? null : editing} onClose={() => setEditing(null)}
        onSaved={(id) => { setEditing(null); setSelected(id); void qc.invalidateQueries({ queryKey: ['dashboards'] }) }} />}
    </div>
  )
}

function WidgetBody({ w, hours, compare }: { w: Widget; hours: number; compare: boolean }) {
  if (w.type === 'hosts') return <Counters url="/infra/overview" pick={(d) => [['Up', d.hostsUp], ['Down', d.hostsDown]]} />
  if (w.type === 'security') return <Counters url="/security/overview" params={{ hours }} pick={(d) => Object.entries(d).filter(([, v]) => typeof v === 'number').slice(0, 4) as [string, number][]} />
  if (w.type === 'monitors') return <Counters<Monitor[]> url="/monitors" pick={(d) => [['Up', d.filter((m) => m.status === 'Up').length], ['Down', d.filter((m) => m.status === 'Down').length]]} />
  if (w.type === 'vulnerabilities') return <Counters<VulnOverview> url="/vulnerabilities/overview" pick={(d) => [['Open', d.open], ...d.openBySeverity.map((s) => [s.severity, s.count] as [string, number])]} />
  if (w.type === 'incidents') return <Counters url="/incidents" params={{ status: 'Open', pageSize: 1 }} pick={(d) => [['Open', d.total]]} />
  return <Chart w={w} hours={hours} compare={compare} />
}

// The overview endpoints have different shapes; each widget picks its own numbers.
// eslint-disable-next-line @typescript-eslint/no-explicit-any
function Counters<T = any>({ url, params, pick }: { url: string; params?: Record<string, unknown>; pick: (data: T) => [string, number][] }) {
  const q = useGet<T>(['widget', url, params], url, params, LIVE_HEAVY)
  if (q.isLoading) return <Skeleton className="h-16" />
  if (q.error || !q.data) return <ErrorState message={errorMessage(q.error)} />
  return (
    <div className="flex flex-wrap gap-6">
      {pick(q.data).map(([label, value]) => (
        <div key={label}><div className="text-2xl font-semibold">{num(value)}</div><div className="text-xs capitalize text-muted">{label}</div></div>
      ))}
    </div>
  )
}

function series(w: Widget, from: Date, to: Date, hours: number) {
  const common = { applicationId: w.applicationId || undefined, service: w.service || undefined, from: from.toISOString(), to: to.toISOString() }
  const bucketSeconds = Math.max(60, Math.round((hours * 3600) / 60))
  if (w.type === 'logs') {
    return api.get<{ buckets: { time: string; levels: { count: number }[] }[] }>('/logs/stats', { params: { ...common, bucketSeconds } })
      .then((r) => r.data.buckets.map((b) => ({ time: b.time, value: b.levels.reduce((n, l) => n + l.count, 0) })))
  }
  if (w.type === 'metric') {
    return api.get<{ points: { time: string; value: number }[] }>('/metrics/query', { params: { ...common, name: w.metric, aggregation: w.aggregation ?? 'Avg', bucketSeconds } })
      .then((r) => r.data.points.map((p) => ({ time: p.time, value: p.value })))
  }
  return api.get<{ points: { time: string; requests: number; errors: number; p95Ms: number }[] }>('/apm/series', { params: { ...common, bucketSeconds } })
    .then((r) => r.data.points.map((p) => ({ time: p.time, value: w.type === 'requests' ? p.requests : w.type === 'errors' ? p.errors : p.p95Ms })))
}

function Chart({ w, hours, compare }: { w: Widget; hours: number; compare: boolean }) {
  const q = useQuery({
    queryKey: ['widget-series', w, hours, compare],
    meta: LIVE_HEAVY,
    queryFn: async () => {
      const to = new Date()
      const from = new Date(to.getTime() - hours * 3_600_000)
      const [now, before] = await Promise.all([series(w, from, to, hours), compare ? series(w, new Date(from.getTime() - hours * 3_600_000), from, hours) : Promise.resolve([])])
      return { now, before }
    },
  })
  if (q.isLoading) return <Skeleton className="h-40" />
  if (q.error || !q.data) return <ErrorState message={errorMessage(q.error)} />
  if (!q.data.now.length) return <p className="py-10 text-center text-xs text-muted">No data in this period.</p>
  // The earlier period is drawn point for point over the current one, matched by position in the window.
  const data = q.data.now.map((p, i) => ({
    time: new Date(p.time).toLocaleString(undefined, hours > 24 ? { month: 'short', day: 'numeric' } : { hour: '2-digit', minute: '2-digit' }),
    value: p.value, before: q.data.before[i]?.value,
  }))
  const total = (list: { value: number }[]) => list.reduce((n, p) => n + p.value, 0) / (w.type === 'latency' || w.type === 'metric' ? Math.max(1, list.length) : 1)
  return (
    <>
      {compare && <p className="mb-1 text-xs text-muted">Now {num(total(q.data.now))} · before {num(total(q.data.before))}</p>}
      <div className="h-40">
        <ResponsiveContainer>
          <AreaChart data={data}>
            <XAxis dataKey="time" tick={{ fontSize: 10 }} minTickGap={50} />
            <YAxis tick={{ fontSize: 10 }} width={45} />
            <Tooltip />
            {compare && <Area dataKey="before" name="Before" stroke="var(--muted)" fill="none" strokeDasharray="4 3" isAnimationActive={false} />}
            <Area dataKey="value" name={w.title} stroke="var(--accent)" fill="var(--accent)" fillOpacity={0.15} isAnimationActive={false} />
          </AreaChart>
        </ResponsiveContainer>
      </div>
    </>
  )
}

function Editor({ dashboard, onClose, onSaved }: { dashboard: Dashboard | null; onClose: () => void; onSaved: (id: string) => void }) {
  const apps = useApplications()
  const metrics = useGet<{ name: string }[]>(['metric-names'], '/metrics/names')
  const [name, setName] = useState(dashboard?.name ?? '')
  const [shared, setShared] = useState(dashboard?.shared ?? false)
  const [widgets, setWidgets] = useState<Widget[]>(dashboard?.widgets ?? [])
  const save = useMutation({
    mutationFn: async () => {
      const body = { name, shared, widgets }
      return (dashboard ? await api.put<Dashboard>(`/dashboards/${dashboard.id}`, body) : await api.post<Dashboard>('/dashboards', body)).data
    },
    onSuccess: (d) => onSaved(d.id),
  })
  const change = (i: number, patch: Partial<Widget>) => setWidgets((l) => l.map((w, x) => (x === i ? { ...w, ...patch } : w)))
  const move = (i: number, by: number) => setWidgets((l) => { const next = [...l]; const [w] = next.splice(i, 1); next.splice(i + by, 0, w); return next })

  return (
    <Modal title={dashboard ? 'Edit dashboard' : 'New dashboard'} onClose={onClose} wide>
      <form className="space-y-3" onSubmit={(e) => { e.preventDefault(); save.mutate() }}>
        <Field label="Name" required maxLength={100} value={name} onChange={(e) => setName(e.target.value)} />
        <label className="flex items-center gap-2 text-[13px]"><input type="checkbox" checked={shared} disabled={dashboard ? !dashboard.mine : false} onChange={(e) => setShared(e.target.checked)} />Share with everyone in the organization</label>
        {widgets.map((w, i) => (
          <div key={i} className="space-y-2 rounded-lg border border-line p-3">
            <div className="flex gap-2">
              <input aria-label="Widget title" required maxLength={100} className={`${selectClass} min-w-0 flex-1`} value={w.title} onChange={(e) => change(i, { title: e.target.value })} />
              <Button type="button" aria-label="Move up" disabled={i === 0} onClick={() => move(i, -1)}><ArrowUp className="h-3.5 w-3.5" /></Button>
              <Button type="button" aria-label="Move down" disabled={i === widgets.length - 1} onClick={() => move(i, 1)}><ArrowDown className="h-3.5 w-3.5" /></Button>
              <Button type="button" variant="danger" aria-label="Remove widget" onClick={() => setWidgets((l) => l.filter((_, x) => x !== i))}><Trash2 className="h-3.5 w-3.5" /></Button>
            </div>
            <div className="flex flex-wrap items-center gap-2">
              {['metric', 'logs', 'requests', 'errors', 'latency'].includes(w.type) && (
                <select aria-label="Application" className={selectClass} value={w.applicationId ?? ''} onChange={(e) => change(i, { applicationId: e.target.value || null })}>
                  <option value="">All applications</option>
                  {apps.data?.map((a) => <option key={a.id} value={a.id}>{a.name}</option>)}
                </select>
              )}
              {w.type === 'metric' && (
                <>
                  <select aria-label="Metric" required className={selectClass} value={w.metric ?? ''} onChange={(e) => change(i, { metric: e.target.value })}>
                    <option value="">Choose a metric…</option>
                    {metrics.data?.map((m) => <option key={m.name}>{m.name}</option>)}
                  </select>
                  <select aria-label="Aggregation" className={selectClass} value={w.aggregation ?? 'Avg'} onChange={(e) => change(i, { aggregation: e.target.value })}>
                    <option>Avg</option><option>Sum</option><option>Min</option><option>Max</option><option>Count</option>
                  </select>
                </>
              )}
              <label className="flex items-center gap-1.5 text-xs"><input type="checkbox" checked={w.wide} onChange={(e) => change(i, { wide: e.target.checked })} />Full width</label>
            </div>
          </div>
        ))}
        {widgets.length < 20 && (
          <select aria-label="Add widget" className={`${selectClass} w-full`} value="" onChange={(e) => {
            const type = e.target.value as WidgetType
            if (type) setWidgets((l) => [...l, { type, title: WIDGETS[type], metric: null, aggregation: null, applicationId: null, service: null, wide: false }])
          }}>
            <option value="">+ Add a widget…</option>
            {Object.entries(WIDGETS).map(([k, v]) => <option key={k} value={k}>{v}</option>)}
          </select>
        )}
        {save.error && <p role="alert" className="text-xs text-red-500">{errorMessage(save.error)}</p>}
        <div className="flex justify-end gap-2"><Button type="button" onClick={onClose}>Cancel</Button><Button type="submit" variant="primary" loading={save.isPending}>Save</Button></div>
      </form>
    </Modal>
  )
}
