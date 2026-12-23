import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import clsx from 'clsx'
import { Bell, Plus, Send, Trash2 } from 'lucide-react'
import { useState } from 'react'
import { Link } from 'react-router-dom'
import { Badge, Button, Card, EmptyState, ErrorState, Field, Modal, PageHeader, Skeleton, selectClass, timeAgo } from '../components/ui'
import { api, errorMessage } from '../lib/api'
import { LIVE } from '../lib/live'
import {
  AGGREGATIONS,
  ALERT_SEVERITIES,
  HOST_METRICS,
  ALERT_SIGNALS,
  COMPARISONS,
  LOG_LEVELS,
  type AlertEvent,
  type AlertRule,
  type AlertRuleInput,
  type AlertSeverity,
  type Application,
  type ChannelType,
  type Incident,
  type IncidentStatus,
  type Member,
  type MetricName,
  type NotificationChannel,
  type Paged,
} from '../lib/types'
import { canWrite, useAuth } from '../store/auth'
import { toast } from '../store/ui'
import { useApplications } from './ApplicationPages'

const sevTone = (s: AlertSeverity) => (s === 'Critical' ? 'red' : s === 'Warning' ? 'amber' : 'blue')
const num = (n: number) => Number(n.toFixed(2)).toString()

/** One-line human description of what a rule checks, e.g. "Log count (Error+) is at least 5 in 5 min". */
export function describeRule(r: AlertRuleInput): string {
  const what =
    r.signal === 'LogCount'
      ? `Log count${r.minLogLevel ? ` (${r.minLogLevel}+)` : ''}${r.searchText ? ` matching “${r.searchText}”` : ''}`
      : r.signal === 'Metric'
        ? `${r.aggregation} of ${r.metricName}`
        : r.signal === 'TraceErrors'
          ? 'Traces with errors'
          : r.signal === 'HostMetric'
            ? `${r.aggregation} host ${r.metricName}`
            : r.signal === 'HostsDown'
              ? 'Hosts not reporting'
              : r.signal === 'SecurityEvents'
                ? `Security events (${r.metricName}+)`
              : r.signal === 'MonitorsDown'
                ? 'Monitors down'
                : r.signal === 'CertificateExpiry'
                  ? 'Days until a certificate expires'
                  : `${r.aggregation} request latency (ms)`
  if (r.comparison === 'AboveBaseline') return `${what} is more than ${num(r.threshold)}% above usual (${r.windowMinutes} min)`
  const cmp = COMPARISONS.find((c) => c.value === r.comparison)?.label ?? r.comparison
  return `${what} ${cmp} ${num(r.threshold)} in ${r.windowMinutes} min`
}

const toInput = (r: AlertRule): AlertRuleInput => ({
  name: r.name, applicationId: r.applicationId, signal: r.signal, severity: r.severity, metricName: r.metricName,
  aggregation: r.aggregation, minLogLevel: r.minLogLevel, searchText: r.searchText, comparison: r.comparison,
  threshold: r.threshold, windowMinutes: r.windowMinutes, enabled: r.enabled, channelIds: r.channelIds,
  repeatSuppressMinutes: r.repeatSuppressMinutes, escalateAfterMinutes: r.escalateAfterMinutes, escalationChannelIds: r.escalationChannelIds,
})

const useRules = () => useQuery({ queryKey: ['alert-rules'], queryFn: async () => (await api.get<AlertRule[]>('/alert-rules')).data, meta: LIVE})
const useChannels = () => useQuery({ queryKey: ['channels'], queryFn: async () => (await api.get<NotificationChannel[]>('/notification-channels')).data })

// ====================================================================== Alerts page

type Tab = 'rules' | 'events' | 'channels'

