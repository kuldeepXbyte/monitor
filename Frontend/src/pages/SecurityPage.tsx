import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import clsx from 'clsx'
import { Ban, ShieldAlert, ShieldCheck, Siren, Trash2 } from 'lucide-react'
import { useState } from 'react'
import { Link } from 'react-router-dom'
import { DataTable } from '../components/DataTable'
import { Badge, Button, Card, EmptyState, ErrorState, Field, PageHeader, selectClass, Skeleton, StatTile, Tabs, timeAgo } from '../components/ui'
import { api, errorMessage } from '../lib/api'
import { LIVE } from '../lib/live'
import type { Paged } from '../lib/types'
import { useUrlParams } from '../lib/url'
import { canWrite, useAuth } from '../store/auth'
import { toast } from '../store/ui'
import { useApplications } from './ApplicationPages'

type Severity = 'Info' | 'Low' | 'Medium' | 'High' | 'Critical'
type Status = 'Open' | 'Acknowledged' | 'Dismissed'
interface SecurityEvent {
  id: number; applicationId: string | null; category: string; severity: Severity; status: Status; title: string; evidence: string | null
  sourceIp: string | null; resource: string | null; traceId: string | null; count: number; firstSeen: string; lastSeen: string
}
interface Overview {
  open: number
  severities: { severity: Severity; events: number }[]
  categories: { category: string; events: number }[]
  topSources: { sourceIp: string; hits: number }[]
}
interface Indicators {
  own: { id: number; type: 'Ip' | 'ProcessName'; value: string; note: string | null; createdAt: string }[]
  feeds: { name: string; entries: number; updatedAt: string }[]
}

const CATEGORIES: Record<string, string> = {
  BruteForce: 'Brute force', SqlInjection: 'SQL injection', Xss: 'Cross-site scripting', MaliciousRequest: 'Malicious request',
  UnauthorizedAccess: 'Unauthorized access', PrivilegeEscalation: 'Privilege escalation', Malware: 'Malware', Ransomware: 'Ransomware',
  Vulnerability: 'Vulnerability', IpReputation: 'IP reputation', SuspiciousActivity: 'Suspicious activity',
}
const TONE = { Info: 'neutral', Low: 'blue', Medium: 'amber', High: 'red', Critical: 'purple' } as const
const RANGES = [['1', 'Last hour'], ['24', 'Last 24 hours'], ['168', 'Last 7 days'], ['720', 'Last 30 days'], ['2160', 'Last 90 days']]
const TABS = [{ key: 'events', label: 'Event timeline' }, { key: 'intel', label: 'Threat intelligence' }] as const

export default function SecurityPage() {
  const [params, set] = useUrlParams()
  const tab = params.get('tab') === 'intel' ? 'intel' : 'events'
  return (
    <>
      <PageHeader title="Security" subtitle="Threats detected in your logs, requests and hosts" />
      <Tabs tabs={TABS} value={tab} onChange={(t) => set({ tab: t === 'events' ? '' : t })} className="mb-4" />
      {tab === 'events' ? <Events /> : <ThreatIntel />}
    </>
  )
}

