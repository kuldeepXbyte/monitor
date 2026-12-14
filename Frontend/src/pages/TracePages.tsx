import { keepPreviousData, useQuery } from '@tanstack/react-query'
import clsx from 'clsx'
import { ArrowLeft, ChevronLeft, ChevronRight, ScrollText } from 'lucide-react'
import { useEffect, useMemo, useState } from 'react'
import { Link, useNavigate, useParams } from 'react-router-dom'
import { Badge, Button, Card, EmptyState, ErrorState, PageHeader, Skeleton, selectClass, timeAgo } from '../components/ui'
import { api, errorMessage } from '../lib/api'
import type { Paged, Span, TraceDetail, TraceSummary } from '../lib/types'
import { useApplications } from './ApplicationPages'
import { RANGES } from './LogsPage'

const PAGE_SIZE = 50
const MIN_DURATIONS = [
  { label: 'Any duration', ms: 0 },
  { label: '> 100 ms', ms: 100 },
  { label: '> 500 ms', ms: 500 },
  { label: '> 1 s', ms: 1000 },
]

export const fmtMs = (ms: number) => (ms >= 1000 ? `${(ms / 1000).toFixed(2)} s` : ms >= 1 ? `${ms.toFixed(1)} ms` : `${(ms * 1000).toFixed(0)} µs`)

function useDebounced<T>(value: T, ms: number): T {
  const [v, setV] = useState(value)
  useEffect(() => {
    const t = setTimeout(() => setV(value), ms)
    return () => clearTimeout(t)
  }, [value, ms])
  return v
}

