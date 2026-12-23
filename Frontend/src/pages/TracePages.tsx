import { keepPreviousData, useQuery } from '@tanstack/react-query'
import clsx from 'clsx'
import { AlertCircle, ArrowLeft, ChevronLeft, ChevronRight, Filter, RefreshCw, ScrollText, X } from 'lucide-react'
import { useEffect, useMemo, useRef, useState } from 'react'
import { Link, useLocation, useNavigate, useParams } from 'react-router-dom'
import { DataTable } from '../components/DataTable'
import { Badge, Button, Card, CopyButton, ErrorState, PageHeader, Skeleton, StatTile, selectClass, timeAgo } from '../components/ui'
import { api, errorMessage } from '../lib/api'
import type { Paged, Span, TraceDetail, TraceSummary } from '../lib/types'
import { useTextParam, useUrlParams } from '../lib/url'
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

// ------------------------------------------------------------------ list
export function TracesPage() {
  const navigate = useNavigate()
  const apps = useApplications()
  const [params, set] = useUrlParams()
  const appId = params.get('app') ?? ''
  const serviceText = useTextParam('service')
  const service = serviceText.value
  const traceIdText = useTextParam('traceId')
  const traceId = traceIdText.value
  const errorsOnly = params.get('errors') === '1'
  const minMs = MIN_DURATIONS.find((d) => String(d.ms) === params.get('min'))?.ms ?? 0
  const range = RANGES.find((r) => r.key === params.get('range'))?.key ?? '1h'
  const [page, setPage] = useState(1)
  useEffect(() => setPage(1), [appId, service, traceId, errorsOnly, minMs, range])
  const filtered = !!(appId || service || traceId || errorsOnly || minMs)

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
  const slowestOnPage = Math.max(1, ...(data?.items.map((t) => t.durationMs) ?? []))
  const failedOnPage = data?.items.filter((t) => t.hasError).length ?? 0

  return (
    <>
      <PageHeader
        title="Trace Explorer"
        subtitle="Search and inspect distributed traces received over OpenTelemetry."
        actions={
          <div className="hidden items-center gap-1.5 rounded-md border border-line bg-panel px-2.5 py-1.5 text-xs text-muted sm:flex">
            <span className="h-1.5 w-1.5 rounded-full bg-emerald-500" />
            <RefreshCw className="h-3 w-3" /> Live · 10s
          </div>
        }
      />
      <Card className="mb-4 overflow-hidden">
        <div className="flex items-center gap-2 border-b border-line px-4 py-2.5">
          <Filter className="h-4 w-4 text-muted" />
          <span className="text-xs font-medium">Trace filters</span>
          {filtered && (
            <button className="ml-auto inline-flex items-center gap-1 text-xs text-accent hover:underline" onClick={() => set({ app: '', service: '', traceId: '', errors: '', min: '' })}>
              <X className="h-3 w-3" /> Clear
            </button>
          )}
        </div>
        <div className="grid gap-3 p-3 md:grid-cols-2 xl:grid-cols-5">
          <label className="grid gap-1 text-[11px] font-medium uppercase tracking-wide text-muted xl:col-span-1">
            Trace ID
            <input
              aria-label="Trace ID"
              value={traceIdText.input}
              onChange={(e) => traceIdText.setInput(e.target.value)}
              placeholder="Trace ID"
              className="h-8 rounded-md border border-line bg-panel px-2.5 font-mono text-xs normal-case placeholder:font-sans placeholder:text-muted/60"
            />
          </label>
          <label className="grid gap-1 text-[11px] font-medium uppercase tracking-wide text-muted">
            Service
            <input
              aria-label="Service"
              value={serviceText.input}
              onChange={(e) => serviceText.setInput(e.target.value)}
              placeholder="Service name"
              className="h-8 rounded-md border border-line bg-panel px-2.5 text-[13px] normal-case placeholder:text-muted/60"
            />
          </label>
          <label className="grid gap-1 text-[11px] font-medium uppercase tracking-wide text-muted">
            Application
            <select aria-label="Application" className={`${selectClass} w-full normal-case`} value={appId} onChange={(e) => set({ app: e.target.value })}>
              <option value="">All applications</option>
              {apps.data?.map((a) => (
                <option key={a.id} value={a.id}>
                  {a.name} ({a.environment})
                </option>
              ))}
            </select>
          </label>
          <label className="grid gap-1 text-[11px] font-medium uppercase tracking-wide text-muted">
            Time range
            <select aria-label="Time range" className={`${selectClass} w-full normal-case`} value={range} onChange={(e) => set({ range: e.target.value })}>
              {RANGES.map((r) => (
                <option key={r.key} value={r.key}>
                  {r.label}
                </option>
              ))}
            </select>
          </label>
          <label className="grid gap-1 text-[11px] font-medium uppercase tracking-wide text-muted">
            Duration
            <select aria-label="Minimum duration" className={`${selectClass} w-full normal-case`} value={minMs} onChange={(e) => set({ min: e.target.value === '0' ? '' : e.target.value })}>
              {MIN_DURATIONS.map((d) => (
                <option key={d.ms} value={d.ms}>
                  {d.label}
                </option>
              ))}
            </select>
          </label>
          <button
            aria-pressed={errorsOnly}
            onClick={() => set({ errors: errorsOnly ? '' : '1' })}
            className={clsx('h-8 self-end rounded-md border px-3 text-xs md:col-start-1', errorsOnly ? 'border-red-500 bg-red-500/15 text-red-500' : 'border-line text-muted hover:bg-panel2 hover:text-fg')}
          >
            Errors only
          </button>
        </div>
      </Card>

      <Card>
        <DataTable
          q={{ data: data?.items, isLoading, error, refetch }}
          rowKey={(t) => t.traceId}
          onRow={(t) => navigate(`/traces/${t.traceId}`)}
          minWidth={900}
          empty={{
            title: 'No traces found',
            hint: filtered
              ? 'Try a longer time range or clear the filters.'
              : 'Point an OpenTelemetry exporter at this server with your API key: endpoint = your dSecure URL, header X-API-Key, protocol http/protobuf. See the API keys tab of an application.',
          }}
          cols={[
            { header: 'Started', width: '6rem', cell: (t) => <span className="text-muted" title={new Date(t.startTime).toLocaleString()}>{timeAgo(t.startTime)}</span> },
            { header: 'Root operation', card: 'title', cell: (t) => <span className="font-mono" title={t.rootName}>{t.rootName}</span> },
            { header: 'Service', width: '9rem', cell: (t) => t.service ?? '—' },
            { header: 'Application', width: '8rem', cell: (t) => <span className="text-muted">{appNames.get(t.applicationId) ?? '—'}</span> },
            {
              header: 'Duration',
              width: '10rem',
              sort: (t) => t.durationMs,
              cell: (t) => (
                <div className="flex items-center gap-2">
                  <span className="w-16 shrink-0 font-mono tabular-nums">{fmtMs(t.durationMs)}</span>
                  <span className="hidden h-1.5 flex-1 rounded bg-panel2 lg:block" aria-hidden>
                    <span className={clsx('block h-full rounded', t.hasError ? 'bg-red-500' : 'bg-accent')} style={{ width: `${(t.durationMs / slowestOnPage) * 100}%` }} />
                  </span>
                </div>
              ),
            },
            { header: 'Spans', width: '4.5rem', right: true, sort: (t) => t.spanCount, cell: (t) => t.spanCount },
            { header: 'Status', width: '5rem', cell: (t) => (t.hasError ? <Badge tone="red">Error</Badge> : <Badge tone="green">OK</Badge>) },
          ]}
        />
        {!!data?.items.length && (
          <div className="flex flex-wrap items-center justify-between gap-2 border-t border-line px-3 py-2 text-xs text-muted">
            <span>
              {data.total.toLocaleString()} traces{failedOnPage > 0 && <span className="text-red-500"> · {failedOnPage} failed on this page</span>}
              {isFetching && ' · refreshing…'}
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

/** Time each service spent itself: span duration minus its direct children (never below zero). Busiest first. */
export function selfTimeByService(spans: Span[]): { service: string; ms: number }[] {
  const childMs = new Map<string, number>()
  for (const s of spans) if (s.parentSpanId) childMs.set(s.parentSpanId, (childMs.get(s.parentSpanId) ?? 0) + s.durationMs)
  const totals = new Map<string, number>()
  for (const s of spans) {
    const service = s.service ?? 'unnamed'
    totals.set(service, (totals.get(service) ?? 0) + Math.max(0, s.durationMs - (childMs.get(s.spanId) ?? 0)))
  }
  return [...totals].map(([service, ms]) => ({ service, ms })).sort((a, b) => b.ms - a.ms)
}

const KIND: Record<number, string> = { 0: 'unspecified', 1: 'internal', 2: 'server', 3: 'client', 4: 'producer', 5: 'consumer' }

export function TraceDetailPage() {
  const { traceId = '' } = useParams()
  const [selected, setSelected] = useState<Span | null>(null)
  const details = useRef<HTMLDivElement>(null)
  const navigate = useNavigate()
  const fromApp = useLocation().key !== 'default'
  /** Selects a span and brings its details into view (they sit below the waterfall). */
  const open = (span: Span) => {
    setSelected(span)
    requestAnimationFrame(() => details.current?.scrollIntoView({ behavior: 'smooth', block: 'nearest' }))
  }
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

  const failed = view.rows.filter((r) => r.span.statusCode === 2).map((r) => r.span)
  const hasError = failed.length > 0
  const nextError = () => open(failed[(failed.findIndex((s) => s.spanId === selected?.spanId) + 1) % failed.length])
  const byService = selfTimeByService(data.spans)
  const selfTotal = byService.reduce((n, x) => n + x.ms, 0) || 1
  return (
    <>
      <Link
        to="/traces"
        onClick={(e) => {
          if (!fromApp) return
          e.preventDefault()
          navigate(-1) // keeps the filters the user came from
        }}
        className="mb-3 inline-flex items-center gap-1 text-xs text-muted hover:text-fg"
      >
        <ArrowLeft className="h-3 w-3" /> Back
      </Link>
      <PageHeader
        title={view.rows[0]?.span.name ?? 'Trace'}
        subtitle={`Trace ${data.traceId}`}
        actions={
          <>
            {hasError && (
              <Button variant="danger" onClick={nextError}>
                <AlertCircle className="h-3.5 w-3.5" /> {failed.length === 1 ? 'Show the error' : `Next error (${failed.length})`}
              </Button>
            )}
            <CopyButton text={data.traceId} label="Copy ID" />
            <Link to={`/logs?traceId=${data.traceId}&range=all`}>
              <Button>
                <ScrollText className="h-3.5 w-3.5" /> Related logs
              </Button>
            </Link>
          </>
        }
      />
      <div className="mb-3 grid grid-cols-2 gap-3 lg:grid-cols-4">
        <StatTile label="Status" value={hasError ? 'Error' : 'OK'} tone={hasError ? 'text-red-500' : 'text-emerald-500'} hint={hasError ? `${failed.length} failed span${failed.length === 1 ? '' : 's'}` : undefined} />
        <StatTile label="Total duration" value={fmtMs(view.total)} />
        <StatTile label="Spans" value={data.spans.length} />
        <StatTile label="Services" value={byService.length} />
      </div>

      <Card className="mb-3 p-3">
        <h2 className="mb-2 text-[11px] uppercase tracking-wide text-muted">Where the time went (own time, without child calls)</h2>
        <ul className="space-y-1.5">
          {byService.slice(0, 6).map((x) => (
            <li key={x.service} className="grid grid-cols-[minmax(0,8rem)_1fr_auto] items-center gap-2 text-xs sm:grid-cols-[minmax(0,14rem)_1fr_auto]">
              <span className="truncate" title={x.service}>{x.service}</span>
              <span className="h-2 rounded bg-panel2" aria-hidden>
                <span className="block h-full rounded bg-accent" style={{ width: `${(x.ms / selfTotal) * 100}%` }} />
              </span>
              <span className="font-mono tabular-nums text-muted">{fmtMs(x.ms)} · {Math.round((x.ms / selfTotal) * 100)}%</span>
            </li>
          ))}
        </ul>
      </Card>

      <Card className="overflow-hidden">
        <div className="overflow-x-auto">
          <div className="sm:min-w-[680px]">
            <div className="flex border-b border-line px-3 py-2 text-[11px] uppercase tracking-wide text-muted">
              <div className="w-44 shrink-0 sm:w-72">Operation</div>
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
                    onClick={() => open(span)}
                    onKeyDown={(e) => e.key === 'Enter' && open(span)}
                    className={clsx('flex cursor-pointer items-center border-b border-line px-3 py-1.5 text-xs last:border-0 hover:bg-panel2', selected?.spanId === span.spanId && 'bg-panel2')}
                  >
                    <div className="flex w-44 shrink-0 items-center justify-between gap-2 pr-3 sm:w-72">
                      <span className="min-w-0 truncate" style={{ paddingLeft: Math.min(depth, 8) * 10 }}>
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
          </div>
        </div>
      </Card>

      <div ref={details}>
      {selected ? (
        <Card className="mt-3 p-4">
          <div className="mb-2 flex flex-wrap items-center gap-2">
            <h2 className="break-all font-mono text-sm font-semibold">{selected.name}</h2>
            <Badge>{KIND[selected.kind] ?? 'unspecified'}</Badge>
            {selected.statusCode === 2 && <Badge tone="red">Error</Badge>}
          </div>
          {selected.statusMessage && <p className="mb-2 text-xs text-red-500">{selected.statusMessage}</p>}
          <dl className="grid grid-cols-[minmax(0,7rem)_minmax(0,1fr)] gap-x-3 gap-y-1 text-xs sm:grid-cols-[minmax(0,14rem)_minmax(0,1fr)]">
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
      </div>
    </>
  )
}