function Events() {
  const [params, set] = useUrlParams()
  const apps = useApplications().data ?? []
  const writer = canWrite(useAuth((s) => s.user))
  const client = useQueryClient()
  const [open, setOpen] = useState<number | null>(null)

  const hours = params.get('hours') ?? '24'
  const applicationId = params.get('app') || undefined
  const filters = {
    hours, applicationId,
    category: params.get('category') || undefined,
    severity: params.get('severity') || undefined,
    status: params.get('status') ?? 'Open',
    ip: params.get('ip') || undefined,
    page: Number(params.get('page')) || 1,
  }
  const overview = useQuery({
    queryKey: ['security-overview', hours, applicationId],
    queryFn: async () => (await api.get<Overview>('/security/overview', { params: { hours, applicationId } })).data,
    meta: LIVE,
  })
  const events = useQuery({
    queryKey: ['security-events', filters],
    queryFn: async () => (await api.get<Paged<SecurityEvent>>('/security/events', { params: { ...filters, status: filters.status || undefined } })).data,
    meta: filters.page === 1 ? LIVE : undefined,
  })
  const setStatus = useMutation({
    mutationFn: async (v: { id: number; status: Status }) => api.post(`/security/events/${v.id}/status`, { status: v.status }),
    onSuccess: () => {
      void client.invalidateQueries({ queryKey: ['security-events'] })
      void client.invalidateQueries({ queryKey: ['security-overview'] })
    },
    onError: (e) => toast.error(errorMessage(e)),
  })

  const o = overview.data
  const bySeverity = (s: Severity) => o?.severities.find((x) => x.severity === s)?.events ?? 0
  const filter = (key: string, value: string) => set({ [key]: value, page: '' })
  const select = (key: string, label: string, value: string, options: string[][]) => (
    <select aria-label={label} className={clsx(selectClass, 'min-w-0 max-w-full')} value={value} onChange={(e) => filter(key, e.target.value)}>
      {options.map(([v, text]) => <option key={v} value={v}>{text}</option>)}
    </select>
  )
  const total = events.data?.total ?? 0

  return (
    <div className="space-y-4">
      <div className="grid grid-cols-2 gap-3 lg:grid-cols-4">
        <StatTile label="Open events" icon={<ShieldAlert className="h-4 w-4" />} value={o ? o.open : <Skeleton className="h-7 w-12" />} />
        <StatTile label="Critical" icon={<Siren className="h-4 w-4" />} tone={bySeverity('Critical') ? 'text-violet-500' : undefined} value={o ? bySeverity('Critical') : '—'} />
        <StatTile label="High" icon={<Ban className="h-4 w-4" />} tone={bySeverity('High') ? 'text-red-500' : undefined} value={o ? bySeverity('High') : '—'} />
        <StatTile label="Medium and low" icon={<ShieldCheck className="h-4 w-4" />} value={o ? bySeverity('Medium') + bySeverity('Low') : '—'} />
      </div>
      {overview.error ? <ErrorState message={errorMessage(overview.error)} onRetry={() => void overview.refetch()} /> : null}

      {o && (o.categories.length > 0 || o.topSources.length > 0) && (
        <Card className="flex flex-wrap items-center gap-2 p-3">
          {o.categories.map((c) => (
            <button key={c.category} onClick={() => filter('category', c.category)} className="rounded-full border border-line px-3 py-1 text-xs hover:border-accent">
              {CATEGORIES[c.category] ?? c.category} <span className="font-semibold">{c.events}</span>
            </button>
          ))}
          {o.topSources.length > 0 && <span className="ml-2 text-xs text-muted">Top sources:</span>}
          {o.topSources.map((s) => (
            <button key={s.sourceIp} onClick={() => filter('ip', s.sourceIp)} className="rounded-full border border-line px-3 py-1 font-mono text-xs hover:border-accent">
              {s.sourceIp}
            </button>
          ))}
        </Card>
      )}

      <Card className="overflow-hidden">
        <div className="flex flex-wrap gap-2 border-b border-line p-3">
          {select('hours', 'Time range', hours, RANGES)}
          {select('app', 'Application', applicationId ?? '', [['', 'All applications'], ...apps.map((a) => [a.id, a.name])])}
          {select('category', 'Category', filters.category ?? '', [['', 'All categories'], ...Object.entries(CATEGORIES)])}
          {select('severity', 'Severity', filters.severity ?? '', [['', 'Low and above'], ...['Critical', 'High', 'Medium', 'Low', 'Info'].map((s) => [s, s])])}
          <select aria-label="Status" className={selectClass} value={filters.status} onChange={(e) => set({ status: e.target.value || 'all', page: '' })}>
            {['Open', 'Acknowledged', 'Dismissed'].map((s) => <option key={s}>{s}</option>)}
            <option value="">All statuses</option>
          </select>
          {filters.ip && <Button onClick={() => filter('ip', '')}>IP {filters.ip} ✕</Button>}
        </div>
        <DataTable
          q={{ data: events.data?.items, isLoading: events.isLoading, error: events.error, refetch: events.refetch }}
          rowKey={(e) => String(e.id)}
          empty={{ title: 'No security events', hint: 'Nothing suspicious matched these filters. Detection runs on the logs, traces and host reports you send.' }}
          expand={{
            isOpen: (e) => open === e.id,
            toggle: (e) => setOpen(open === e.id ? null : e.id),
            render: (e) => (
              <div className="space-y-2 text-xs">
                {e.evidence && <pre className="overflow-x-auto whitespace-pre-wrap break-all rounded-lg border border-line bg-bg p-3 font-mono">{e.evidence}</pre>}
                <p className="text-muted">
                  First seen {new Date(e.firstSeen).toLocaleString()}, last seen {new Date(e.lastSeen).toLocaleString()}
                  {e.resource ? ` · ${e.resource}` : ''}
                </p>
                <div className="flex flex-wrap gap-2">
                  {e.traceId && <Link className="text-accent hover:underline" to={`/traces/${e.traceId}`}>Open trace</Link>}
                  <Link className="text-accent hover:underline" to={`/assistant?event=${e.id}`}>Explain</Link>
                  {e.sourceIp && <Button onClick={() => filter('ip', e.sourceIp!)}>All from {e.sourceIp}</Button>}
                  {writer && (['Acknowledged', 'Dismissed', 'Open'] as Status[]).filter((s) => s !== e.status).map((s) => (
                    <Button key={s} loading={setStatus.isPending} onClick={() => setStatus.mutate({ id: e.id, status: s })}>
                      {s === 'Open' ? 'Reopen' : s === 'Acknowledged' ? 'Acknowledge' : 'Dismiss'}
                    </Button>
                  ))}
                </div>
              </div>
            ),
          }}
          cols={[
            { header: 'Last seen', width: '12%', cell: (e) => <span title={new Date(e.lastSeen).toLocaleString()}>{timeAgo(e.lastSeen)}</span> },
            { header: 'Severity', width: '10%', cell: (e) => <Badge tone={TONE[e.severity]}>{e.severity}</Badge> },
            { header: 'What happened', card: 'title', cell: (e) => <span className={clsx(e.status !== 'Open' && 'text-muted')}>{e.title}</span> },
            { header: 'Category', width: '16%', cell: (e) => CATEGORIES[e.category] ?? e.category },
            { header: 'Source', width: '14%', cell: (e) => <span className="font-mono">{e.sourceIp ?? e.resource ?? '—'}</span> },
            { header: 'Hits', width: '8%', right: true, cell: (e) => e.count.toLocaleString() },
          ]}
        />
        {total > 50 && (
          <div className="flex items-center justify-between border-t border-line p-3 text-xs text-muted">
            <span>{total.toLocaleString()} events</span>
            <span className="flex gap-2">
              <Button disabled={filters.page <= 1} onClick={() => set({ page: String(filters.page - 1) })}>Newer</Button>
              <Button disabled={filters.page * 50 >= total} onClick={() => set({ page: String(filters.page + 1) })}>Older</Button>
            </span>
          </div>
        )}
      </Card>
    </div>
  )
}