// ------------------------------------------------------------------ list
export function TracesPage() {
  const navigate = useNavigate()
  const apps = useApplications()
  const [appId, setAppId] = useState('')
  const [serviceInput, setServiceInput] = useState('')
  const service = useDebounced(serviceInput.trim(), 300)
  const [traceIdInput, setTraceIdInput] = useState('')
  const traceId = useDebounced(traceIdInput.trim(), 300)
  const [errorsOnly, setErrorsOnly] = useState(false)
  const [minMs, setMinMs] = useState(0)
  const [range, setRange] = useState<(typeof RANGES)[number]['key']>('1h')
  const [page, setPage] = useState(1)
  useEffect(() => setPage(1), [appId, service, traceId, errorsOnly, minMs, range])

  const { data, isLoading, isFetching, error, refetch } = useQuery({
    queryKey: ['traces', { appId, service, traceId, errorsOnly, minMs, range, page }],
    queryFn: async () => {
      const ms = RANGES.find((r) => r.key === range)!.ms
      return (
        await api.get<Paged<TraceSummary>>('/traces', {
          params: {
            applicationId: appId || undefined,
            service: service || undefined,
            traceId: traceId || undefined,
            errorsOnly: errorsOnly || undefined,
            minDurationMs: minMs || undefined,
            from: ms ? new Date(Date.now() - ms).toISOString() : undefined,
            page,
            pageSize: PAGE_SIZE,
          },
        })
      ).data
    },
    placeholderData: keepPreviousData,
    refetchInterval: 10_000,
  })

  const appNames = useMemo(() => new Map((apps.data ?? []).map((a) => [a.id, a.name])), [apps.data])
  const totalPages = data ? Math.max(1, Math.ceil(data.total / PAGE_SIZE)) : 1

  return (
    <>
      <PageHeader title="Trace Explorer" subtitle="Distributed traces received over OpenTelemetry (OTLP)" />
      <Card className="mb-3 flex flex-wrap items-center gap-2 p-2.5">
        <input
          aria-label="Trace ID"
          value={traceIdInput}
          onChange={(e) => setTraceIdInput(e.target.value)}
          placeholder="Trace ID"
          className="h-8 w-64 rounded-md border border-line bg-panel px-2.5 font-mono text-xs placeholder:font-sans placeholder:text-muted/60"
        />
        <input
          aria-label="Service"
          value={serviceInput}
          onChange={(e) => setServiceInput(e.target.value)}
          placeholder="Service name"
          className="h-8 w-44 rounded-md border border-line bg-panel px-2.5 text-[13px] placeholder:text-muted/60"
        />
        <select aria-label="Application" className={selectClass} value={appId} onChange={(e) => setAppId(e.target.value)}>
          <option value="">All applications</option>
          {apps.data?.map((a) => (
            <option key={a.id} value={a.id}>
              {a.name} ({a.environment})
            </option>
          ))}
        </select>
        <select aria-label="Time range" className={selectClass} value={range} onChange={(e) => setRange(e.target.value as typeof range)}>
          {RANGES.map((r) => (
            <option key={r.key} value={r.key}>
              {r.label}
            </option>
          ))}
        </select>
        <select aria-label="Minimum duration" className={selectClass} value={minMs} onChange={(e) => setMinMs(Number(e.target.value))}>
          {MIN_DURATIONS.map((d) => (
            <option key={d.ms} value={d.ms}>
              {d.label}
            </option>
          ))}
        </select>
        <button
          aria-pressed={errorsOnly}
          onClick={() => setErrorsOnly((v) => !v)}
          className={clsx('h-8 rounded-md border px-2.5 text-xs', errorsOnly ? 'border-red-500 bg-red-500/15 text-red-500' : 'border-line text-muted hover:bg-panel2 hover:text-fg')}
        >
          Errors only
        </button>
      </Card>

      <Card>
        {isLoading ? (
          <div className="space-y-1.5 p-3">
            {Array.from({ length: 6 }).map((_, i) => (
              <Skeleton key={i} className="h-8 w-full" />
            ))}
          </div>
        ) : error ? (
          <ErrorState message={errorMessage(error)} onRetry={() => void refetch()} />
        ) : !data?.items.length ? (
          <EmptyState
            title="No traces found"
            hint="Point an OpenTelemetry exporter at this server with your API key: endpoint = your NexGuard URL, header X-API-Key, protocol http/protobuf. See the Integration tab of an application."
          />
        ) : (
          <>
            <table className="w-full table-fixed text-left">
              <thead className="border-b border-line text-[11px] uppercase tracking-wide text-muted">
                <tr>
                  <th className="w-40 px-3 py-2 font-medium">Started</th>
                  <th className="px-3 py-2 font-medium">Root operation</th>
                  <th className="w-40 px-3 py-2 font-medium">Service</th>
                  <th className="w-36 px-3 py-2 font-medium">Application</th>
                  <th className="w-24 px-3 py-2 text-right font-medium">Duration</th>
                  <th className="w-16 px-3 py-2 text-right font-medium">Spans</th>
                  <th className="w-20 px-3 py-2 font-medium">Status</th>
                </tr>
              </thead>
              <tbody className="text-xs">
                {data.items.map((t) => (
                  <tr
                    key={t.traceId}
                    tabIndex={0}
                    onClick={() => navigate(`/traces/${t.traceId}`)}
                    onKeyDown={(e) => e.key === 'Enter' && navigate(`/traces/${t.traceId}`)}
                    className="cursor-pointer border-b border-line last:border-0 hover:bg-panel2"
                  >
                    <td className="whitespace-nowrap px-3 py-2 text-muted">{timeAgo(t.startTime)}</td>
                    <td className="truncate px-3 py-2 font-mono">{t.rootName}</td>
                    <td className="truncate px-3 py-2">{t.service ?? '—'}</td>
                    <td className="truncate px-3 py-2 text-muted">{appNames.get(t.applicationId) ?? '—'}</td>
                    <td className="px-3 py-2 text-right font-mono tabular-nums">{fmtMs(t.durationMs)}</td>
                    <td className="px-3 py-2 text-right tabular-nums">{t.spanCount}</td>
                    <td className="px-3 py-2">{t.hasError ? <Badge tone="red">Error</Badge> : <Badge tone="green">OK</Badge>}</td>
                  </tr>
                ))}
              </tbody>
            </table>
            <div className="flex items-center justify-between border-t border-line px-3 py-2 text-xs text-muted">
              <span>
                {data.total.toLocaleString()} traces{isFetching && ' · refreshing…'}
              </span>
              <div className="flex items-center gap-1">
                <Button variant="ghost" aria-label="Previous page" disabled={page <= 1} onClick={() => setPage((p) => p - 1)}>
                  <ChevronLeft className="h-4 w-4" />
                </Button>
                <span>
                  Page {page} / {totalPages}
                </span>
                <Button variant="ghost" aria-label="Next page" disabled={page >= totalPages} onClick={() => setPage((p) => p + 1)}>
                  <ChevronRight className="h-4 w-4" />
                </Button>
              </div>
            </div>
          </>
        )}
      </Card>
    </>
  )
}