export function AlertsPage() {
  const [tab, setTab] = useState<Tab>('rules')
  const tabs: { key: Tab; label: string }[] = [
    { key: 'rules', label: 'Rules' },
    { key: 'events', label: 'History' },
    { key: 'channels', label: 'Notification channels' },
  ]
  return (
    <div>
      <PageHeader title="Alerts" subtitle="Get notified when logs, metrics or traces cross a threshold. Rules are evaluated periodically (every 30 seconds by default)." />
      <div className="mb-4 flex gap-1 overflow-x-auto whitespace-nowrap border-b border-line" role="tablist">
        {tabs.map((t) => (
          <button
            key={t.key}
            role="tab"
            aria-selected={tab === t.key}
            onClick={() => setTab(t.key)}
            className={clsx('-mb-px border-b-2 px-3 py-2 text-[13px] font-medium', tab === t.key ? 'border-accent text-fg' : 'border-transparent text-muted hover:text-fg')}
          >
            {t.label}
          </button>
        ))}
      </div>
      {tab === 'rules' && <RulesTab />}
      {tab === 'events' && <EventsTab />}
      {tab === 'channels' && <ChannelsTab />}
    </div>
  )
}

// ---------------------------------------------------------------------- rules

function RulesTab() {
  const user = useAuth((s) => s.user)
  const writable = canWrite(user)
  const qc = useQueryClient()
  const rules = useRules()
  const apps = useApplications()
  const [editing, setEditing] = useState<AlertRule | 'new' | null>(null)

  const save = useMutation({
    mutationFn: async (r: AlertRule) => (await api.put(`/alert-rules/${r.id}`, { ...toInput(r), enabled: !r.enabled })).data,
    onSuccess: () => qc.invalidateQueries({ queryKey: ['alert-rules'] }),
    onError: (e) => toast.error(errorMessage(e)),
  })
  const remove = useMutation({
    mutationFn: async (id: string) => api.delete(`/alert-rules/${id}`),
    onSuccess: () => { toast.success('Rule deleted'); void qc.invalidateQueries({ queryKey: ['alert-rules'] }); void qc.invalidateQueries({ queryKey: ['incidents'] }) },
    onError: (e) => toast.error(errorMessage(e)),
  })

  const appName = (id: string | null) => (id ? (apps.data?.find((a) => a.id === id)?.name ?? 'Unknown app') : 'All applications')

  return (
    <>
      <div className="mb-3 flex justify-end">
        {writable && <Button variant="primary" onClick={() => setEditing('new')}><Plus className="h-3.5 w-3.5" />New rule</Button>}
      </div>
      <Card>
        {rules.isLoading ? (
          <div className="space-y-2 p-4"><Skeleton className="h-8" /><Skeleton className="h-8" /></div>
        ) : rules.error ? (
          <ErrorState message={errorMessage(rules.error)} onRetry={() => void rules.refetch()} />
        ) : !rules.data?.length ? (
          <EmptyState title="No alert rules yet" hint="Create a rule, e.g. “5 or more errors in 5 minutes”, and choose where to be notified." />
        ) : (
          <table className="w-full text-[13px]">
            <thead className="border-b border-line text-left text-xs text-muted">
              <tr><th className="px-4 py-2">Rule</th><th className="px-4 py-2">Condition</th><th className="px-4 py-2">Status</th><th className="px-4 py-2">Last value</th><th className="px-4 py-2" /></tr>
            </thead>
            <tbody>
              {rules.data.map((r) => (
                <tr key={r.id} className="border-b border-line last:border-0">
                  <td className="px-4 py-2.5">
                    <div className="font-medium">{r.name}</div>
                    <div className="text-xs text-muted">{appName(r.applicationId)} · <Badge tone={sevTone(r.severity)}>{r.severity}</Badge></div>
                  </td>
                  <td className="px-4 py-2.5 text-muted">{describeRule(r)}</td>
                  <td className="px-4 py-2.5">
                    {!r.enabled ? <Badge>Paused</Badge> : r.state === 'Firing' ? <Badge tone="red">Firing</Badge> : <Badge tone="green">OK</Badge>}
                    {r.lastError && <div className="mt-1 max-w-56 truncate text-xs text-red-500" title={r.lastError}>Evaluation error: {r.lastError}</div>}
                  </td>
                  <td className="px-4 py-2.5 text-muted">
                    {r.lastValue === null ? (r.lastEvaluatedAt ? 'no data' : '—') : num(r.lastValue)}
                    <div className="text-xs">{r.lastEvaluatedAt ? timeAgo(r.lastEvaluatedAt) : 'not evaluated yet'}</div>
                  </td>
                  <td className="px-4 py-2.5 text-right">
                    {writable && (
                      <div className="flex justify-end gap-1.5">
                        <Button onClick={() => save.mutate(r)} loading={save.isPending && save.variables?.id === r.id}>{r.enabled ? 'Pause' : 'Resume'}</Button>
                        <Button onClick={() => setEditing(r)}>Edit</Button>
                        <Button variant="danger" aria-label={`Delete ${r.name}`} onClick={() => { if (confirm(`Delete rule “${r.name}”? Its open incidents will be resolved.`)) remove.mutate(r.id) }}><Trash2 className="h-3.5 w-3.5" /></Button>
                      </div>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </Card>
      {editing && <RuleModal rule={editing === 'new' ? null : editing} apps={apps.data ?? []} onClose={() => setEditing(null)} />}
    </>
  )
}

const blankRule = (): AlertRuleInput => ({
  name: '', applicationId: null, signal: 'LogCount', severity: 'Warning', metricName: null, aggregation: 'Avg', minLogLevel: 'Error',
  searchText: null, comparison: 'GreaterOrEqual', threshold: 5, windowMinutes: 5, enabled: true, channelIds: [],
  repeatSuppressMinutes: 0, escalateAfterMinutes: 0, escalationChannelIds: [],
})

function RuleModal({ rule, apps, onClose }: { rule: AlertRule | null; apps: Application[]; onClose: () => void }) {
  const qc = useQueryClient()
  const channels = useChannels()
  const metrics = useQuery({ queryKey: ['metric-names'], queryFn: async () => (await api.get<MetricName[]>('/metrics/names')).data })
  const [f, setF] = useState<AlertRuleInput>(rule ? toInput(rule) : blankRule())
  const [threshold, setThreshold] = useState(String(f.threshold))
  const [error, setError] = useState<string | null>(null)
  const set = <K extends keyof AlertRuleInput>(k: K, v: AlertRuleInput[K]) => setF((p) => ({ ...p, [k]: v }))

  const submit = useMutation({
    mutationFn: async (body: AlertRuleInput) => (rule ? api.put(`/alert-rules/${rule.id}`, body) : api.post('/alert-rules', body)),
    onSuccess: () => { toast.success(rule ? 'Rule updated' : 'Rule created'); void qc.invalidateQueries({ queryKey: ['alert-rules'] }); onClose() },
    onError: (e) => setError(errorMessage(e)),
  })

  const onSubmit = (e: React.FormEvent) => {
    e.preventDefault()
    const t = Number(threshold)
    if (!f.name.trim()) return setError('Give the rule a name.')
    if (threshold.trim() === '' || !Number.isFinite(t)) return setError('Threshold must be a number.')
    if (f.signal === 'Metric' && !f.metricName?.trim()) return setError('Choose a metric.')
    if (f.signal === 'HostMetric' && !f.metricName) return setError('Choose a host metric.')
    if (!Number.isInteger(f.windowMinutes) || f.windowMinutes < 1 || f.windowMinutes > 1440) return setError('The time window must be 1–1440 minutes.')
    setError(null)
    submit.mutate({ ...f, threshold: t })
  }

  /** Switching to a host signal picks sensible defaults so the form is valid without extra clicks. */
  const changeSignal = (signal: AlertRuleInput['signal']) => {
    setF((p) => ({
      ...p, signal,
      metricName: signal === 'HostMetric' ? (HOST_METRICS.some((m) => m.value === p.metricName) ? p.metricName : 'cpu') : signal === 'Metric' ? p.metricName : signal === 'SecurityEvents' ? 'High' : null,
      aggregation: signal === 'HostMetric' && !['Avg', 'Max'].includes(p.aggregation) ? 'Avg' : p.aggregation,
      comparison: signal === 'HostsDown' || signal === 'MonitorsDown' ? 'GreaterThan' : signal === 'SecurityEvents' ? 'GreaterOrEqual' : signal === 'CertificateExpiry' ? 'LessThan' : p.comparison,
    }))
    if (signal === 'HostsDown' || signal === 'MonitorsDown') setThreshold('0')
    if (signal === 'CertificateExpiry') setThreshold('14')
    if (signal === 'SecurityEvents') setThreshold('1')
    if (signal === 'HostMetric' && !rule) setThreshold('90')
  }

  const toggleChannel = (id: string) => set('channelIds', f.channelIds.includes(id) ? f.channelIds.filter((x) => x !== id) : [...f.channelIds, id])

  return (
    <Modal title={rule ? 'Edit alert rule' : 'New alert rule'} onClose={onClose} wide>
      <form onSubmit={onSubmit} className="space-y-3">
        <Field label="Name" value={f.name} maxLength={120} onChange={(e) => set('name', e.target.value)} placeholder="Payment errors" autoFocus />
        <div className="grid grid-cols-2 gap-3">
          <div>
            <label htmlFor="r-signal" className="mb-1 block text-xs font-medium text-muted">Alert on</label>
            <select id="r-signal" className={clsx(selectClass, 'w-full')} value={f.signal} onChange={(e) => changeSignal(e.target.value as AlertRuleInput['signal'])}>
              {ALERT_SIGNALS.map((s) => <option key={s.value} value={s.value}>{s.label}</option>)}
            </select>
          </div>
          <div>
            <label htmlFor="r-app" className="mb-1 block text-xs font-medium text-muted">Application</label>
            <select id="r-app" className={clsx(selectClass, 'w-full')} value={f.applicationId ?? ''} onChange={(e) => set('applicationId', e.target.value || null)}>
              <option value="">All applications</option>
              {apps.map((a) => <option key={a.id} value={a.id}>{a.name}</option>)}
            </select>
          </div>
        </div>

        {f.signal === 'LogCount' && (
          <div className="grid grid-cols-2 gap-3">
            <div>
              <label htmlFor="r-level" className="mb-1 block text-xs font-medium text-muted">Minimum log level</label>
              <select id="r-level" className={clsx(selectClass, 'w-full')} value={f.minLogLevel ?? ''} onChange={(e) => set('minLogLevel', (e.target.value || null) as AlertRuleInput['minLogLevel'])}>
                <option value="">Any level</option>
                {LOG_LEVELS.map((l) => <option key={l} value={l}>{l}</option>)}
              </select>
            </div>
            <Field label="Message contains (optional)" value={f.searchText ?? ''} maxLength={200} onChange={(e) => set('searchText', e.target.value || null)} />
          </div>
        )}
        {f.signal === 'Metric' && (
          <div className="grid grid-cols-2 gap-3">
            <div>
              <Field label="Metric" list="metric-options" value={f.metricName ?? ''} maxLength={300} onChange={(e) => set('metricName', e.target.value)} placeholder="http.server.request.duration" />
              <datalist id="metric-options">{metrics.data?.map((m) => <option key={m.name} value={m.name} />)}</datalist>
            </div>
            <AggSelect value={f.aggregation} onChange={(v) => set('aggregation', v)} options={AGGREGATIONS} />
          </div>
        )}
        {f.signal === 'HostMetric' && (
          <div className="grid grid-cols-2 gap-3">
            <div>
              <label htmlFor="r-hostmetric" className="mb-1 block text-xs font-medium text-muted">Host metric</label>
              <select id="r-hostmetric" className={clsx(selectClass, 'w-full')} value={f.metricName ?? 'cpu'} onChange={(e) => set('metricName', e.target.value)}>
                {HOST_METRICS.map((m) => <option key={m.value} value={m.value}>{m.label}</option>)}
              </select>
            </div>
            <AggSelect value={f.aggregation} onChange={(v) => set('aggregation', v)} options={['Avg', 'Max']} />
          </div>
        )}
        {f.signal === 'SecurityEvents' && (
          <div>
            <label htmlFor="r-minsev" className="mb-1 block text-xs font-medium text-muted">Count events of this severity or worse</label>
            <select id="r-minsev" className={clsx(selectClass, 'w-full')} value={f.metricName ?? 'High'} onChange={(e) => set('metricName', e.target.value)}>
              {['Low', 'Medium', 'High', 'Critical'].map((s) => <option key={s}>{s}</option>)}
            </select>
          </div>
        )}
        {f.signal === 'HostsDown' && (
          <p className="text-xs text-muted">Fires when more than the threshold number of hosts have sent nothing for the time window below (use 0 to alert on any silent host).</p>
        )}
        {(f.signal === 'MonitorsDown' || f.signal === 'CertificateExpiry') && <p className="text-xs text-muted">Checks all your uptime monitors; the application choice does not apply.</p>}
        {f.signal === 'TraceLatency' && <AggSelect value={f.aggregation} onChange={(v) => set('aggregation', v)} options={['Avg', 'Max']} />}

        <div className="grid grid-cols-3 gap-3">
          <div>
            <label htmlFor="r-cmp" className="mb-1 block text-xs font-medium text-muted">Alert when value</label>
            <select id="r-cmp" className={clsx(selectClass, 'w-full')} value={f.comparison} onChange={(e) => set('comparison', e.target.value as AlertRuleInput['comparison'])}>
              {COMPARISONS.map((c) => <option key={c.value} value={c.value}>{c.label}</option>)}
            </select>
          </div>
          <Field label={f.signal === 'HostsDown' ? 'Hosts' : f.signal === 'HostMetric' && f.metricName !== 'load' ? 'Threshold (%)' : 'Threshold'} inputMode="decimal" value={threshold} onChange={(e) => setThreshold(e.target.value)} />
          <Field label={f.signal === 'HostsDown' ? 'Silent for (minutes)' : 'Over last (minutes)'} type="number" min={1} max={1440} value={f.windowMinutes} onChange={(e) => set('windowMinutes', Number(e.target.value))} />
        </div>

        <div>
          <label htmlFor="r-sev" className="mb-1 block text-xs font-medium text-muted">Severity</label>
          <select id="r-sev" className={selectClass} value={f.severity} onChange={(e) => set('severity', e.target.value as AlertSeverity)}>
            {ALERT_SEVERITIES.map((s) => <option key={s}>{s}</option>)}
          </select>
        </div>

        <fieldset>
          <legend className="mb-1 text-xs font-medium text-muted">Notify</legend>
          {!channels.data?.length ? (
            <p className="text-xs text-muted">No notification channels yet. Add one under “Notification channels” to be notified; incidents are still created without one.</p>
          ) : (
            <div className="space-y-1">
              {channels.data.map((c) => (
                <label key={c.id} className="flex items-center gap-2 text-[13px]">
                  <input type="checkbox" checked={f.channelIds.includes(c.id)} onChange={() => toggleChannel(c.id)} />
                  {c.name} <span className="text-xs text-muted">({c.type} · {c.destination})</span>
                </label>
              ))}
            </div>
          )}
        </fieldset>

        <div className="grid grid-cols-2 gap-3">
          <Field label="Repeat at most every (minutes, 0 = off)" type="number" min={0} max={10080} value={f.repeatSuppressMinutes} onChange={(e) => set('repeatSuppressMinutes', Number(e.target.value))} />
          <Field label="Escalate if unacknowledged after (min, 0 = off)" type="number" min={0} max={10080} value={f.escalateAfterMinutes} onChange={(e) => set('escalateAfterMinutes', Number(e.target.value))} />
        </div>
        {f.escalateAfterMinutes > 0 && (
          <fieldset>
            <legend className="mb-1 text-xs font-medium text-muted">Escalate to</legend>
            {channels.data?.map((c) => (
              <label key={c.id} className="flex items-center gap-2 text-[13px]">
                <input type="checkbox" checked={f.escalationChannelIds.includes(c.id)}
                  onChange={() => set('escalationChannelIds', f.escalationChannelIds.includes(c.id) ? f.escalationChannelIds.filter((x) => x !== c.id) : [...f.escalationChannelIds, c.id])} />
                {c.name} <span className="text-xs text-muted">({c.type})</span>
              </label>
            ))}
          </fieldset>
        )}

        {error && <p role="alert" className="text-xs text-red-500">{error}</p>}
        <div className="flex justify-end gap-2 pt-1">
          <Button type="button" onClick={onClose}>Cancel</Button>
          <Button type="submit" variant="primary" loading={submit.isPending}>{rule ? 'Save' : 'Create rule'}</Button>
        </div>
      </form>
    </Modal>
  )
}

function AggSelect({ value, onChange, options }: { value: AlertRuleInput['aggregation']; onChange: (v: AlertRuleInput['aggregation']) => void; options: string[] }) {
  return (
    <div>
      <label htmlFor="r-agg" className="mb-1 block text-xs font-medium text-muted">Aggregation</label>
      <select id="r-agg" className={clsx(selectClass, 'w-full')} value={value} onChange={(e) => onChange(e.target.value as AlertRuleInput['aggregation'])}>
        {options.map((o) => <option key={o}>{o}</option>)}
      </select>
    </div>
  )
}

// ---------------------------------------------------------------------- history

function EventsTab() {
  const events = useQuery({ queryKey: ['alert-events'], queryFn: async () => (await api.get<Paged<AlertEvent>>('/alert-events', { params: { pageSize: 100 } })).data, meta: LIVE})
  const tone = (s: AlertEvent['deliveryStatus']) => (s === 'Delivered' ? 'green' : s === 'Failed' ? 'red' : s === 'Pending' ? 'amber' : 'neutral')
  return (
    <Card>
      {events.isLoading ? (
        <div className="space-y-2 p-4"><Skeleton className="h-8" /><Skeleton className="h-8" /></div>
      ) : events.error ? (
        <ErrorState message={errorMessage(events.error)} onRetry={() => void events.refetch()} />
      ) : !events.data?.items.length ? (
        <EmptyState title="No alert activity yet" hint="When a rule fires or recovers, it appears here along with whether its notifications were delivered." />
      ) : (
        <table className="w-full text-[13px]">
          <thead className="border-b border-line text-left text-xs text-muted">
            <tr><th className="px-4 py-2">When</th><th className="px-4 py-2">Rule</th><th className="px-4 py-2">Event</th><th className="px-4 py-2">Details</th><th className="px-4 py-2">Notification</th></tr>
          </thead>
          <tbody>
            {events.data.items.map((e) => (
              <tr key={e.id} className="border-b border-line last:border-0 align-top">
                <td className="whitespace-nowrap px-4 py-2.5 text-muted" title={new Date(e.timestamp).toLocaleString()}>{timeAgo(e.timestamp)}</td>
                <td className="px-4 py-2.5 font-medium">{e.ruleName}</td>
                <td className="px-4 py-2.5"><Badge tone={e.kind === 'Resolved' ? 'green' : sevTone(e.severity)}>{e.kind}</Badge></td>
                <td className="px-4 py-2.5 text-muted">{e.message}</td>
                <td className="px-4 py-2.5">
                  <Badge tone={tone(e.deliveryStatus)}>{e.deliveryStatus === 'NoChannels' ? 'No channels' : e.deliveryStatus}</Badge>
                  {e.deliveryError && <div className="mt-1 max-w-56 text-xs text-red-500">{e.deliveryError}</div>}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </Card>
  )
}

// ---------------------------------------------------------------------- channels

const CHANNEL_HINT: Record<ChannelType, string> = {
  Webhook: 'Receives a JSON POST with the alert details.',
  Slack: 'A Slack incoming-webhook URL.',
  Teams: 'A Microsoft Teams incoming-webhook URL that accepts a simple {"text": …} message.',
  Email: 'Email addresses of organization members, separated by commas.',
}

function ChannelsTab() {
  const writable = canWrite(useAuth((s) => s.user))
  const qc = useQueryClient()
  const channels = useChannels()
  const [adding, setAdding] = useState(false)

  const test = useMutation({
    mutationFn: async (id: string) => (await api.post<{ ok: boolean; error: string | null }>(`/notification-channels/${id}/test`)).data,
    onSuccess: (r) => (r.ok ? toast.success('Test message delivered') : toast.error(`Test failed: ${r.error}`)),
    onError: (e) => toast.error(errorMessage(e)),
  })
  const remove = useMutation({
    mutationFn: async (id: string) => api.delete(`/notification-channels/${id}`),
    onSuccess: () => { toast.success('Channel deleted'); void qc.invalidateQueries({ queryKey: ['channels'] }); void qc.invalidateQueries({ queryKey: ['alert-rules'] }) },
    onError: (e) => toast.error(errorMessage(e)),
  })

  return (
    <>
      <div className="mb-3 flex justify-end">
        {writable && <Button variant="primary" onClick={() => setAdding(true)}><Plus className="h-3.5 w-3.5" />Add channel</Button>}
      </div>
      <Card>
        {channels.isLoading ? (
          <div className="space-y-2 p-4"><Skeleton className="h-8" /></div>
        ) : channels.error ? (
          <ErrorState message={errorMessage(channels.error)} onRetry={() => void channels.refetch()} />
        ) : !channels.data?.length ? (
          <EmptyState title="No notification channels" hint="Add a Slack, Teams or generic webhook so alerts can reach you." />
        ) : (
          <ul>
            {channels.data.map((c) => (
              <li key={c.id} className="flex items-center justify-between border-b border-line px-4 py-3 last:border-0">
                <div>
                  <div className="text-[13px] font-medium">{c.name} <Badge>{c.type}</Badge></div>
                  <div className="text-xs text-muted">{c.destination} · the full URL is stored encrypted and is never shown</div>
                </div>
                {writable && (
                  <div className="flex gap-1.5">
                    <Button onClick={() => test.mutate(c.id)} loading={test.isPending && test.variables === c.id}><Send className="h-3.5 w-3.5" />Send test</Button>
                    <Button variant="danger" aria-label={`Delete ${c.name}`} onClick={() => { if (confirm(`Delete channel “${c.name}”? Rules will stop notifying it.`)) remove.mutate(c.id) }}><Trash2 className="h-3.5 w-3.5" /></Button>
                  </div>
                )}
              </li>
            ))}
          </ul>
        )}
      </Card>
      {adding && <ChannelModal onClose={() => setAdding(false)} />}
    </>
  )
}

function ChannelModal({ onClose }: { onClose: () => void }) {
  const qc = useQueryClient()
  const [name, setName] = useState('')
  const [type, setType] = useState<ChannelType>('Slack')
  const [url, setUrl] = useState('')
  const [error, setError] = useState<string | null>(null)
  const create = useMutation({
    mutationFn: async () => api.post('/notification-channels', { name, type, url }),
    onSuccess: () => { toast.success('Channel added'); void qc.invalidateQueries({ queryKey: ['channels'] }); onClose() },
    onError: (e) => setError(errorMessage(e)),
  })
  return (
    <Modal title="Add notification channel" onClose={onClose}>
      <form onSubmit={(e) => { e.preventDefault(); if (!name.trim() || !url.trim()) return setError('Name and URL are required.'); setError(null); create.mutate() }} className="space-y-3">
        <Field label="Name" value={name} maxLength={120} onChange={(e) => setName(e.target.value)} placeholder="#ops-alerts" autoFocus />
        <div>
          <label htmlFor="c-type" className="mb-1 block text-xs font-medium text-muted">Type</label>
          <select id="c-type" className={clsx(selectClass, 'w-full')} value={type} onChange={(e) => setType(e.target.value as ChannelType)}>
            {(['Email', 'Slack', 'Teams', 'Webhook'] as ChannelType[]).map((t) => <option key={t}>{t}</option>)}
          </select>
          <p className="mt-1 text-xs text-muted">{CHANNEL_HINT[type]}</p>
        </div>
        <Field label={type === 'Email' ? 'Recipients' : 'Webhook URL'} type={type === 'Email' ? 'text' : 'password'} autoComplete="off" value={url} onChange={(e) => setUrl(e.target.value)} placeholder={type === 'Email' ? 'you@company.com, teammate@company.com' : 'https://…'} />
        {error && <p role="alert" className="text-xs text-red-500">{error}</p>}
        <div className="flex justify-end gap-2">
          <Button type="button" onClick={onClose}>Cancel</Button>
          <Button type="submit" variant="primary" loading={create.isPending}>Add channel</Button>
        </div>
      </form>
    </Modal>
  )
}

// ====================================================================== Incidents page

const statusTone = (s: IncidentStatus) => (s === 'Open' ? 'red' : s === 'Acknowledged' || s === 'Investigating' ? 'amber' : s === 'Closed' ? 'neutral' : 'green')

export function IncidentsPage() {
  const writable = canWrite(useAuth((s) => s.user))
  const qc = useQueryClient()
  const [status, setStatus] = useState<IncidentStatus | ''>('')
  const incidents = useQuery({
    queryKey: ['incidents', status],
    queryFn: async () => (await api.get<Paged<Incident>>('/incidents', { params: { status: status || undefined, pageSize: 100 } })).data,
    meta: LIVE,
  })
  const act = useMutation({
    mutationFn: async (v: { id: string; action: 'acknowledge' | 'investigate' | 'resolve' | 'close' }) => api.post(`/incidents/${v.id}/${v.action}`),
    onSuccess: () => qc.invalidateQueries({ queryKey: ['incidents'] }),
    onError: (e) => toast.error(errorMessage(e)),
  })
  const members = useQuery({ queryKey: ['members'], queryFn: async () => (await api.get<Member[]>('/members')).data })
  const assign = useMutation({
    mutationFn: async (v: { id: string; userId: string | null }) => api.put(`/incidents/${v.id}/assignee`, { userId: v.userId }),
    onSuccess: () => qc.invalidateQueries({ queryKey: ['incidents'] }),
    onError: (e) => toast.error(errorMessage(e)),
  })

  return (
    <div>
      <PageHeader
        title="Incidents"
        subtitle="An incident opens when an alert rule fires and resolves automatically when it recovers."
        actions={
          <select aria-label="Status" className={selectClass} value={status} onChange={(e) => setStatus(e.target.value as IncidentStatus | '')}>
            <option value="">All statuses</option>
            <option>Open</option><option>Acknowledged</option><option>Investigating</option><option>Resolved</option><option>Closed</option>
          </select>
        }
      />
      <Card>
        {incidents.isLoading ? (
          <div className="space-y-2 p-4"><Skeleton className="h-8" /><Skeleton className="h-8" /></div>
        ) : incidents.error ? (
          <ErrorState message={errorMessage(incidents.error)} onRetry={() => void incidents.refetch()} />
        ) : !incidents.data?.items.length ? (
          <EmptyState title="No incidents" hint="Nothing has fired. When an alert rule fires, an incident appears here." action={<Bell className="h-4 w-4 text-muted" aria-hidden />} />
        ) : (
          <table className="w-full text-[13px]">
            <thead className="border-b border-line text-left text-xs text-muted">
              <tr><th className="px-4 py-2">Incident</th><th className="px-4 py-2">Status</th><th className="px-4 py-2">Started</th><th className="px-4 py-2">Resolved</th><th className="px-4 py-2">Assigned to</th><th className="px-4 py-2" /></tr>
            </thead>
            <tbody>
              {incidents.data.items.map((i) => (
                <tr key={i.id} className="border-b border-line last:border-0">
                  <td className="px-4 py-2.5"><span className="font-medium">{i.title}</span> <Badge tone={sevTone(i.severity)}>{i.severity}</Badge></td>
                  <td className="px-4 py-2.5"><Badge tone={statusTone(i.status)}>{i.status}</Badge></td>
                  <td className="px-4 py-2.5 text-muted" title={new Date(i.startedAt).toLocaleString()}>{timeAgo(i.startedAt)}</td>
                  <td className="px-4 py-2.5 text-muted">{i.resolvedAt ? `${timeAgo(i.resolvedAt)}${i.autoResolved ? ' (auto)' : ''}` : '—'}</td>
                  <td className="px-4 py-2.5">
                    {writable ? (
                      <select aria-label={`Assignee of ${i.title}`} className={selectClass} value={i.assignedToUserId ?? ''} onChange={(e) => assign.mutate({ id: i.id, userId: e.target.value || null })}>
                        <option value="">Nobody</option>
                        {members.data?.map((m) => <option key={m.userId} value={m.userId}>{m.displayName}</option>)}
                      </select>
                    ) : (members.data?.find((m) => m.userId === i.assignedToUserId)?.displayName ?? '—')}
                  </td>
                  <td className="px-4 py-2.5 text-right">
                    <div className="flex justify-end gap-1.5">
                      <Link className="self-center text-xs text-accent hover:underline" to={`/assistant?incident=${i.id}`}>Explain</Link>
                      {writable && i.status !== 'Resolved' && i.status !== 'Closed' && (
                        <>
                          {i.status === 'Open' && <Button onClick={() => act.mutate({ id: i.id, action: 'acknowledge' })}>Acknowledge</Button>}
                          {i.status !== 'Investigating' && <Button onClick={() => act.mutate({ id: i.id, action: 'investigate' })}>Investigate</Button>}
                          <Button onClick={() => { if (confirm(`Mark “${i.title}” as resolved?`)) act.mutate({ id: i.id, action: 'resolve' }) }}>Resolve</Button>
                        </>
                      )}
                      {writable && i.status === 'Resolved' && <Button onClick={() => act.mutate({ id: i.id, action: 'close' })}>Close</Button>}
                    </div>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </Card>
    </div>
  )
}