function ThreatIntel() {
  const writer = canWrite(useAuth((s) => s.user))
  const client = useQueryClient()
  const [type, setType] = useState<'Ip' | 'ProcessName'>('Ip')
  const [value, setValue] = useState('')
  const [note, setNote] = useState('')
  const q = useQuery({ queryKey: ['indicators'], queryFn: async () => (await api.get<Indicators>('/security/indicators')).data })
  const reload = () => client.invalidateQueries({ queryKey: ['indicators'] })
  const add = useMutation({
    mutationFn: async () => api.post('/security/indicators', { type, value, note: note || null }),
    onSuccess: () => {
      setValue('')
      setNote('')
      void reload()
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const remove = useMutation({
    mutationFn: async (id: number) => api.delete(`/security/indicators/${id}`),
    onSuccess: () => void reload(),
    onError: (e) => toast.error(errorMessage(e)),
  })

  if (q.error) return <ErrorState message={errorMessage(q.error)} onRetry={() => void q.refetch()} />
  if (!q.data) return <Skeleton className="h-40 w-full" />

  return (
    <div className="grid gap-4 lg:grid-cols-[2fr_1fr]">
      <Card>
        <div className="border-b border-line p-4">
          <h2 className="text-sm font-semibold">Your block list</h2>
          <p className="mt-1 text-xs text-muted">New requests from these addresses, and hosts running these processes, raise a security event. Nothing is blocked.</p>
          {writer && (
            <form
              className="mt-3 grid gap-2 sm:grid-cols-[auto_1fr_1fr_auto] sm:items-end"
              onSubmit={(e) => {
                e.preventDefault()
                if (value.trim()) add.mutate()
              }}
            >
              <select aria-label="Type" className={selectClass} value={type} onChange={(e) => setType(e.target.value as 'Ip' | 'ProcessName')}>
                <option value="Ip">IP or range</option>
                <option value="ProcessName">Process name</option>
              </select>
              <Field label="Value" value={value} maxLength={200} onChange={(e) => setValue(e.target.value)} placeholder={type === 'Ip' ? '203.0.113.0/24' : 'badprocess.exe'} />
              <Field label="Note (optional)" value={note} maxLength={300} onChange={(e) => setNote(e.target.value)} />
              <Button type="submit" variant="primary" loading={add.isPending}>Add</Button>
            </form>
          )}
        </div>
        {q.data.own.length === 0 ? (
          <EmptyState title="Nothing listed yet" />
        ) : (
          <ul className="divide-y divide-line">
            {q.data.own.map((i) => (
              <li key={i.id} className="flex items-center gap-3 px-4 py-2.5">
                <Badge>{i.type === 'Ip' ? 'IP' : 'Process'}</Badge>
                <span className="min-w-0 flex-1 truncate">
                  <span className="font-mono">{i.value}</span>
                  {i.note && <span className="ml-2 text-xs text-muted">{i.note}</span>}
                </span>
                {writer && (
                  <button aria-label={`Remove ${i.value}`} className="p-1 text-muted hover:text-red-500" onClick={() => remove.mutate(i.id)}>
                    <Trash2 className="h-4 w-4" />
                  </button>
                )}
              </li>
            ))}
          </ul>
        )}
      </Card>
      <Card className="self-start p-4">
        <h2 className="text-sm font-semibold">Public threat feeds</h2>
        <p className="mt-1 text-xs text-muted">Block lists this server downloads and checks every request against.</p>
        <ul className="mt-3 space-y-3">
          {q.data.feeds.map((f) => (
            <li key={f.name} className="text-xs">
              <div className="font-medium">{f.name}</div>
              <div className="text-muted">{f.entries.toLocaleString()} addresses · updated {timeAgo(f.updatedAt)}</div>
            </li>
          ))}
          {q.data.feeds.length === 0 && <li className="text-xs text-muted">No feed has been downloaded yet.</li>}
        </ul>
      </Card>
    </div>
  )
}