// ------------------------------------------------------------------ waterfall
export interface Row {
  span: Span
  depth: number
}

/** Depth-first span order (parents before children, siblings by start time). Orphans are treated as roots. */
export function buildRows(spans: Span[]): Row[] {
  const ids = new Set(spans.map((s) => s.spanId))
  const children = new Map<string, Span[]>()
  const roots: Span[] = []
  for (const s of spans) {
    if (s.parentSpanId && ids.has(s.parentSpanId)) {
      const list = children.get(s.parentSpanId) ?? []
      list.push(s)
      children.set(s.parentSpanId, list)
    } else roots.push(s)
  }
  const byStart = (a: Span, b: Span) => new Date(a.startTime).getTime() - new Date(b.startTime).getTime()
  const rows: Row[] = []
  const seen = new Set<string>()
  const walk = (s: Span, depth: number) => {
    if (seen.has(s.spanId)) return // guards against malformed cyclic data
    seen.add(s.spanId)
    rows.push({ span: s, depth })
    for (const c of (children.get(s.spanId) ?? []).sort(byStart)) walk(c, depth + 1)
  }
  for (const r of roots.sort(byStart)) walk(r, 0)
  return rows
}

const KIND: Record<number, string> = { 0: 'unspecified', 1: 'internal', 2: 'server', 3: 'client', 4: 'producer', 5: 'consumer' }

