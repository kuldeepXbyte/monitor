import { keepPreviousData, useQuery } from '@tanstack/react-query'
import clsx from 'clsx'
import { ChevronLeft, ChevronRight, Radio, Search, X } from 'lucide-react'
import { useEffect, useMemo, useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { Badge, Button, Card, CopyButton, EmptyState, ErrorState, PageHeader, Skeleton, selectClass } from '../components/ui'
import { api, errorMessage } from '../lib/api'
import { LOG_LEVELS, type LogEntry, type LogSeverity, type Paged } from '../lib/types'
import { useApplications } from './ApplicationPages'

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

function useDebounced<T>(value: T, ms: number): T {
  const [v, setV] = useState(value)
  useEffect(() => {
    const t = setTimeout(() => setV(value), ms)
    return () => clearTimeout(t)
  }, [value, ms])
  return v
}

export default function LogsPage() {
  const [params, setParams] = useSearchParams()
  const apps = useApplications()
  const appId = params.get('app') ?? ''
  const [levels, setLevels] = useState<Set<LogSeverity>>(new Set())
  const [searchInput, setSearchInput] = useState(params.get('search') ?? '')
  const search = useDebounced(searchInput.trim(), 300)
  const [range, setRange] = useState<(typeof RANGES)[number]['key']>('24h')
  const [live, setLive] = useState(false)
  const [page, setPage] = useState(1)
  const [selected, setSelected] = useState<LogEntry | null>(null)

  // Any filter change returns to the first page.
  useEffect(() => setPage(1), [appId, levels, search, range])

  const appNames = useMemo(() => new Map((apps.data ?? []).map((a) => [a.id, a.name])), [apps.data])
  const levelsParam = [...levels].join(',')

  const { data, isLoading, isFetching, error, refetch } = useQuery({
    queryKey: ['logs', { appId, levelsParam, search, range, page }],
    queryFn: async () => {
      const ms = RANGES.find((r) => r.key === range)!.ms
      const { data } = await api.get<Paged<LogEntry>>('/logs', {
        params: {
          applicationId: appId || undefined,
          levels: levelsParam || undefined,
          search: search || undefined,
          from: ms ? new Date(Date.now() - ms).toISOString() : undefined,
          page,
          pageSize: PAGE_SIZE,
        },
      })
      return data
    },
    placeholderData: keepPreviousData,
    // Live tail: poll every 3s, always showing the newest page.
    refetchInterval: live ? 3000 : false,
  })

  const toggleLevel = (l: LogSeverity) =>
    setLevels((prev) => {
      const next = new Set(prev)
      if (next.has(l)) next.delete(l)
      else next.add(l)
      return next
    })

  const totalPages = data ? Math.max(1, Math.ceil(data.total / PAGE_SIZE)) : 1
  const first = data && data.total > 0 ? (page - 1) * PAGE_SIZE + 1 : 0
  const last = data ? Math.min(page * PAGE_SIZE, data.total) : 0

  return (
    <>
      <PageHeader
        title="Log Explorer"
        subtitle="Search logs sent by your applications"
        actions={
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
        }
      />

      <Card className="mb-3 flex flex-wrap items-center gap-2 p-2.5">
        <div className="relative min-w-56 flex-1">
          <Search className="pointer-events-none absolute left-2 top-2 h-4 w-4 text-muted" aria-hidden />
          <input
            aria-label="Search logs"
            value={searchInput}
            onChange={(e) => setSearchInput(e.target.value)}
            placeholder="Search message, exception or trace ID…"
            className="h-8 w-full rounded-md border border-line bg-panel pl-8 pr-2 text-[13px] placeholder:text-muted/60"
          />
        </div>
        <select
          aria-label="Application"
          className={selectClass}
          value={appId}
          onChange={(e) => {
            const next = new URLSearchParams(params)
            if (e.target.value) next.set('app', e.target.value)
            else next.delete('app')
            setParams(next, { replace: true })
          }}
        >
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
        <div className="flex gap-1" role="group" aria-label="Log levels">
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
      </Card>

      <Card>
        {isLoading ? (
          <div className="space-y-1.5 p-3">
            {Array.from({ length: 8 }).map((_, i) => (
              <Skeleton key={i} className="h-7 w-full" />
            ))}
          </div>
        ) : error ? (
          <ErrorState message={errorMessage(error)} onRetry={() => void refetch()} />
        ) : !data?.items.length ? (
          <EmptyState
            title="No logs match"
            hint={
              searchInput || levels.size || appId || range !== 'all'
                ? 'Try widening the time range or clearing filters.'
                : 'Logs appear here as soon as an application sends them with its API key.'
            }
          />
        ) : (
          <>
            <table className="w-full table-fixed text-left">
              <thead className="border-b border-line text-[11px] uppercase tracking-wide text-muted">
                <tr>
                  <th className="w-44 px-3 py-2 font-medium">Time</th>
                  <th className="w-24 px-3 py-2 font-medium">Level</th>
                  <th className="w-40 px-3 py-2 font-medium">Application</th>
                  <th className="w-32 px-3 py-2 font-medium">Host</th>
                  <th className="px-3 py-2 font-medium">Message</th>
                </tr>
              </thead>
              <tbody className="font-mono text-xs">
                {data.items.map((l) => (
                  <tr
                    key={l.id}
                    tabIndex={0}
                    onClick={() => setSelected(l)}
                    onKeyDown={(e) => (e.key === 'Enter' || e.key === ' ') && (e.preventDefault(), setSelected(l))}
                    className={clsx('cursor-pointer border-b border-line last:border-0 hover:bg-panel2', selected?.id === l.id && 'bg-panel2')}
                  >
                    <td className="whitespace-nowrap px-3 py-1.5 text-muted">{new Date(l.timestamp).toLocaleString()}</td>
                    <td className="px-3 py-1.5">
                      <Badge tone={levelTone(l.level)}>{l.level}</Badge>
                    </td>
                    <td className="truncate px-3 py-1.5 font-sans">{appNames.get(l.applicationId) ?? '—'}</td>
                    <td className="truncate px-3 py-1.5 text-muted">{l.host ?? '—'}</td>
                    {/* Rendered as text by React: log content can never inject markup. */}
                    <td className="truncate px-3 py-1.5">{l.message}</td>
                  </tr>
                ))}
              </tbody>
            </table>
            <div className="flex items-center justify-between border-t border-line px-3 py-2 text-xs text-muted">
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
          </>
        )}
      </Card>

      {selected && <LogDrawer log={selected} appName={appNames.get(selected.applicationId)} onClose={() => setSelected(null)} />}
    </>
  )
}

function LogDrawer({ log, appName, onClose }: { log: LogEntry; appName?: string; onClose: () => void }) {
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
        {log.traceId && (
          <Link to={`/traces/${log.traceId}`} className="inline-flex items-center gap-1 text-xs text-accent hover:underline">
            View trace {log.traceId}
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
