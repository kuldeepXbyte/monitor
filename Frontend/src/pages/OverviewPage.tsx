import { useQuery } from '@tanstack/react-query'
import { Link } from 'react-router-dom'
import { Button, Card, ErrorState, PageHeader, Skeleton } from '../components/ui'
import { api, errorMessage } from '../lib/api'
import type { LogEntry, Paged } from '../lib/types'
import { useAuth } from '../store/auth'
import { HealthBadge, useApplications } from './ApplicationPages'
import { Badge, timeAgo } from '../components/ui'
import { levelTone } from './LogsPage'

function Stat({ label, value, loading }: { label: string; value: string | number; loading: boolean }) {
  return (
    <Card className="p-4">
      <div className="text-xs text-muted">{label}</div>
      {loading ? <Skeleton className="mt-2 h-7 w-12" /> : <div className="mt-1 text-2xl font-semibold tabular-nums">{value}</div>}
    </Card>
  )
}

export default function OverviewPage() {
  const user = useAuth((s) => s.user)
  const apps = useApplications()
  const since = () => new Date(Date.now() - 24 * 3600_000).toISOString()
  const errors = useQuery({
    queryKey: ['overview-errors'],
    refetchInterval: 15_000,
    queryFn: async () => (await api.get<Paged<LogEntry>>('/logs', { params: { levels: 'Error,Critical', from: since(), pageSize: 8 } })).data,
  })
  const total = useQuery({
    queryKey: ['overview-total'],
    refetchInterval: 15_000,
    queryFn: async () => (await api.get<Paged<LogEntry>>('/logs', { params: { from: since(), pageSize: 1 } })).data.total,
  })

  const list = apps.data ?? []
  const names = new Map(list.map((a) => [a.id, a.name]))

  return (
    <>
      <PageHeader title="Overview" subtitle={`Welcome back, ${user?.displayName}`} />
      <div className="mb-4 grid grid-cols-2 gap-3 lg:grid-cols-4">
        <Stat label="Applications" value={list.length} loading={apps.isLoading} />
        <Stat label="Receiving data" value={list.filter((a) => a.health === 'Healthy').length} loading={apps.isLoading} />
        <Stat label="Logs (24h)" value={(total.data ?? 0).toLocaleString()} loading={total.isLoading} />
        <Stat label="Errors (24h)" value={(errors.data?.total ?? 0).toLocaleString()} loading={errors.isLoading} />
      </div>

      <div className="grid grid-cols-1 gap-4 lg:grid-cols-2">
        <Card>
          <div className="flex items-center justify-between border-b border-line px-4 py-3">
            <h2 className="text-sm font-semibold">Applications</h2>
            <Link to="/applications">
              <Button variant="ghost">View all</Button>
            </Link>
          </div>
          {apps.error ? (
            <ErrorState message={errorMessage(apps.error)} onRetry={() => void apps.refetch()} />
          ) : list.length === 0 && !apps.isLoading ? (
            <p className="p-4 text-xs text-muted">
              No applications yet. <Link to="/applications" className="text-accent hover:underline">Register one</Link> to get started.
            </p>
          ) : (
            <ul>
              {list.slice(0, 8).map((a) => (
                <li key={a.id} className="flex items-center justify-between border-b border-line px-4 py-2 last:border-0">
                  <Link to={`/applications/${a.id}`} className="font-medium text-accent hover:underline">
                    {a.name}
                  </Link>
                  <HealthBadge health={a.health} />
                </li>
              ))}
            </ul>
          )}
        </Card>

        <Card>
          <div className="flex items-center justify-between border-b border-line px-4 py-3">
            <h2 className="text-sm font-semibold">Recent errors</h2>
            <Link to="/logs">
              <Button variant="ghost">Open logs</Button>
            </Link>
          </div>
          {errors.error ? (
            <ErrorState message={errorMessage(errors.error)} onRetry={() => void errors.refetch()} />
          ) : !errors.isLoading && !errors.data?.items.length ? (
            <p className="p-4 text-xs text-muted">No errors in the last 24 hours.</p>
          ) : (
            <ul>
              {errors.data?.items.map((l) => (
                <li key={l.id} className="flex flex-wrap items-center gap-x-3 gap-y-1 border-b border-line sm:flex-nowrap px-4 py-2 last:border-0">
                  <Badge tone={levelTone(l.level)}>{l.level}</Badge>
                  <span className="min-w-0 flex-1 truncate font-mono text-xs">{l.message}</span>
                  <span className="w-full shrink-0 text-xs text-muted sm:w-auto">{names.get(l.applicationId)} · {timeAgo(l.timestamp)}</span>
                </li>
              ))}
            </ul>
          )}
        </Card>
      </div>
    </>
  )
}
