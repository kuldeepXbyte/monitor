import { useQuery } from '@tanstack/react-query'
import { Bell, Download, Search } from 'lucide-react'
import { useMemo, useState } from 'react'
import { Link } from 'react-router-dom'
import { Area, AreaChart, CartesianGrid, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts'
import { Badge, Button, Card, EmptyState, ErrorState, PageHeader, Skeleton, StatTile, selectClass } from '../components/ui'
import { api, errorMessage } from '../lib/api'
import { LIVE, LIVE_HEAVY } from '../lib/live'
import type { MetricName, MetricSeries } from '../lib/types'
import { useUrlParams } from '../lib/url'
import { useApplications } from './ApplicationPages'
import { RANGES } from './LogsPage'

const AGGS = ['Avg', 'Sum', 'Min', 'Max', 'Count'] as const
type Agg = (typeof AGGS)[number]

/** Counters are exported as cumulative totals, so the latest (max) value in a bucket is the meaningful one. */
const defaultAgg = (type: MetricName['type']): Agg => (type === 'Counter' ? 'Max' : 'Avg')

/** Human-readable values: bytes as KiB/MiB/GiB, seconds as ms/s, everything else compact (1.2K, 3.4M). */
export function fmtValue(n: number, unit?: string | null): string {
  const abs = Math.abs(n)
  if (unit === 'By') {
    const units = ['B', 'KiB', 'MiB', 'GiB', 'TiB']
    let i = 0
    let v = n
    while (Math.abs(v) >= 1024 && i < units.length - 1) {
      v /= 1024
      i++
    }
    return `${Number(v.toPrecision(3))} ${units[i]}`
  }
  if (unit === 's') return abs >= 1 ? `${Number(n.toPrecision(3))} s` : `${Number((n * 1000).toPrecision(3))} ms`
  if (unit === 'ms') return `${Number(n.toPrecision(3))} ms`
  return abs >= 1000 ? new Intl.NumberFormat('en', { notation: 'compact', maximumFractionDigits: 1 }).format(n) : Number(n.toPrecision(3)).toString()
}

export default function MetricsPage() {
  const apps = useApplications()
  const [params, set] = useUrlParams()
  const appId = params.get('app') ?? ''
  const range = RANGES.find((r) => r.key === params.get('range') && r.key !== 'all')?.key ?? '1h'
  const [find, setFind] = useState('')

  const names = useQuery({
    queryKey: ['metric-names', appId],
    queryFn: async () => (await api.get<MetricName[]>('/metrics/names', { params: { applicationId: appId || undefined } })).data,
    meta: LIVE_HEAVY,
  })

  // The URL's metric if it exists here, else the first one (also covers an application switch).
  const selected = names.data?.find((m) => m.name === params.get('metric')) ?? names.data?.[0]
  const name = selected?.name ?? ''
  const agg: Agg = AGGS.find((a) => a === params.get('agg')) ?? (selected ? defaultAgg(selected.type) : 'Avg')
  const matches = (names.data ?? []).filter((m) => m.name === name || m.name.toLowerCase().includes(find.trim().toLowerCase()))

  const series = useQuery({
    queryKey: ['metric-series', { name, appId, range, agg }],
    enabled: !!name,
    meta: LIVE,
    queryFn: async () => {
      const ms = RANGES.find((r) => r.key === range)!.ms
      const to = new Date()
      return (
        await api.get<MetricSeries>('/metrics/query', {
          params: { name, applicationId: appId || undefined, agg, from: new Date(to.getTime() - ms).toISOString(), to: to.toISOString() },
        })
      ).data
    },
  })

  const data = useMemo(() => (series.data?.points ?? []).map((p) => ({ t: new Date(p.time).getTime(), v: p.value })), [series.data])
  const stats = data.length
    ? {
        latest: data[data.length - 1].v,
        min: Math.min(...data.map((d) => d.v)),
        max: Math.max(...data.map((d) => d.v)),
        mean: data.reduce((n, d) => n + d.v, 0) / data.length,
      }
    : null
  const span = RANGES.find((r) => r.key === range)!.ms
  const fmtTime = (t: number) =>
    new Date(t).toLocaleTimeString(
      [],
      span > 24 * 3600_000 ? { month: 'short', day: 'numeric', hour: '2-digit' } : span <= 3600_000 ? { hour: '2-digit', minute: '2-digit', second: '2-digit' } : { hour: '2-digit', minute: '2-digit' },
    )

  function downloadCsv() {
    const csv = ['time,value', ...data.map((d) => `${new Date(d.t).toISOString()},${d.v}`)].join('\n')
    const url = URL.createObjectURL(new Blob([csv], { type: 'text/csv' }))
    const a = document.createElement('a')
    a.href = url
    a.download = `${name.replace(/[^\w.-]+/g, '_')}-${agg}-${range}.csv`
    a.click()
    URL.revokeObjectURL(url)
  }

  return (
    <>
      <PageHeader
        title="Metrics Explorer"
        subtitle="Metrics received over OpenTelemetry (OTLP)"
        actions={
          name ? (
            <>
              <Button disabled={!data.length} onClick={downloadCsv}>
                <Download className="h-3.5 w-3.5" /> CSV
              </Button>
              <Link to="/alerts">
                <Button>
                  <Bell className="h-3.5 w-3.5" /> Alert rules
                </Button>
              </Link>
            </>
          ) : null
        }
      />
      <Card className="mb-3 grid grid-cols-[minmax(0,1fr)] gap-2 p-2.5 sm:grid-cols-2 lg:grid-cols-[14rem_minmax(0,1fr)_auto_auto_auto]">
        <div className="relative">
          <Search className="pointer-events-none absolute left-2 top-2 h-4 w-4 text-muted" aria-hidden />
          <input
            aria-label="Find a metric"
            value={find}
            onChange={(e) => setFind(e.target.value)}
            placeholder={`Find in ${names.data?.length ?? 0} metrics…`}
            className="h-8 w-full rounded-md border border-line bg-panel pl-8 pr-2 text-[13px] placeholder:text-muted/60"
          />
        </div>
        <select aria-label="Metric" className={`${selectClass} w-full min-w-0`} value={name} onChange={(e) => set({ metric: e.target.value, agg: '' })}>
          {!names.data?.length && <option value="">No metrics yet</option>}
          {matches.map((m) => (
            <option key={m.name} value={m.name}>
              {m.name}
            </option>
          ))}
        </select>
        <select aria-label="Aggregation" className={selectClass} value={agg} onChange={(e) => set({ agg: e.target.value })}>
          {AGGS.map((a) => (
            <option key={a}>{a}</option>
          ))}
        </select>
        <select aria-label="Application" className={selectClass} value={appId} onChange={(e) => set({ app: e.target.value })}>
          <option value="">All applications</option>
          {apps.data?.map((a) => (
            <option key={a.id} value={a.id}>
              {a.name} ({a.environment})
            </option>
          ))}
        </select>
        <select aria-label="Time range" className={selectClass} value={range} onChange={(e) => set({ range: e.target.value })}>
          {RANGES.filter((r) => r.key !== 'all').map((r) => (
            <option key={r.key} value={r.key}>
              {r.label}
            </option>
          ))}
        </select>
      </Card>

      {stats && (
        <div className="mb-3 grid grid-cols-2 gap-3 lg:grid-cols-4">
          <StatTile label="Latest" value={fmtValue(stats.latest, selected?.unit)} />
          <StatTile label="Lowest point" value={fmtValue(stats.min, selected?.unit)} />
          <StatTile label="Mean of points" value={fmtValue(stats.mean, selected?.unit)} />
          <StatTile label="Highest point" value={fmtValue(stats.max, selected?.unit)} />
        </div>
      )}

      <Card className="p-3 sm:p-4">
        {names.isLoading ? (
          <Skeleton className="h-72 w-full" />
        ) : names.error ? (
          <ErrorState message={errorMessage(names.error)} onRetry={() => void names.refetch()} />
        ) : !names.data?.length ? (
          <EmptyState title="No metrics yet" hint="Export metrics with an OpenTelemetry SDK or Collector (http/protobuf) using your API key. The first points appear within a minute or two." />
        ) : series.isLoading ? (
          <Skeleton className="h-72 w-full" />
        ) : series.error ? (
          <ErrorState message={errorMessage(series.error)} onRetry={() => void series.refetch()} />
        ) : !data.length ? (
          <EmptyState title="No data in this time range" hint="Try a longer range." />
        ) : (
          <>
            <div className="mb-2 flex flex-wrap items-center gap-1.5 text-xs text-muted">
              <span>
                {agg} of <span className="break-all font-mono text-fg">{name}</span> · {series.data!.bucketSeconds}s buckets
              </span>
              {selected && <Badge>{selected.type}</Badge>}
              {selected?.unit && selected.unit !== '1' && <Badge>{selected.unit}</Badge>}
            </div>
            <div className="h-64 sm:h-80" role="img" aria-label={`Line chart of ${name}`}>
              <ResponsiveContainer width="100%" height="100%">
                <AreaChart data={data} margin={{ top: 5, right: 12, bottom: 0, left: 0 }}>
                  <CartesianGrid stroke="var(--line)" vertical={false} />
                  <XAxis dataKey="t" type="number" scale="time" domain={['dataMin', 'dataMax']} tickFormatter={fmtTime} stroke="var(--muted)" fontSize={11} tickLine={false} minTickGap={24} />
                  <YAxis stroke="var(--muted)" fontSize={11} tickLine={false} axisLine={false} width={64} domain={['auto', 'auto']} tickFormatter={(v) => fmtValue(Number(v), selected?.unit)} />
                  <Tooltip
                    contentStyle={{ background: 'var(--panel)', border: '1px solid var(--line)', borderRadius: 6, fontSize: 12 }}
                    labelFormatter={(t) => new Date(Number(t)).toLocaleString()}
                    formatter={(v) => [fmtValue(Number(v), selected?.unit), agg]}
                  />
                  <Area type="monotone" dataKey="v" stroke="var(--accent)" strokeWidth={2} fill="var(--accent)" fillOpacity={0.12} dot={data.length < 40} isAnimationActive={false} />
                </AreaChart>
              </ResponsiveContainer>
            </div>
          </>
        )}
      </Card>
    </>
  )
}
