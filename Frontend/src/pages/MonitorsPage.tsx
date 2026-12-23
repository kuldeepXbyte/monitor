import { useState } from 'react'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { Area, AreaChart, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts'
import { Plus, Trash2 } from 'lucide-react'
import { Badge, Button, Card, EmptyState, ErrorState, Field, Modal, PageHeader, Skeleton, StatTile, selectClass, timeAgo } from '../components/ui'
import { api, errorMessage } from '../lib/api'
import { LIVE } from '../lib/live'
import { useGet, type Monitor, type MonitorPoint, type MonitorType } from '../lib/workspace'
import { canWrite, useAuth } from '../store/auth'
import { toast } from '../store/ui'

const TYPES: Record<MonitorType, { label: string; hint: string }> = {
  Http: { label: 'Website or API', hint: 'https://example.com/health' },
  Tcp: { label: 'Port', hint: 'db.example.com:5432' },
  Ping: { label: 'Ping', hint: 'server.example.com' },
  Dns: { label: 'DNS', hint: 'example.com' },
}
const tone = (s: Monitor['status']) => (s === 'Up' ? 'green' : s === 'Down' ? 'red' : 'neutral')
const certDays = (m: Monitor) => (m.certExpiresAt ? Math.floor((Date.parse(m.certExpiresAt) - Date.now()) / 86_400_000) : null)

export default function MonitorsPage() {
  const writer = canWrite(useAuth((s) => s.user))
  const q = useGet<Monitor[]>(['monitors'], '/monitors', undefined, LIVE)
  const qc = useQueryClient()
  const [editing, setEditing] = useState<Monitor | 'new' | null>(null)
  const [open, setOpen] = useState<string | null>(null)
  const refresh = () => void qc.invalidateQueries({ queryKey: ['monitors'] })
  const act = useMutation({
    mutationFn: async (v: { id: string; action: 'check' | 'delete' }) =>
      v.action === 'check' ? api.post(`/monitors/${v.id}/check`) : api.delete(`/monitors/${v.id}`),
    onSuccess: refresh,
    onError: (e) => toast.error(errorMessage(e)),
  })
  const list = q.data ?? []

  return (
    <div>
      <PageHeader title="Uptime monitors" subtitle="Websites, APIs, ports, ping and DNS, checked from this dSecure server."
        actions={writer ? <Button variant="primary" onClick={() => setEditing('new')}><Plus className="h-3.5 w-3.5" />New monitor</Button> : undefined} />
      <div className="mb-4 grid gap-3 sm:grid-cols-3">
        <StatTile label="Up" value={list.filter((m) => m.status === 'Up').length} />
        <StatTile label="Down" value={list.filter((m) => m.status === 'Down').length} tone={list.some((m) => m.status === 'Down') ? 'text-red-500' : undefined} />
        <StatTile label="Certificates expiring in 21 days" value={list.filter((m) => (certDays(m) ?? 99) < 21).length} />
      </div>
      {q.isLoading ? <Skeleton className="h-40" /> : q.error ? <ErrorState message={errorMessage(q.error)} onRetry={() => void q.refetch()} />
        : !list.length ? <Card><EmptyState title="No monitors yet" hint="Add a website or API address to be told when it stops responding." /></Card>
        : (
          <div className="space-y-3">
            {list.map((m) => (
              <Card key={m.id} className="p-4">
                <div className="flex flex-wrap items-center gap-x-4 gap-y-2">
                  <Badge tone={m.enabled ? tone(m.status) : 'neutral'}>{m.enabled ? m.status : 'Paused'}</Badge>
                  <button className="min-w-48 flex-1 text-left" onClick={() => setOpen(open === m.id ? null : m.id)} aria-expanded={open === m.id}>
                    <div className="truncate text-[13px] font-medium">{m.name}</div>
                    <div className="truncate text-xs text-muted">{TYPES[m.type].label} · {m.target}</div>
                  </button>
                  <div className="text-xs text-muted">
                    {m.uptime24h === null ? 'no checks yet' : `${m.uptime24h.toFixed(1)}% up in 24 h`}
                    {m.lastLatencyMs !== null && ` · ${Math.round(m.lastLatencyMs)} ms`}
                    {m.lastCheckedAt && ` · checked ${timeAgo(m.lastCheckedAt)}`}
                  </div>
                  {writer && (
                    <div className="flex gap-1.5">
                      <Button onClick={() => act.mutate({ id: m.id, action: 'check' })} loading={act.isPending && act.variables?.id === m.id}>Check now</Button>
                      <Button onClick={() => setEditing(m)}>Edit</Button>
                      <Button variant="danger" aria-label={`Delete ${m.name}`} onClick={() => { if (confirm(`Delete monitor “${m.name}” and its history?`)) act.mutate({ id: m.id, action: 'delete' }) }}><Trash2 className="h-3.5 w-3.5" /></Button>
                    </div>
                  )}
                </div>
                {m.lastError && <p className="mt-2 text-xs text-red-500">{m.lastError}</p>}
                {m.certExpiresAt && <p className="mt-2 text-xs text-muted">Certificate expires {new Date(m.certExpiresAt).toLocaleDateString()} ({certDays(m)} days). Issuer: {m.certIssuer}</p>}
                {m.dnsAnswer && <p className="mt-2 break-all text-xs text-muted">Resolves to {m.dnsAnswer}{m.dnsChangedAt && ` · changed ${timeAgo(m.dnsChangedAt)}`}</p>}
                {open === m.id && <History id={m.id} />}
              </Card>
            ))}
          </div>
        )}
      {editing && <MonitorForm monitor={editing === 'new' ? null : editing} onClose={() => setEditing(null)} onSaved={() => { setEditing(null); refresh() }} />}
    </div>
  )
}

function History({ id }: { id: string }) {
  const q = useGet<MonitorPoint[]>(['monitor-results', id], `/monitors/${id}/results`, { hours: 24 }, LIVE)
  if (q.isLoading) return <Skeleton className="mt-3 h-32" />
  if (!q.data?.length) return <p className="mt-3 text-xs text-muted">No checks in the last 24 hours.</p>
  const data = q.data.map((p) => ({ time: new Date(p.time).toLocaleTimeString(), ms: p.latencyMs ?? 0 }))
  const failures = q.data.filter((p) => !p.up).slice(-5).reverse()
  return (
    <div className="mt-3">
      <div className="h-32">
        <ResponsiveContainer>
          <AreaChart data={data}>
            <XAxis dataKey="time" tick={{ fontSize: 10 }} minTickGap={60} />
            <YAxis tick={{ fontSize: 10 }} width={40} unit="ms" />
            <Tooltip />
            <Area dataKey="ms" name="Response time (ms)" stroke="var(--accent)" fill="var(--accent)" fillOpacity={0.15} isAnimationActive={false} />
          </AreaChart>
        </ResponsiveContainer>
      </div>
      {failures.map((f) => <p key={f.time} className="text-xs text-red-500">{new Date(f.time).toLocaleString()}: {f.error}</p>)}
    </div>
  )
}

function MonitorForm({ monitor, onClose, onSaved }: { monitor: Monitor | null; onClose: () => void; onSaved: () => void }) {
  const [f, setF] = useState({
    name: monitor?.name ?? '', type: monitor?.type ?? ('Http' as MonitorType), target: monitor?.target ?? '', intervalSeconds: monitor?.intervalSeconds ?? 60,
    expectedStatus: monitor?.expectedStatus ?? null, keyword: monitor?.keyword ?? '', failureThreshold: monitor?.failureThreshold ?? 2, enabled: monitor?.enabled ?? true,
  })
  const save = useMutation({
    mutationFn: async () => (monitor ? api.put(`/monitors/${monitor.id}`, f) : api.post('/monitors', f)),
    onSuccess: onSaved,
  })
  const set = <K extends keyof typeof f>(k: K, v: (typeof f)[K]) => setF((s) => ({ ...s, [k]: v }))
  return (
    <Modal title={monitor ? 'Edit monitor' : 'New monitor'} onClose={onClose}>
      <form className="space-y-3" onSubmit={(e) => { e.preventDefault(); save.mutate() }}>
        <Field label="Name" required maxLength={120} value={f.name} onChange={(e) => set('name', e.target.value)} />
        <label className="block text-xs font-medium text-muted">What to check
          <select className={`${selectClass} mt-1 w-full`} value={f.type} onChange={(e) => set('type', e.target.value as MonitorType)}>
            {Object.entries(TYPES).map(([k, v]) => <option key={k} value={k}>{v.label}</option>)}
          </select>
        </label>
        <Field label="Address" required maxLength={500} placeholder={TYPES[f.type].hint} value={f.target} onChange={(e) => set('target', e.target.value)} />
        <div className="grid grid-cols-2 gap-3">
          <Field label="Every (seconds)" type="number" min={60} max={3600} value={f.intervalSeconds} onChange={(e) => set('intervalSeconds', Number(e.target.value))} />
          <Field label="Down after (failures)" type="number" min={1} max={10} value={f.failureThreshold} onChange={(e) => set('failureThreshold', Number(e.target.value))} />
        </div>
        {f.type === 'Http' && (
          <div className="grid grid-cols-2 gap-3">
            <Field label="Expected status (optional)" type="number" min={100} max={599} value={f.expectedStatus ?? ''} onChange={(e) => set('expectedStatus', e.target.value ? Number(e.target.value) : null)} />
            <Field label="Page must contain (optional)" maxLength={200} value={f.keyword} onChange={(e) => set('keyword', e.target.value)} />
          </div>
        )}
        <label className="flex items-center gap-2 text-[13px]"><input type="checkbox" checked={f.enabled} onChange={(e) => set('enabled', e.target.checked)} />Enabled</label>
        {save.error && <p role="alert" className="text-xs text-red-500">{errorMessage(save.error)}</p>}
        <div className="flex justify-end gap-2"><Button type="button" onClick={onClose}>Cancel</Button><Button type="submit" variant="primary" loading={save.isPending}>Save</Button></div>
      </form>
    </Modal>
  )
}