export function TraceDetailPage() {
  const { traceId = '' } = useParams()
  const [selected, setSelected] = useState<Span | null>(null)
  const { data, isLoading, error, refetch } = useQuery({
    queryKey: ['trace', traceId],
    queryFn: async () => (await api.get<TraceDetail>(`/traces/${traceId}`)).data,
    retry: false,
  })

  const view = useMemo(() => {
    if (!data) return null
    const rows = buildRows(data.spans)
    const t0 = Math.min(...data.spans.map((s) => new Date(s.startTime).getTime()))
    const end = Math.max(...data.spans.map((s) => new Date(s.startTime).getTime() + s.durationMs))
    return { rows, t0, total: Math.max(end - t0, 0.001) }
  }, [data])

  if (isLoading) return <Skeleton className="h-40 w-full" />
  if (error || !data || !view)
    return (
      <Card>
        <ErrorState message={(error as { response?: { status?: number } })?.response?.status === 404 ? 'Trace not found.' : errorMessage(error)} onRetry={() => void refetch()} />
      </Card>
    )

  const hasError = data.spans.some((s) => s.statusCode === 2)
  return (
    <>
      <Link to="/traces" className="mb-3 inline-flex items-center gap-1 text-xs text-muted hover:text-fg">
        <ArrowLeft className="h-3 w-3" /> Traces
      </Link>
      <PageHeader
        title={view.rows[0]?.span.name ?? 'Trace'}
        subtitle={`Trace ${data.traceId}`}
        actions={
          <Link to={`/logs?traceId=${data.traceId}`}>
            <Button>
              <ScrollText className="h-3.5 w-3.5" /> Related logs
            </Button>
          </Link>
        }
      />
      <div className="mb-3 flex flex-wrap items-center gap-2 text-xs">
        {hasError ? <Badge tone="red">Error</Badge> : <Badge tone="green">OK</Badge>}
        <span className="text-muted">Duration {fmtMs(view.total)}</span>
        <span className="text-muted">· {data.spans.length} spans</span>
        <span className="text-muted">· {new Set(data.spans.map((s) => s.service).filter(Boolean)).size} service(s)</span>
      </div>

      <Card className="overflow-hidden">
        <div className="flex border-b border-line px-3 py-1.5 text-[11px] uppercase tracking-wide text-muted">
          <div className="w-72 shrink-0">Operation</div>
          <div className="relative flex-1">
            <span>0</span>
            <span className="absolute right-0">{fmtMs(view.total)}</span>
          </div>
        </div>
        <div role="tree" aria-label="Span waterfall">
          {view.rows.map(({ span, depth }) => {
            const offset = ((new Date(span.startTime).getTime() - view.t0) / view.total) * 100
            const width = Math.max((span.durationMs / view.total) * 100, 0.4)
            const isErr = span.statusCode === 2
            return (
              <div
                key={span.spanId}
                role="treeitem"
                aria-selected={selected?.spanId === span.spanId}
                tabIndex={0}
                onClick={() => setSelected(span)}
                onKeyDown={(e) => e.key === 'Enter' && setSelected(span)}
                className={clsx('flex cursor-pointer items-center border-b border-line px-3 py-1 text-xs last:border-0 hover:bg-panel2', selected?.spanId === span.spanId && 'bg-panel2')}
              >
                <div className="flex w-72 shrink-0 items-center justify-between gap-2 pr-3">
                  <span className="min-w-0 truncate" style={{ paddingLeft: depth * 14 }}>
                    <span className={clsx('font-mono', isErr && 'text-red-500')}>{span.name}</span>
                    {span.service && <span className="ml-1.5 text-muted">{span.service}</span>}
                  </span>
                  <span className="shrink-0 font-mono text-[11px] tabular-nums text-muted">{fmtMs(span.durationMs)}</span>
                </div>
                <div className="relative h-5 flex-1">
                  <div
                    className={clsx('absolute top-1 h-3 rounded-sm', isErr ? 'bg-red-500' : span.kind === 3 ? 'bg-amber-500' : 'bg-accent')}
                    style={{ left: `${Math.min(offset, 99.6)}%`, width: `${Math.min(width, 100 - offset)}%` }}
                    title={`${span.name}: ${fmtMs(span.durationMs)}`}
                  />
                </div>
              </div>
            )
          })}
        </div>
      </Card>

      {selected ? (
        <Card className="mt-3 p-4">
          <div className="mb-2 flex items-center gap-2">
            <h2 className="font-mono text-sm font-semibold">{selected.name}</h2>
            <Badge>{KIND[selected.kind] ?? 'unspecified'}</Badge>
            {selected.statusCode === 2 && <Badge tone="red">Error</Badge>}
          </div>
          {selected.statusMessage && <p className="mb-2 text-xs text-red-500">{selected.statusMessage}</p>}
          <dl className="grid grid-cols-[120px_1fr] gap-x-3 gap-y-1 text-xs">
            <dt className="text-muted">Span ID</dt>
            <dd className="font-mono">{selected.spanId}</dd>
            <dt className="text-muted">Duration</dt>
            <dd className="font-mono">{fmtMs(selected.durationMs)}</dd>
            <dt className="text-muted">Service</dt>
            <dd>{selected.service ?? '—'}</dd>
            {Object.entries(selected.attributes ?? {}).map(([k, v]) => (
              <div key={k} className="contents">
                <dt className="break-all text-muted">{k}</dt>
                <dd className="break-all font-mono">{String(v)}</dd>
              </div>
            ))}
          </dl>
          {selected.events?.length ? (
            <div className="mt-3">
              <h3 className="mb-1 text-xs font-medium text-muted">Events</h3>
              {selected.events.map((e, i) => (
                <div key={i} className="mb-1 rounded-md border border-line bg-bg p-2 text-xs">
                  <span className="font-mono font-medium">{e.name}</span>
                  <pre className="mt-1 overflow-x-auto whitespace-pre-wrap font-mono text-[11px] text-muted">
                    {Object.entries(e.attributes ?? {}).map(([k, v]) => `${k}: ${v}`).join('\n')}
                  </pre>
                </div>
              ))}
            </div>
          ) : null}
        </Card>
      ) : (
        <p className="mt-3 text-xs text-muted">Select a span to see its attributes and events.</p>
      )}
    </>
  )
}
