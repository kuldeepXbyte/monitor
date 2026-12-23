import { useQuery } from '@tanstack/react-query'
import clsx from 'clsx'
import { Filter, GitBranch, RefreshCw, ScrollText, Search } from 'lucide-react'
import { useMemo, useState, type ReactNode } from 'react'
import { CartesianGrid, Line, LineChart, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts'
import { Link, useNavigate, useSearchParams } from 'react-router-dom'
import { DataTable } from '../components/DataTable'
import { Badge, Card, EmptyState, ErrorState, PageHeader, Skeleton, StatTile, Tabs, selectClass, timeAgo } from '../components/ui'
import { api, errorMessage } from '../lib/api'
import type {
  ApmCode, ApmDatabase, ApmEndpoint, ApmErrorGroup, ApmExternal, ApmSeries, ApmService, ApmSlowTransaction, ApmSort, ServiceMapData,
} from '../lib/types'
import { useApplications } from './ApplicationPages'
import { RANGES } from './LogsPage'
import { ServiceMapView } from './ServiceMap'
import { fmtMs } from './TracePages'

const TABS = [
  { key: 'services', label: 'Services' },
  { key: 'map', label: 'Service map' },
  { key: 'requests', label: 'Requests' },
  { key: 'slow', label: 'Slow transactions' },
  { key: 'errors', label: 'Errors' },
  { key: 'database', label: 'Database' },
  { key: 'external', label: 'External services' },
  { key: 'code', label: 'Code insights' },
] as const
type TabKey = (typeof TABS)[number]['key']

const SORTS: { value: ApmSort; label: string }[] = [
  { value: 'TotalTime', label: 'Total time' },
  { value: 'Calls', label: 'Most calls' },
  { value: 'AvgLatency', label: 'Slowest average' },
  { value: 'P95', label: 'Slowest p95' },
  { value: 'Errors', label: 'Most errors' },
]

const APM_RANGES = RANGES.filter((r) => r.key !== 'all')
export const fmtPct = (r: number) => (r === 0 ? '0%' : r < 0.001 ? '<0.1%' : `${(r * 100).toFixed(r < 0.1 ? 1 : 0)}%`)
const fmtNum = (n: number) => n.toLocaleString()
const fmtRate = (perMin: number) => (perMin >= 10 ? `${Math.round(perMin)}/min` : perMin >= 0.1 ? `${perMin.toFixed(1)}/min` : `${(perMin * 60).toFixed(1)}/h`)
const latencyTone = (ms: number) => (ms >= 1000 ? 'text-red-500' : ms >= 300 ? 'text-amber-500' : '')
const errorTone = (rate: number) => (rate >= 0.05 ? 'text-red-500' : rate > 0 ? 'text-amber-500' : '')

interface Scope {
  app: string
  service: string
  range: string
}

/** One APM request: the shared window (app, service, range) plus tab specific params. Refreshes while visible. */
function useApm<T>(path: string, scope: Scope, extra: Record<string, string | number | boolean | undefined> = {}, opts: { ignoreService?: boolean } = {}) {
  return useQuery({
    queryKey: ['apm', path, scope, extra, opts.ignoreService ?? false],
    refetchInterval: 30_000,
    queryFn: async () => {
      const ms = APM_RANGES.find((r) => r.key === scope.range)?.ms ?? 3600_000
      const to = new Date()
      return (
        await api.get<T>(`/apm/${path}`, {
          params: {
            applicationId: scope.app || undefined,
            service: opts.ignoreService ? undefined : scope.service || undefined,
            from: new Date(to.getTime() - ms).toISOString(),
            to: to.toISOString(),
            ...extra,
          },
        })
      ).data
    },
  })
}

const NO_DATA_HINT = 'APM is built from the traces your applications send over OpenTelemetry (http/protobuf, X-API-Key). See the API keys tab of an application.'

// ------------------------------------------------------------------ page
export default function ApmPage() {
  const apps = useApplications()
  const [params, setParams] = useSearchParams()
  const tab: TabKey = TABS.find((t) => t.key === params.get('tab'))?.key ?? 'services'
  const scope: Scope = { app: params.get('app') ?? '', service: params.get('service') ?? '', range: APM_RANGES.find((r) => r.key === params.get('range'))?.key ?? '1h' }
  const set = (next: Partial<Scope & { tab: TabKey }>) => {
    const p = new URLSearchParams(params)
    for (const [k, v] of Object.entries(next)) {
      if (v) p.set(k, v)
      else p.delete(k)
    }
    setParams(p, { replace: true })
  }

  // The service picker always lists every service in the window, whatever service is selected.
  const services = useApm<ApmService[]>('services', scope, {}, { ignoreService: true })
  const selected = services.data?.find((s) => s.service === scope.service)

  return (
    <>
      <PageHeader
        title="Application Performance"
        subtitle="Service health, requests, errors, dependencies and code performance from distributed telemetry."
        actions={
          <div className="hidden items-center gap-1.5 rounded-md border border-line bg-panel px-2.5 py-1.5 text-xs text-muted sm:flex">
            <span className="h-1.5 w-1.5 rounded-full bg-emerald-500" />
            <RefreshCw className="h-3 w-3" /> Live · 30s
          </div>
        }
      />
      <Card className="mb-4 overflow-hidden">
        <div className="flex items-center gap-2 border-b border-line px-4 py-2.5">
          <Filter className="h-4 w-4 text-muted" />
          <span className="text-xs font-medium">Telemetry scope</span>
        </div>
        <div className="grid gap-3 p-3 sm:grid-cols-2 lg:grid-cols-3">
          <label className="grid gap-1 text-[11px] font-medium uppercase tracking-wide text-muted">
            Application
            <select aria-label="Application" className={`${selectClass} w-full normal-case`} value={scope.app} onChange={(e) => set({ app: e.target.value, service: '' })}>
              <option value="">All applications</option>
              {apps.data?.map((a) => (
                <option key={a.id} value={a.id}>
                  {a.name} ({a.environment})
                </option>
              ))}
            </select>
          </label>
          <label className="grid gap-1 text-[11px] font-medium uppercase tracking-wide text-muted">
            Service
            <select aria-label="Service" className={`${selectClass} w-full normal-case`} value={scope.service} onChange={(e) => set({ service: e.target.value })}>
              <option value="">All services</option>
              {services.data?.map((s) => (
                <option key={s.service} value={s.service}>
                  {s.service}
                </option>
              ))}
            </select>
          </label>
          <label className="grid gap-1 text-[11px] font-medium uppercase tracking-wide text-muted">
            Time range
            <select aria-label="Time range" className={`${selectClass} w-full normal-case`} value={scope.range} onChange={(e) => set({ range: e.target.value })}>
              {APM_RANGES.map((r) => (
                <option key={r.key} value={r.key}>
                  {r.label}
                </option>
              ))}
            </select>
          </label>
        </div>
      </Card>

      {selected && <ServiceOverview service={selected} scope={scope} />}
      {!scope.service && !!services.data?.length && <Summary services={services.data} onSelect={(service) => set({ service, tab: 'requests' })} />}

      <Tabs tabs={TABS} value={tab} onChange={(t) => set({ tab: t })} className="mb-3" />

      <div className="w-full">
        {tab === 'services' && <ServicesTab q={services} onSelect={(service) => set({ service, tab: 'requests' })} />}
        {tab === 'map' && <MapTab scope={scope} onSelect={(service) => set({ service, tab: 'requests' })} />}
        {tab === 'requests' && <RequestsTab scope={scope} />}
        {tab === 'slow' && <SlowTab scope={scope} />}
        {tab === 'errors' && <ErrorsTab scope={scope} />}
        {tab === 'database' && <DatabaseTab scope={scope} />}
        {tab === 'external' && <ExternalTab scope={scope} />}
        {tab === 'code' && <CodeTab scope={scope} />}
      </div>
    </>
  )
}

// ------------------------------------------------------------------ all services at a glance
const UNHEALTHY_ERROR_RATE = 0.05
const SLOW_P95_MS = 1000
const needsAttention = (s: ApmService) => s.errorRate >= UNHEALTHY_ERROR_RATE || s.p95Ms >= SLOW_P95_MS

function Summary({ services, onSelect }: { services: ApmService[]; onSelect: (service: string) => void }) {
  const requests = services.reduce((n, s) => n + s.requests, 0)
  const errors = services.reduce((n, s) => n + s.errors, 0)
  const rate = requests ? errors / requests : 0
  const slowest = services.reduce((a, b) => (b.p95Ms > a.p95Ms ? b : a))
  const bad = services.filter(needsAttention).sort((a, b) => b.errorRate - a.errorRate || b.p95Ms - a.p95Ms)
  return (
    <div className="mb-3 space-y-3">
      <div className="grid grid-cols-2 gap-3 lg:grid-cols-4">
        <StatTile label="Requests" value={fmtNum(requests)} hint={`${services.length} service${services.length === 1 ? '' : 's'}`} />
        <StatTile label="Error rate" value={fmtPct(rate)} tone={errorTone(rate)} hint={`${fmtNum(errors)} failed`} />
        <StatTile label="Slowest p95" value={fmtMs(slowest.p95Ms)} tone={latencyTone(slowest.p95Ms)} hint={slowest.service} onClick={() => onSelect(slowest.service)} />
        <StatTile label="Need attention" value={bad.length} tone={bad.length ? 'text-red-500' : 'text-emerald-500'} hint={`errors ≥ ${UNHEALTHY_ERROR_RATE * 100}% or p95 ≥ 1 s`} />
      </div>
      {!!bad.length && (
        <Card className="flex flex-wrap items-center gap-2 p-2.5">
          <span className="text-xs text-muted">Look at:</span>
          {bad.slice(0, 6).map((s) => (
            <button key={s.service} onClick={() => onSelect(s.service)} className="rounded-md border border-red-500/40 bg-red-500/10 px-2 py-1 text-xs hover:bg-red-500/20">
              {s.service} · {fmtPct(s.errorRate)} errors · p95 {fmtMs(s.p95Ms)}
            </button>
          ))}
        </Card>
      )}
    </div>
  )
}

// ------------------------------------------------------------------ selected service header
function Kpi({ label, value, tone }: { label: string; value: string; tone?: string }) {
  return (
    <div className="min-w-20">
      <div className="text-[11px] uppercase tracking-wide text-muted">{label}</div>
      <div className={clsx('font-mono text-lg font-semibold tabular-nums', tone)}>{value}</div>
    </div>
  )
}

function ServiceOverview({ service: s, scope }: { service: ApmService; scope: Scope }) {
  const series = useApm<ApmSeries>('series', scope)
  const data = useMemo(
    () => (series.data?.points ?? []).map((p) => ({ t: new Date(p.time).getTime(), requests: p.requests, errorRate: p.requests ? (p.errors / p.requests) * 100 : 0, avg: p.avgMs, p95: p.p95Ms })),
    [series.data],
  )
  const short = (APM_RANGES.find((r) => r.key === scope.range)?.ms ?? 0) <= 24 * 3600_000
  const fmtT = (t: number) => new Date(t).toLocaleTimeString([], short ? { hour: '2-digit', minute: '2-digit' } : { month: 'short', day: 'numeric', hour: '2-digit' })

  const chart = (title: string, lines: { key: string; color: string; name: string }[], fmt: (v: number) => string) => (
    <div>
      <div className="mb-1 text-[11px] uppercase tracking-wide text-muted">{title}</div>
      <div className="h-36" role="img" aria-label={`${title} chart`}>
        <ResponsiveContainer width="100%" height="100%">
          <LineChart data={data} margin={{ top: 4, right: 8, bottom: 0, left: 0 }}>
            <CartesianGrid stroke="var(--line)" vertical={false} />
            <XAxis dataKey="t" type="number" scale="time" domain={['dataMin', 'dataMax']} tickFormatter={fmtT} stroke="var(--muted)" fontSize={10} tickLine={false} />
            <YAxis stroke="var(--muted)" fontSize={10} tickLine={false} axisLine={false} width={48} tickFormatter={(v) => fmt(Number(v))} domain={[0, 'auto']} />
            <Tooltip
              contentStyle={{ background: 'var(--panel)', border: '1px solid var(--line)', borderRadius: 6, fontSize: 12 }}
              labelFormatter={(t) => new Date(Number(t)).toLocaleString()}
              formatter={(v, n) => [fmt(Number(v)), n]}
            />
            {lines.map((l) => (
              <Line key={l.key} type="monotone" dataKey={l.key} name={l.name} stroke={l.color} strokeWidth={2} dot={data.length < 30} isAnimationActive={false} />
            ))}
          </LineChart>
        </ResponsiveContainer>
      </div>
    </div>
  )

  return (
    <Card className="mb-3 p-4">
      <div className="mb-3 flex flex-wrap items-end gap-x-6 gap-y-2">
        <div className="mr-2 min-w-0">
          <h2 className="break-all text-base font-semibold">{s.service}</h2>
          <div className="flex gap-3 text-xs">
            <Link className="inline-flex items-center gap-1 text-accent hover:underline" to={`/traces?service=${encodeURIComponent(s.service)}&range=${scope.range}${scope.app ? `&app=${scope.app}` : ''}`}>
              <GitBranch className="h-3 w-3" /> Traces
            </Link>
            <Link className="inline-flex items-center gap-1 text-accent hover:underline" to={`/logs?service=${encodeURIComponent(s.service)}&range=${scope.range}${scope.app ? `&app=${scope.app}` : ''}`}>
              <ScrollText className="h-3 w-3" /> Logs
            </Link>
          </div>
        </div>
        <Kpi label="Throughput" value={fmtRate(s.requestsPerMinute)} />
        <Kpi label="Requests" value={fmtNum(s.requests)} />
        <Kpi label="Error rate" value={fmtPct(s.errorRate)} tone={errorTone(s.errorRate)} />
        <Kpi label="Avg" value={fmtMs(s.avgMs)} />
        <Kpi label="p50" value={fmtMs(s.p50Ms)} />
        <Kpi label="p95" value={fmtMs(s.p95Ms)} tone={latencyTone(s.p95Ms)} />
        <Kpi label="p99" value={fmtMs(s.p99Ms)} tone={latencyTone(s.p99Ms)} />
      </div>
      {series.isLoading ? (
        <Skeleton className="h-36 w-full" />
      ) : series.error ? (
        <ErrorState message={errorMessage(series.error)} onRetry={() => void series.refetch()} />
      ) : !data.length ? (
        <p className="py-6 text-center text-xs text-muted">No requests for this service in the selected range.</p>
      ) : (
        <div className="grid gap-4 lg:grid-cols-3">
          {chart('Throughput (requests / bucket)', [{ key: 'requests', color: 'var(--accent)', name: 'Requests' }], (v) => fmtNum(Math.round(v)))}
          {chart('Error rate', [{ key: 'errorRate', color: '#ef4444', name: 'Error rate' }], (v) => `${v.toFixed(v < 10 ? 1 : 0)}%`)}
          {chart('Latency', [{ key: 'avg', color: '#10b981', name: 'Average' }, { key: 'p95', color: '#f59e0b', name: 'p95' }], fmtMs)}
        </div>
      )}
    </Card>
  )
}

// ------------------------------------------------------------------ tabs
function Toolbar({ children }: { children: ReactNode }) {
  return <div className="flex flex-wrap items-center gap-2 border-b border-line p-2.5">{children}</div>
}

function SortSelect({ value, onChange }: { value: ApmSort; onChange: (s: ApmSort) => void }) {
  return (
    <select aria-label="Sort by" className={selectClass} value={value} onChange={(e) => onChange(e.target.value as ApmSort)}>
      {SORTS.map((s) => (
        <option key={s.value} value={s.value}>
          Sort: {s.label}
        </option>
      ))}
    </select>
  )
}

function ServicesTab({ q, onSelect }: { q: ReturnType<typeof useApm<ApmService[]>>; onSelect: (service: string) => void }) {
  const [find, setFind] = useState('')
  const rows = q.data?.filter((s) => s.service.toLowerCase().includes(find.trim().toLowerCase()))
  return (
    <Card>
      <Toolbar>
        <div className="relative w-full sm:w-64">
          <Search className="pointer-events-none absolute left-2 top-2 h-4 w-4 text-muted" aria-hidden />
          <input
            aria-label="Find a service"
            value={find}
            onChange={(e) => setFind(e.target.value)}
            placeholder="Find a service…"
            className="h-8 w-full rounded-md border border-line bg-panel pl-8 pr-2 text-[13px] placeholder:text-muted/60"
          />
        </div>
      </Toolbar>
      <DataTable
        q={{ ...q, data: rows }}
        rowKey={(s) => s.service}
        onRow={(s) => onSelect(s.service)}
        empty={find.trim() ? { title: 'No service matches', hint: 'Clear the search to see every service.' } : { title: 'No services yet', hint: NO_DATA_HINT }}
        cols={[
          { header: 'Service', sort: (s) => s.service, cell: (s) => <span className="font-medium">{s.service}</span> },
          { header: 'Throughput', sort: (s) => s.requestsPerMinute, right: true, width: '8rem', cell: (s) => fmtRate(s.requestsPerMinute) },
          { header: 'Requests', sort: (s) => s.requests, right: true, width: '7rem', cell: (s) => fmtNum(s.requests) },
          { header: 'Error rate', sort: (s) => s.errorRate, right: true, width: '7rem', cell: (s) => <span className={errorTone(s.errorRate)}>{fmtPct(s.errorRate)}</span> },
          { header: 'Avg', sort: (s) => s.avgMs, right: true, width: '6.5rem', cell: (s) => fmtMs(s.avgMs) },
          { header: 'p95', sort: (s) => s.p95Ms, right: true, width: '6.5rem', cell: (s) => <span className={latencyTone(s.p95Ms)}>{fmtMs(s.p95Ms)}</span> },
          { header: 'p99', sort: (s) => s.p99Ms, right: true, width: '6.5rem', cell: (s) => <span className={latencyTone(s.p99Ms)}>{fmtMs(s.p99Ms)}</span> },
          { header: 'Last seen', width: '6rem', cell: (s) => <span className="text-muted">{timeAgo(s.lastSeen)}</span> },
        ]}
      />
    </Card>
  )
}

function MapTab({ scope, onSelect }: { scope: Scope; onSelect: (service: string) => void }) {
  const q = useApm<ServiceMapData>('service-map', scope, {}, { ignoreService: true })
  return (
    <Card>
      {q.isLoading ? (
        <Skeleton className="m-3 h-64" />
      ) : q.error ? (
        <ErrorState message={errorMessage(q.error)} onRetry={() => void q.refetch()} />
      ) : !q.data?.nodes.length ? (
        <EmptyState title="Nothing to map yet" hint="The map is drawn from spans: calls between services, to databases and to external hosts. Propagate trace context between your services so their spans join one trace." />
      ) : (
        <ServiceMapView data={q.data} onSelectService={onSelect} />
      )}
    </Card>
  )
}

function RequestsTab({ scope }: { scope: Scope }) {
  const [sort, setSort] = useState<ApmSort>('TotalTime')
  const q = useApm<ApmEndpoint[]>('endpoints', scope, { sort })
  return (
    <Card>
      <Toolbar>
        <SortSelect value={sort} onChange={setSort} />
        <span className="text-xs text-muted">Every operation that receives requests: HTTP routes, queue consumers, background jobs.</span>
      </Toolbar>
      <DataTable
        q={q}
        rowKey={(e) => `${e.service}|${e.name}`}
        empty={{ title: 'No requests in this range', hint: NO_DATA_HINT }}
        cols={[
          { header: 'Operation', cell: (e) => <span className="font-mono" title={e.name}>{e.name}</span> },
          { header: 'Service', width: '9rem', cell: (e) => e.service },
          { header: 'Calls', right: true, width: '6rem', cell: (e) => fmtNum(e.calls) },
          { header: 'Errors', right: true, width: '6rem', cell: (e) => <span className={errorTone(e.errors / e.calls)}>{fmtPct(e.errors / e.calls)}</span> },
          { header: 'Avg', right: true, width: '6rem', cell: (e) => fmtMs(e.avgMs) },
          { header: 'p95', right: true, width: '6rem', cell: (e) => <span className={latencyTone(e.p95Ms)}>{fmtMs(e.p95Ms)}</span> },
          { header: 'p99', right: true, width: '6rem', cell: (e) => <span className={latencyTone(e.p99Ms)}>{fmtMs(e.p99Ms)}</span> },
          { header: 'Max', right: true, width: '6rem', cell: (e) => fmtMs(e.maxMs) },
        ]}
      />
    </Card>
  )
}

const THRESHOLDS = [
  { ms: 0, label: 'Slowest first' },
  { ms: 100, label: '> 100 ms' },
  { ms: 500, label: '> 500 ms' },
  { ms: 1000, label: '> 1 s' },
  { ms: 5000, label: '> 5 s' },
]

function SlowTab({ scope }: { scope: Scope }) {
  const navigate = useNavigate()
  const [min, setMin] = useState(500)
  const q = useApm<ApmSlowTransaction[]>('slow-transactions', scope, { minDurationMs: min })
  return (
    <Card>
      <Toolbar>
        <select aria-label="Duration threshold" className={selectClass} value={min} onChange={(e) => setMin(Number(e.target.value))}>
          {THRESHOLDS.map((t) => (
            <option key={t.ms} value={t.ms}>
              {t.label}
            </option>
          ))}
        </select>
        <span className="text-xs text-muted">“Typical” is the median of the same operation in this range; the multiplier shows how far an outlier is from normal. Click a row for its trace.</span>
      </Toolbar>
      <DataTable
        q={q}
        rowKey={(t) => t.spanId + t.traceId}
        onRow={(t) => navigate(`/traces/${t.traceId}`)}
        empty={{ title: 'No slow transactions', hint: min ? 'Nothing exceeded the threshold in this range. Try a lower one.' : NO_DATA_HINT }}
        cols={[
          { header: 'Started', width: '7rem', cell: (t) => <span className="text-muted">{timeAgo(t.startTime)}</span> },
          { header: 'Operation', cell: (t) => <span className="font-mono" title={t.name}>{t.name}</span> },
          { header: 'Service', width: '9rem', cell: (t) => t.service },
          { header: 'Duration', right: true, width: '7rem', cell: (t) => <span className={latencyTone(t.durationMs)}>{fmtMs(t.durationMs)}</span> },
          { header: 'Typical', right: true, width: '7rem', cell: (t) => fmtMs(t.typicalMs) },
          { header: 'vs typical', right: true, width: '6rem', cell: (t) => (t.typicalMs > 0 ? `${(t.durationMs / t.typicalMs).toFixed(1)}×` : '—') },
          { header: 'Status', width: '5rem', cell: (t) => (t.hasError ? <Badge tone="red">Error</Badge> : <Badge tone="green">OK</Badge>) },
        ]}
      />
    </Card>
  )
}

function ErrorsTab({ scope }: { scope: Scope }) {
  const [recent, setRecent] = useState(false)
  const [open, setOpen] = useState<string | null>(null)
  const q = useApm<ApmErrorGroup[]>('errors', scope, { recent })
  return (
    <Card>
      <Toolbar>
        <select aria-label="Order" className={selectClass} value={recent ? 'recent' : 'count'} onChange={(e) => setRecent(e.target.value === 'recent')}>
          <option value="count">Most frequent</option>
          <option value="recent">Most recent</option>
        </select>
        <span className="text-xs text-muted">Exceptions recorded on spans and in logs, grouped by service, type and message (numbers and ids ignored). Click a row for details.</span>
      </Toolbar>
      <DataTable
        q={q}
        rowKey={(e) => e.fingerprint}
        expand={{
          isOpen: (e) => open === e.fingerprint,
          toggle: (e) => setOpen((o) => (o === e.fingerprint ? null : e.fingerprint)),
          render: (e) => (
            <div className="space-y-2 text-xs">
              <p className="whitespace-pre-wrap break-words">{e.message || '(no message)'}</p>
              {e.sampleStackTrace && <pre className="max-h-56 overflow-auto rounded bg-panel p-2 font-mono text-[11px]">{e.sampleStackTrace}</pre>}
              <div className="flex flex-wrap items-center gap-3 text-muted">
                <span>First seen {timeAgo(e.firstSeen)}</span>
                <span>Source: {e.source === 'trace' ? 'trace span' : 'log'}</span>
                <Link className="text-accent hover:underline" to={`/logs?service=${encodeURIComponent(e.service)}&levels=Error,Critical&range=${scope.range}`}>
                  Error logs of {e.service}
                </Link>
                {e.sampleTraceId && (
                  <Link className="text-accent hover:underline" to={`/traces/${e.sampleTraceId}`}>
                    View latest trace
                  </Link>
                )}
              </div>
            </div>
          ),
        }}
        empty={{ title: 'No errors in this range', hint: 'Failed spans, exception events and logs that carry an exception show up here.' }}
        cols={[
          {
            header: 'Error',
            cell: (e) => (
              <span title={e.message}>
                <span className="font-medium">{e.exceptionType ?? 'Error'}</span>
                <span className="text-muted"> · {e.message || '(no message)'}</span>
              </span>
            ),
          },
          { header: 'Service', width: '9rem', cell: (e) => e.service },
          { header: 'Occurrences', right: true, width: '7rem', cell: (e) => fmtNum(e.occurrences) },
          { header: 'Traces', right: true, width: '5rem', cell: (e) => fmtNum(e.traces) },
          { header: 'Last seen', width: '6rem', cell: (e) => <span className="text-muted">{timeAgo(e.lastSeen)}</span> },
        ]}
      />
    </Card>
  )
}

function DatabaseTab({ scope }: { scope: Scope }) {
  const [sort, setSort] = useState<ApmSort>('TotalTime')
  const q = useApm<ApmDatabase[]>('database', scope, { sort })
  return (
    <Card>
      <Toolbar>
        <SortSelect value={sort} onChange={setSort} />
        <span className="text-xs text-muted">Queries from spans with a <code>db.system</code> attribute; string and number literals become ? so one query shape is one row.</span>
      </Toolbar>
      <DataTable
        q={q}
        rowKey={(d) => `${d.system}|${d.database}|${d.statement}`}
        empty={{ title: 'No database calls', hint: 'Enable database instrumentation (for example the EF Core, Npgsql or SqlClient OpenTelemetry instrumentation) so queries are recorded as spans.' }}
        cols={[
          { header: 'Statement', cell: (d) => <span className="font-mono" title={d.statement}>{d.statement}</span> },
          { header: 'Database', width: '10rem', cell: (d) => `${d.system}${d.database ? ` · ${d.database}` : ''}` },
          { header: 'Calls', right: true, width: '5.5rem', cell: (d) => fmtNum(d.calls) },
          { header: 'Errors', right: true, width: '5.5rem', cell: (d) => <span className={d.errors ? 'text-red-500' : ''}>{fmtNum(d.errors)}</span> },
          { header: 'Avg', right: true, width: '6rem', cell: (d) => <span className={latencyTone(d.avgMs)}>{fmtMs(d.avgMs)}</span> },
          { header: 'p95', right: true, width: '6rem', cell: (d) => <span className={latencyTone(d.p95Ms)}>{fmtMs(d.p95Ms)}</span> },
          { header: 'Total time', right: true, width: '6.5rem', cell: (d) => fmtMs(d.totalMs) },
        ]}
      />
    </Card>
  )
}

function ExternalTab({ scope }: { scope: Scope }) {
  const [sort, setSort] = useState<ApmSort>('TotalTime')
  const q = useApm<ApmExternal[]>('external', scope, { sort })
  return (
    <Card>
      <Toolbar>
        <SortSelect value={sort} onChange={setSort} />
        <span className="text-xs text-muted">Outgoing calls to hosts that send no spans of their own: third-party APIs and uninstrumented services.</span>
      </Toolbar>
      <DataTable
        q={q}
        rowKey={(x) => x.host}
        empty={{ title: 'No external calls', hint: 'Outgoing HTTP client spans (server.address / url.full) to hosts without their own spans appear here.' }}
        cols={[
          { header: 'Host', cell: (x) => <span className="font-mono">{x.host}</span> },
          { header: 'Callers', right: true, width: '5.5rem', cell: (x) => fmtNum(x.callers) },
          { header: 'Calls', right: true, width: '6rem', cell: (x) => fmtNum(x.calls) },
          { header: 'Errors', right: true, width: '6rem', cell: (x) => <span className={errorTone(x.errors / x.calls)}>{fmtPct(x.errors / x.calls)}</span> },
          { header: 'Avg', right: true, width: '6rem', cell: (x) => <span className={latencyTone(x.avgMs)}>{fmtMs(x.avgMs)}</span> },
          { header: 'p95', right: true, width: '6rem', cell: (x) => <span className={latencyTone(x.p95Ms)}>{fmtMs(x.p95Ms)}</span> },
          { header: 'Total time', right: true, width: '6.5rem', cell: (x) => fmtMs(x.totalMs) },
          { header: 'Last call', width: '6rem', cell: (x) => <span className="text-muted">{timeAgo(x.lastSeen)}</span> },
        ]}
      />
    </Card>
  )
}

function CodeTab({ scope }: { scope: Scope }) {
  const q = useApm<ApmCode[]>('code', scope)
  return (
    <Card>
      <Toolbar>
        <span className="text-xs text-muted">
          Instrumented methods (internal spans, or spans with <code>code.namespace</code> / <code>code.function</code>) ranked by self time: time spent in the method itself, excluding the calls it makes.
        </span>
      </Toolbar>
      <DataTable
        q={q}
        rowKey={(c) => `${c.service}|${c.name}|${c.location}`}
        empty={{ title: 'No instrumented methods', hint: 'Wrap important methods in an Activity (ActivitySource.StartActivity) or add code.* attributes to spans. Only code you instrument can be analysed.' }}
        cols={[
          { header: 'Method', cell: (c) => <span className="font-mono" title={c.location ?? c.name}>{c.name}</span> },
          { header: 'Service', width: '9rem', cell: (c) => c.service },
          { header: 'Calls', right: true, width: '6rem', cell: (c) => fmtNum(c.calls) },
          { header: 'Errors', right: true, width: '6rem', cell: (c) => <span className={c.errors ? 'text-red-500' : ''}>{fmtNum(c.errors)}</span> },
          { header: 'Avg self', right: true, width: '6.5rem', cell: (c) => fmtMs(c.avgSelfMs) },
          { header: 'p95', right: true, width: '6rem', cell: (c) => <span className={latencyTone(c.p95Ms)}>{fmtMs(c.p95Ms)}</span> },
          { header: 'Total self', right: true, width: '6.5rem', cell: (c) => fmtMs(c.totalSelfMs) },
        ]}
      />
    </Card>
  )
}
