import { keepPreviousData, useQuery } from '@tanstack/react-query'
import clsx from 'clsx'
import { ChevronLeft, ChevronRight, Download, Radio, Search, SlidersHorizontal, X } from 'lucide-react'
import { useEffect, useMemo, useState } from 'react'
import { Link } from 'react-router-dom'
import { DataTable } from '../components/DataTable'
import { Badge, Button, Card, CopyButton, PageHeader, Tabs, selectClass } from '../components/ui'
import { api, downloadFile, errorMessage } from '../lib/api'
import { LIVE } from '../lib/live'
import { LOG_LEVELS, type LogEntry, type LogFacets, type LogSeverity, type Paged } from '../lib/types'
import { useTextParam, useUrlParams } from '../lib/url'
import { toast } from '../store/ui'
import { useApplications } from './ApplicationPages'
import { LogAnalytics } from './LogAnalytics'

export const RANGES = [
  { key: '15m', label: 'Last 15 minutes', ms: 15 * 60_000 },
  { key: '1h', label: 'Last hour', ms: 60 * 60_000 },
  { key: '6h', label: 'Last 6 hours', ms: 6 * 60 * 60_000 },
  { key: '24h', label: 'Last 24 hours', ms: 24 * 60 * 60_000 },
  { key: '7d', label: 'Last 7 days', ms: 7 * 24 * 60 * 60_000 },
  { key: '30d', label: 'Last 30 days', ms: 30 * 24 * 60 * 60_000 },
  { key: 'all', label: 'All time', ms: 0 },
] as const

const PAGE_SIZE = 50

export const levelTone = (l: LogSeverity) =>
  l === 'Critical' ? 'purple' : l === 'Error' ? 'red' : l === 'Warning' ? 'amber' : l === 'Information' ? 'blue' : 'neutral'

/** Everything the filter bar controls. The same filters drive the list, the analytics and the export. */
export interface LogFilters {
  appId: string
  levels: string
  search: string
  service: string
  environment: string
  host: string
  traceId: string
  range: string
  customFrom: string
  customTo: string
}

/** API query parameters for the filters. Relative ranges are resolved at call time, so call this inside a query function. */
export function filterParams(f: LogFilters, opts: { analytics?: boolean } = {}): Record<string, string | undefined> {
  let from: string | undefined
  let to: string | undefined
  if (f.range === 'custom') {
    from = f.customFrom ? new Date(f.customFrom).toISOString() : undefined
    to = f.customTo ? new Date(f.customTo).toISOString() : undefined
  } else {
    // Analytics needs a window to place its buckets, so "all time" means the last 30 days there.
    const ms = RANGES.find((r) => r.key === f.range)?.ms || (opts.analytics ? 30 * 24 * 3600_000 : 0)
    from = ms ? new Date(Date.now() - ms).toISOString() : undefined
  }
  return {
    applicationId: f.appId || undefined,
    levels: f.levels || undefined,
    search: f.search || undefined,
    service: f.service || undefined,
    environment: f.environment || undefined,
    host: f.host || undefined,
    traceId: f.traceId || undefined,
    from,
    to,
  }
}

