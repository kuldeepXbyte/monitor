import { useQuery } from '@tanstack/react-query'
import { useEffect, useMemo, useState } from 'react'
import { CartesianGrid, Line, LineChart, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts'
import { Badge, Card, EmptyState, ErrorState, PageHeader, Skeleton, selectClass } from '../components/ui'
import { api, errorMessage } from '../lib/api'
import type { MetricName, MetricSeries } from '../lib/types'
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
  const [appId, setAppId] = useState('')
  const [range, setRange] = useState<(typeof RANGES)[number]['key']>('1h')
  const [name, setName] = useState('')
  const [agg, setAgg] = useState<Agg>('Avg')

  const names = useQuery({
    queryKey: ['metric-names', appId],
    queryFn: async () => (await api.get<MetricName[]>('/metrics/names', { params: { applicationId: appId || undefined } })).data,
    refetchInterval: 30_000,
  })

  // Select the first metric automatically, and reset if the selected one disappears (e.g. app filter changed).
  useEffect(() => {
    if (!names.data) return
    if (!names.data.some((m) => m.name === name)) {
      const first = names.data[0]
      setName(first?.name ?? '')
      if (first) setAgg(defaultAgg(first.type))
    }
  }, [names.data, name])

  const selected = names.data?.find((m) => m.name === name)

  const series = useQuery({
    queryKey: ['metric-series', { name, appId, range, agg }],
    enabled: !!name,
    refetchInterval: 10_000,
    queryFn: async () => {
      const ms = RANGES.find((r) => r.key === range)?.ms || 24 * 3600_000
      const to = new Date()
      return (
        await api.get<MetricSeries>('/metrics/query', {
          params: { name, applicationId: appId || undefined, agg, from: new Date(to.getTime() - ms).toISOString(), to: to.toISOString() },
        })
      ).data
    },
  })

  const data = useMemo(() => (series.data?.points ?? []).map((p) => ({ t: new Date(p.time).getTime(), v: p.value })), [series.data])
  const longRange = (RANGES.find((r) => r.key === range)?.ms ?? 0) > 24 * 3600_000
  const shortRange = (RANGES.find((r) => r.key === range)?.ms ?? 0) <= 3600_000
  const fmtTime = (t: number) =>
    new Date(t).toLocaleTimeString([], longRange ? { month: 'short', day: 'numeric', hour: '2-digit' } : shortRange ? { hour: '2-digit', minute: '2-digit', second: '2-digit' } : { hour: '2-digit', minute: '2-digit' })

  return (
    <>
      <PageHeader title="Metrics Explorer" subtitle="Metrics received over OpenTelemetry (OTLP)" />
      <Card className="mb-3 flex flex-wrap items-center gap-2 p-2.5">
        <select aria-label="Metric" className={`${selectClass} min-w-64`} value={name} onChange={(e) => {
          setName(e.target.value)
          const m = names.data?.find((x) => x.name === e.target.value)
          if (m) setAgg(defaultAgg(m.type))
        }}>
          {!names.data?.length && <option value="">No metrics yet</option>}
          {names.data?.map((m) => (
            <option key={m.name} value={m.name}>
              {m.name}
            </option>
          ))}
        </select>
        <select aria-label="Aggregation" className={selectClass} value={agg} onChange={(e) => setAgg(e.target.value as Agg)}>
          {AGGS.map((a) => (
            <option key={a}>{a}</option>
          ))}
        </select>
        <select aria-label="Application" className={selectClass} value={appId} onChange={(e) => setAppId(e.target.value)}>
          <option value="">All applications</option>
          {apps.data?.map((a) => (
            <option key={a.id} value={a.id}>
              {a.name} ({a.environment})
            </option>
          ))}
        </select>
        <select aria-label="Time range" className={selectClass} value={range} onChange={(e) => setRange(e.target.value as typeof range)}>
          {RANGES.filter((r) => r.key !== 'all').map((r) => (
            <option key={r.key} value={r.key}>
              {r.label}
            </option>
          ))}
        </select>
        {selected && (
          <span className="ml-auto flex items-center gap-1.5 text-xs text-muted">
            <Badge>{selected.type}</Badge>
            {selected.unit && selected.unit !== '1' && <Badge>{selected.unit}</Badge>}
          </span>
        )}
      </Card>

      <Card className="p-4">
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
            <div className="mb-2 text-xs text-muted">
              {agg} of <span className="font-mono text-fg">{name}</span> · {series.data!.bucketSeconds}s buckets
            </div>
            <div className="h-72" role="img" aria-label={`Line chart of ${name}`}>
              <ResponsiveContainer width="100%" height="100%">
                <LineChart data={data} margin={{ top: 5, right: 12, bottom: 0, left: 0 }}>
                  <CartesianGrid stroke="var(--line)" vertical={false} />
                  <XAxis dataKey="t" type="number" scale="time" domain={['dataMin', 'dataMax']} tickFormatter={fmtTime} stroke="var(--muted)" fontSize={11} tickLine={false} />
                  <YAxis stroke="var(--muted)" fontSize={11} tickLine={false} axisLine={false} width={72} domain={['auto', 'auto']} tickFormatter={(v) => fmtValue(Number(v), selected?.unit)} />
                  <Tooltip
                    contentStyle={{ background: 'var(--panel)', border: '1px solid var(--line)', borderRadius: 6, fontSize: 12 }}
                    labelFormatter={(t) => new Date(Number(t)).toLocaleString()}
                    formatter={(v) => [fmtValue(Number(v), selected?.unit), agg]}
                  />
                  <Line type="monotone" dataKey="v" stroke="var(--accent)" strokeWidth={2} dot={data.length < 40} isAnimationActive={false} />
                </LineChart>
              </ResponsiveContainer>
            </div>
          </>
        )}
      </Card>
    </>
  )
}
