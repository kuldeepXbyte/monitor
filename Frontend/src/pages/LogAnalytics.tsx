import { useQuery } from '@tanstack/react-query'
import { Bar, BarChart, CartesianGrid, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts'
import { Badge, Card, EmptyState, ErrorState, Skeleton, timeAgo } from '../components/ui'
import { api, errorMessage } from '../lib/api'
import { LIVE_HEAVY } from '../lib/live'
import { LOG_LEVELS, type LogSeverity, type LogStats } from '../lib/types'
import { filterParams, levelTone, type LogFilters } from './LogsPage'

export const LEVEL_COLORS: Record<LogSeverity, string> = {
  Trace: '#94a3b8',
  Debug: '#64748b',
  Information: '#38bdf8',
  Warning: '#f59e0b',
  Error: '#ef4444',
  Critical: '#c026d3',
}

/** Flattens the API buckets into one row per bucket with a column per level (what the stacked chart needs). */
export function toChartRows(stats: Pick<LogStats, 'buckets'>): ({ t: number } & Partial<Record<LogSeverity, number>>)[] {
  return stats.buckets.map((b) => {
    const row: { t: number } & Partial<Record<LogSeverity, number>> = { t: new Date(b.time).getTime() }
    for (const l of b.levels) row[l.level] = l.count
    return row
  })
}

export function LogAnalytics({ filters, onPickSearch, onPickService }: {
  filters: LogFilters
  onPickSearch: (text: string) => void
  onPickService: (service: string) => void
}) {
  const q = useQuery({
    queryKey: ['log-stats', filters],
    queryFn: async () => (await api.get<LogStats>('/logs/stats', { params: filterParams(filters, { analytics: true }) })).data,
    meta: LIVE_HEAVY,
  })

  if (q.isLoading)
    return (
      <Card className="p-4">
        <Skeleton className="h-64 w-full" />
      </Card>
    )
  if (q.error) return <Card><ErrorState message={errorMessage(q.error)} onRetry={() => void q.refetch()} /></Card>
  const s = q.data!
  if (!s.total) return <Card><EmptyState title="No logs in this range" hint="Widen the time range or clear filters to see volume and error patterns." /></Card>

  const rows = toChartRows(s)
  const count = (l: LogSeverity) => s.levels.find((x) => x.level === l)?.count ?? 0
  const errors = count('Error') + count('Critical')
  const short = s.bucketSeconds < 86_400
  const fmtT = (t: number) => new Date(t).toLocaleString([], short ? { hour: '2-digit', minute: '2-digit' } : { month: 'short', day: 'numeric' })

  return (
    <div className="space-y-3">
      <Card className="flex flex-wrap gap-x-8 gap-y-2 p-4">
        <div>
          <div className="text-[11px] uppercase tracking-wide text-muted">Total</div>
          <div className="font-mono text-lg font-semibold tabular-nums">{s.total.toLocaleString()}</div>
        </div>
        <div>
          <div className="text-[11px] uppercase tracking-wide text-muted">Errors &amp; critical</div>
          <div className={`font-mono text-lg font-semibold tabular-nums ${errors ? 'text-red-500' : ''}`}>
            {errors.toLocaleString()} <span className="text-xs font-normal text-muted">({((errors / s.total) * 100).toFixed(1)}%)</span>
          </div>
        </div>
        {LOG_LEVELS.map((l) => (
          <div key={l}>
            <div className="text-[11px] uppercase tracking-wide text-muted">{l === 'Information' ? 'Info' : l}</div>
            <div className="font-mono text-lg tabular-nums">{count(l).toLocaleString()}</div>
          </div>
        ))}
      </Card>

      <Card className="p-4">
        <div className="mb-2 text-[11px] uppercase tracking-wide text-muted">Log volume by level · {s.bucketSeconds}s buckets</div>
        <div className="h-60" role="img" aria-label="Stacked bar chart of log volume by level">
          <ResponsiveContainer width="100%" height="100%">
            <BarChart data={rows} margin={{ top: 4, right: 8, bottom: 0, left: 0 }}>
              <CartesianGrid stroke="var(--line)" vertical={false} />
              <XAxis dataKey="t" type="number" scale="time" domain={['dataMin', 'dataMax']} tickFormatter={fmtT} stroke="var(--muted)" fontSize={10} tickLine={false} />
              <YAxis stroke="var(--muted)" fontSize={10} tickLine={false} axisLine={false} width={44} allowDecimals={false} />
              <Tooltip
                contentStyle={{ background: 'var(--panel)', border: '1px solid var(--line)', borderRadius: 6, fontSize: 12 }}
                labelFormatter={(t) => new Date(Number(t)).toLocaleString()}
                cursor={{ fill: 'var(--panel-2)' }}
              />
              {LOG_LEVELS.map((l) => (
                <Bar key={l} dataKey={l} stackId="lvl" fill={LEVEL_COLORS[l]} isAnimationActive={false} />
              ))}
            </BarChart>
          </ResponsiveContainer>
        </div>
      </Card>

      <div className="grid gap-3 lg:grid-cols-2">
        <Card>
          <div className="border-b border-line px-3 py-2 text-[11px] uppercase tracking-wide text-muted">Noisiest services</div>
          <table data-responsive className="w-full table-fixed text-left text-xs">
            <tbody>
              {s.services.map((x) => (
                <tr key={x.service} tabIndex={0} onClick={() => onPickService(x.service)} onKeyDown={(e) => e.key === 'Enter' && onPickService(x.service)} className="cursor-pointer border-b border-line last:border-0 hover:bg-panel2">
                  <td className="truncate px-3 py-2 font-medium">{x.service}</td>
                  <td className="w-24 px-3 py-2 text-right font-mono tabular-nums">{x.total.toLocaleString()}</td>
                  <td className="w-24 px-3 py-2 text-right font-mono tabular-nums">
                    <span className={x.errors ? 'text-red-500' : 'text-muted'}>{x.errors.toLocaleString()} err</span>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </Card>

        <Card>
          <div className="border-b border-line px-3 py-2 text-[11px] uppercase tracking-wide text-muted">
            Top warning &amp; error patterns{s.patternsSampled && ' (newest 5,000)'}
          </div>
          {!s.patterns.length ? (
            <p className="px-3 py-6 text-center text-xs text-muted">No warnings or errors in this range.</p>
          ) : (
            <table data-responsive className="w-full table-fixed text-left text-xs">
              <tbody>
                {s.patterns.map((p) => (
                  <tr key={`${p.pattern}|${p.service}`} tabIndex={0} title="Search for this message" onClick={() => onPickSearch(p.sample.split('\n')[0].slice(0, 100))} onKeyDown={(e) => e.key === 'Enter' && onPickSearch(p.sample.split('\n')[0].slice(0, 100))} className="cursor-pointer border-b border-line last:border-0 hover:bg-panel2">
                    <td className="w-24 px-3 py-2"><Badge tone={levelTone(p.level)}>{p.level}</Badge></td>
                    <td className="truncate px-3 py-2 font-mono" title={p.sample}>{p.pattern}<span className="font-sans text-muted"> · {p.service ?? 'unnamed'}</span></td>
                    <td className="w-16 px-3 py-2 text-right font-mono tabular-nums">{p.count.toLocaleString()}</td>
                    <td className="hidden w-20 px-3 py-2 text-right text-muted sm:table-cell">{timeAgo(p.lastSeen)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </Card>
      </div>
    </div>
  )
}