export default function LogsPage() {
  const [params, set] = useUrlParams()
  const apps = useApplications()
  const appId = params.get('app') ?? ''
  const levels = new Set(LOG_LEVELS.filter((l) => params.get('levels')?.split(',').includes(l)))
  const traceId = params.get('traceId') ?? ''
  const view: 'logs' | 'analytics' = params.get('view') === 'analytics' ? 'analytics' : 'logs'
  const searchText = useTextParam('search')
  const search = searchText.value
  const range = params.get('range') === 'custom' ? 'custom' : (RANGES.find((r) => r.key === params.get('range'))?.key ?? '24h')
  const customFrom = params.get('from') ?? ''
  const customTo = params.get('to') ?? ''
  const service = params.get('service') ?? ''
  const environment = params.get('environment') ?? ''
  const host = params.get('host') ?? ''
  const [showFilters, setShowFilters] = useState(false)
  const [exporting, setExporting] = useState(false)
  const [live, setLive] = useState(false)
  const [page, setPage] = useState(1)
  const [selected, setSelected] = useState<LogEntry | null>(null)

  // Any filter change returns to the first page.
  const levelsParam = [...levels].join(',')
  useEffect(() => setPage(1), [appId, levelsParam, search, range, customFrom, customTo, service, environment, host, traceId])

  const appNames = useMemo(() => new Map((apps.data ?? []).map((a) => [a.id, a.name])), [apps.data])
  const filters: LogFilters = { appId, levels: levelsParam, search, service, environment, host, traceId, range, customFrom, customTo }
  /** How many filters are narrowing the list (the search box and time range are always visible). */
  const active = [appId, levelsParam, service, environment, host, traceId].filter(Boolean).length
  const clear = () => {
    searchText.setInput('')
    set({ app: '', levels: '', search: '', service: '', environment: '', host: '', traceId: '', range: '', from: '', to: '' })
  }

  const facets = useQuery({
    queryKey: ['log-facets', appId],
    queryFn: async () => (await api.get<LogFacets>('/logs/facets', { params: { applicationId: appId || undefined } })).data,
    staleTime: 60_000,
  })

  async function exportLogs(format: 'csv' | 'ndjson') {
    setExporting(true)
    try {
      const r = await downloadFile('/logs/export', { ...filterParams(filters), format })
      if (r.truncated) toast.error(`Exported the newest ${r.maxRows?.toLocaleString() ?? 'maximum'} rows only. Narrow the filters to export the rest.`)
      else toast.success(`Exported ${r.filename}`)
    } catch (e) {
      toast.error(errorMessage(e))
    } finally {
      setExporting(false)
    }
  }

  const { data, isLoading, isFetching, error, refetch } = useQuery({
    queryKey: ['logs', filters, page],
    enabled: view === 'logs',
    queryFn: async () => {
      const { data } = await api.get<Paged<LogEntry>>('/logs', { params: { ...filterParams(filters), page, pageSize: PAGE_SIZE } })
      return data
    },
    placeholderData: keepPreviousData,
    // Live tail: poll every 3s, always showing the newest page.
    refetchInterval: live ? 3000 : false,
    meta: page === 1 && !live ? LIVE : undefined,
  })

  const toggleLevel = (l: LogSeverity) => set({ levels: LOG_LEVELS.filter((x) => (x === l ? !levels.has(x) : levels.has(x))).join(',') })

  const totalPages = data ? Math.max(1, Math.ceil(data.total / PAGE_SIZE)) : 1
  const first = data && data.total > 0 ? (page - 1) * PAGE_SIZE + 1 : 0
  const last = data ? Math.min(page * PAGE_SIZE, data.total) : 0

  return (
    <>
      <PageHeader
        title="Log Explorer"
        subtitle="Search logs sent by your applications"
        actions={
          <>
            <Button variant="secondary" loading={exporting} onClick={() => void exportLogs('csv')} title="Download the logs matching the current filters">
              <Download className="h-3.5 w-3.5" /> Export CSV
            </Button>
            <Button variant="ghost" disabled={exporting} onClick={() => void exportLogs('ndjson')} title="One JSON object per line">
              NDJSON
            </Button>
            {view === 'logs' && (
              <Button
                variant={live ? 'primary' : 'secondary'}
                aria-pressed={live}
                onClick={() => {
                  setLive((v) => !v)
                  setPage(1)
                }}
              >
                <Radio className={clsx('h-3.5 w-3.5', live && 'animate-pulse')} /> Live tail
              </Button>
            )}
          </>
        }
      />

      <Tabs
        tabs={[{ key: 'logs', label: 'Explorer' }, { key: 'analytics', label: 'Analytics' }] as const}
        value={view}
        onChange={(v) => set({ view: v === 'logs' ? '' : v })}
        className="mb-3"
      />

      <Card className="mb-3 flex flex-wrap items-center gap-2 p-2.5">
        <div className="relative w-full min-w-0 sm:w-auto sm:min-w-56 sm:flex-1">
          <Search className="pointer-events-none absolute left-2 top-2 h-4 w-4 text-muted" aria-hidden />
          <input
            aria-label="Search logs"
            value={searchText.input}
            onChange={(e) => searchText.setInput(e.target.value)}
            placeholder="Search message, exception or trace ID…"
            className="h-8 w-full rounded-md border border-line bg-panel pl-8 pr-2 text-[13px] placeholder:text-muted/60"
          />
        </div>
        <Button className="order-last ml-auto sm:hidden" aria-expanded={showFilters} onClick={() => setShowFilters((v) => !v)}>
          <SlidersHorizontal className="h-3.5 w-3.5" /> Filters{active > 0 && ` (${active})`}
        </Button>
        <select aria-label="Time range" className={selectClass} value={range} onChange={(e) => set({ range: e.target.value })}>
          {RANGES.map((r) => (
            <option key={r.key} value={r.key}>
              {r.label}
            </option>
          ))}
          <option value="custom">Custom range…</option>
        </select>
        {range === 'custom' && (
          <>
            <input type="datetime-local" aria-label="From" className={selectClass} value={customFrom} max={customTo || undefined} onChange={(e) => set({ from: e.target.value })} />
            <input type="datetime-local" aria-label="To" className={selectClass} value={customTo} min={customFrom || undefined} onChange={(e) => set({ to: e.target.value })} />
          </>
        )}
        <div className={clsx('order-last w-full flex-wrap items-center gap-2 sm:order-none sm:flex sm:w-auto', showFilters ? 'flex' : 'hidden')}>
        <select aria-label="Application" className={selectClass} value={appId} onChange={(e) => set({ app: e.target.value })}>
          <option value="">All applications</option>
          {apps.data?.map((a) => (
            <option key={a.id} value={a.id}>
              {a.name} ({a.environment})
            </option>
          ))}
        </select>
        {([
          ['Service', 'service', service, facets.data?.services],
          ['Environment', 'environment', environment, facets.data?.environments],
          ['Host', 'host', host, facets.data?.hosts],
        ] as const).map(([label, key, value, options]) =>
          options?.length || value ? (
            <select key={label} aria-label={label} className={selectClass} value={value} onChange={(e) => set({ [key]: e.target.value })}>
              <option value="">All {label.toLowerCase()}s</option>
              {value && !options?.includes(value) && <option value={value}>{value}</option>}
              {options?.map((o) => (
                <option key={o} value={o}>
                  {o}
                </option>
              ))}
            </select>
          ) : null,
        )}
        <div className="flex flex-wrap gap-1" role="group" aria-label="Log levels">
          {LOG_LEVELS.map((l) => (
            <button
              key={l}
              onClick={() => toggleLevel(l)}
              aria-pressed={levels.has(l)}
              className={clsx(
                'h-8 rounded-md border px-2 text-xs',
                levels.has(l) ? 'border-accent bg-accent/15 text-accent' : 'border-line text-muted hover:bg-panel2 hover:text-fg',
              )}
            >
              {l === 'Information' ? 'Info' : l}
            </button>
          ))}
        </div>
        {traceId && (
          <span className="flex h-8 items-center gap-1 rounded-md border border-accent bg-accent/15 pl-2 pr-1 font-mono text-xs text-accent">
            trace {traceId.slice(0, 8)}…
            <button aria-label="Clear trace filter" onClick={() => set({ traceId: '' })} className="rounded p-0.5 hover:bg-accent/20">
              <X className="h-3.5 w-3.5" />
            </button>
          </span>
        )}
        {(active > 0 || search) && (
          <button onClick={clear} className="inline-flex items-center gap-1 text-xs text-accent hover:underline">
            <X className="h-3 w-3" /> Clear
          </button>
        )}
        </div>
      </Card>

      {view === 'analytics' ? (
        <LogAnalytics
          filters={filters}
          onPickSearch={(text) => {
            searchText.setInput(text)
            set({ view: '', search: text.trim() })
          }}
          onPickService={(s) => {
            set({ service: s, view: '' })
          }}
        />
      ) : (

      <Card>
        <DataTable
          q={{ data: data?.items, isLoading, error, refetch }}
          rowKey={(l) => String(l.id)}
          onRow={setSelected}
          rowClass={(l) => (l.level === 'Error' || l.level === 'Critical' ? 'border-l-2 border-l-red-500' : undefined)}
          empty={{
            title: 'No logs match',
            hint: search || active || range !== 'all' ? 'Try widening the time range or clearing filters.' : 'Logs appear here as soon as an application sends them with its API key.',
          }}
          cols={[
            { header: 'Time', width: '13rem', cell: (l) => <span className="whitespace-nowrap font-mono text-muted">{new Date(l.timestamp).toLocaleString()}</span> },
            { header: 'Level', width: '6.5rem', cell: (l) => <Badge tone={levelTone(l.level)}>{l.level}</Badge> },
            { header: 'Application', width: '9rem', cell: (l) => appNames.get(l.applicationId) ?? '—' },
            { header: 'Service', width: '8rem', cell: (l) => l.service ?? '—' },
            { header: 'Host', width: '8rem', card: 'hide', cell: (l) => <span className="text-muted">{l.host ?? '—'}</span> },
            // Rendered as text by React: log content can never inject markup.
            { header: 'Message', card: 'title', cell: (l) => <span className="line-clamp-3 font-mono lg:line-clamp-1">{l.message}</span> },
          ]}
        />
        {!!data?.items.length && (
          <div className="flex flex-wrap items-center justify-between gap-2 border-t border-line px-3 py-2 text-xs text-muted">
            <span>
              {first.toLocaleString()}–{last.toLocaleString()} of {data.total.toLocaleString()}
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
      )}

      {selected && (
        <LogDrawer
          log={selected}
          appName={appNames.get(selected.applicationId)}
          onClose={() => setSelected(null)}
          onFilter={(key, value) => {
            set({ [key]: value, view: '' })
            setSelected(null)
          }}
        />
      )}
    </>
  )
}

function LogDrawer({ log, appName, onClose, onFilter }: { log: LogEntry; appName?: string; onClose: () => void; onFilter: (key: 'service' | 'host', value: string) => void }) {
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === 'Escape' && onClose()
    document.addEventListener('keydown', onKey)
    return () => document.removeEventListener('keydown', onKey)
  }, [onClose])

  const rows: [string, string | null | undefined][] = [
    ['Time', new Date(log.timestamp).toISOString()],
    ['Application', appName],
    ['Environment', log.environment],
    ['Service', log.service],
    ['Host', log.host],
    ['Span ID', log.spanId],
  ]
  return (
    <aside role="dialog" aria-label="Log details" className="fixed inset-y-0 right-0 z-30 flex w-full max-w-xl flex-col border-l border-line bg-panel shadow-2xl">
      <div className="flex items-center justify-between border-b border-line px-4 py-3">
        <div className="flex items-center gap-2">
          <Badge tone={levelTone(log.level)}>{log.level}</Badge>
          <span className="text-sm font-semibold">Log details</span>
        </div>
        <button onClick={onClose} aria-label="Close details" className="text-muted hover:text-fg">
          <X className="h-4 w-4" />
        </button>
      </div>
      <div className="flex-1 space-y-4 overflow-auto p-4">
        <section>
          <div className="mb-1 flex items-center justify-between">
            <h3 className="text-xs font-medium text-muted">Message</h3>
            <CopyButton text={log.message} />
          </div>
          <pre className="whitespace-pre-wrap break-words rounded-md border border-line bg-bg p-3 font-mono text-xs">{log.message}</pre>
        </section>
        <dl className="grid grid-cols-[110px_1fr] gap-x-3 gap-y-1.5 text-xs">
          {rows
            .filter(([, v]) => v)
            .map(([k, v]) => (
              <div key={k} className="contents">
                <dt className="text-muted">{k}</dt>
                <dd className="break-all font-mono">{v}</dd>
              </div>
            ))}
        </dl>
        <div className="flex flex-wrap gap-2">
          <CopyButton text={JSON.stringify(log, null, 2)} label="Copy as JSON" />
          {log.service && <Button onClick={() => onFilter('service', log.service!)}>More from this service</Button>}
          {log.host && <Button onClick={() => onFilter('host', log.host!)}>More from this host</Button>}
        </div>
        {log.traceId && (
          <div className="flex flex-wrap gap-x-4 gap-y-1 text-xs">
            <Link to={`/traces/${log.traceId}`} className="text-accent hover:underline">
              View trace
            </Link>
            <Link to={`/logs?traceId=${log.traceId}&range=all`} className="text-accent hover:underline" onClick={onClose}>
              All logs in this trace
            </Link>
          </div>
        )}
        {(log.level === 'Error' || log.level === 'Critical' || log.exception) && (
          <Link to={`/apm?tab=errors${log.service ? `&service=${encodeURIComponent(log.service)}` : ''}`} className="inline-block text-xs text-accent hover:underline">
            See this error in APM error tracking
          </Link>
        )}
        {log.exception && (
          <section>
            <h3 className="mb-1 text-xs font-medium text-muted">Exception / stack trace</h3>
            <pre className="overflow-x-auto rounded-md border border-red-500/30 bg-red-500/5 p-3 font-mono text-xs leading-relaxed">{log.exception}</pre>
          </section>
        )}
        {log.properties && (
          <section>
            <h3 className="mb-1 text-xs font-medium text-muted">Properties</h3>
            <pre className="overflow-x-auto rounded-md border border-line bg-bg p-3 font-mono text-xs">{JSON.stringify(log.properties, null, 2)}</pre>
          </section>
        )}
      </div>
    </aside>
  )
}
