import { useState } from 'react'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { Trash2, Upload } from 'lucide-react'
import { Badge, Button, Card, EmptyState, ErrorState, PageHeader, Skeleton, StatTile, selectClass, timeAgo } from '../components/ui'
import { api, errorMessage } from '../lib/api'
import { useGet, type Finding, type Manifest, type Severity, type VulnOverview } from '../lib/workspace'
import { canWrite, useAuth } from '../store/auth'
import { toast } from '../store/ui'
import { useApplications } from './ApplicationPages'

const sevTone = (s: Severity) => (s === 'Critical' || s === 'High' ? 'red' : s === 'Medium' ? 'amber' : 'blue')
const SOURCES = { Dependency: 'Package', Host: 'Server', Endpoint: 'Website / API' }

export default function VulnerabilitiesPage() {
  const writer = canWrite(useAuth((s) => s.user))
  const [status, setStatus] = useState('Open')
  const [severity, setSeverity] = useState('')
  const [source, setSource] = useState('')
  const [page, setPage] = useState(1)
  const qc = useQueryClient()
  const overview = useGet<VulnOverview>(['vuln', 'overview'], '/vulnerabilities/overview')
  const findings = useGet<{ items: Finding[]; total: number }>(['vuln', 'findings', status, severity, source, page], '/vulnerabilities/findings',
    { status: status || undefined, severity: severity || undefined, source: source || undefined, page })
  const act = useMutation({
    mutationFn: async (v: { id: string; status: string }) => api.post(`/vulnerabilities/findings/${v.id}/status`, { status: v.status }),
    onSuccess: () => void qc.invalidateQueries({ queryKey: ['vuln'] }),
    onError: (e) => toast.error(errorMessage(e)),
  })
  const count = (s: Severity) => overview.data?.openBySeverity.find((x) => x.severity === s)?.count ?? 0
  const filter = (set: (v: string) => void) => (e: { target: { value: string } }) => { set(e.target.value); setPage(1) }

  return (
    <div>
      <PageHeader title="Vulnerabilities" subtitle="Vulnerable packages, exposed ports and website configuration problems, with how to fix them." />
      <div className="mb-4 grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
        {(['Critical', 'High', 'Medium', 'Low'] as Severity[]).map((s) => <StatTile key={s} label={`${s} open`} value={count(s)} />)}
      </div>
      <Dependencies writer={writer} />
      <div className="mb-3 flex flex-wrap gap-2">
        <select aria-label="Status" className={selectClass} value={status} onChange={filter(setStatus)}>
          <option value="">Any status</option><option>Open</option><option>Ignored</option><option>Resolved</option>
        </select>
        <select aria-label="Severity" className={selectClass} value={severity} onChange={filter(setSeverity)}>
          <option value="">Any severity</option><option>Critical</option><option>High</option><option>Medium</option><option>Low</option>
        </select>
        <select aria-label="Where" className={selectClass} value={source} onChange={filter(setSource)}>
          <option value="">Everywhere</option>{Object.entries(SOURCES).map(([k, v]) => <option key={k} value={k}>{v}</option>)}
        </select>
      </div>
      {findings.isLoading ? <Skeleton className="h-40" /> : findings.error ? <ErrorState message={errorMessage(findings.error)} onRetry={() => void findings.refetch()} />
        : !findings.data?.items.length ? <Card><EmptyState title="No findings" hint="Upload a dependency file, add a website monitor or connect a server, and problems appear here." /></Card>
        : (
          <div className="space-y-2">
            {findings.data.items.map((f) => (
              <Card key={f.id} className="p-4">
                <div className="flex flex-wrap items-start gap-2">
                  <Badge tone={sevTone(f.severity)}>{f.severity}</Badge>
                  <div className="min-w-0 flex-1">
                    <div className="break-words text-[13px] font-medium">{f.title}</div>
                    <div className="text-xs text-muted">{SOURCES[f.source]}: {f.sourceName} · first seen {timeAgo(f.firstSeenAt)}{f.resolvedAt && ` · resolved ${timeAgo(f.resolvedAt)}`}</div>
                  </div>
                  {f.status !== 'Open' && <Badge>{f.status}</Badge>}
                  {writer && f.status !== 'Resolved' && (
                    <Button onClick={() => act.mutate({ id: f.id, status: f.status === 'Ignored' ? 'Open' : 'Ignored' })}>{f.status === 'Ignored' ? 'Reopen' : 'Ignore'}</Button>
                  )}
                </div>
                <p className="mt-2 break-words text-xs text-muted">{f.detail}</p>
                <p className="mt-1 break-words text-xs"><span className="font-medium">How to fix:</span> {f.remediation}</p>
              </Card>
            ))}
            <div className="flex items-center justify-between text-xs text-muted">
              <span>{findings.data.total} findings</span>
              <div className="flex gap-2">
                <Button disabled={page === 1} onClick={() => setPage(page - 1)}>Previous</Button>
                <Button disabled={page * 50 >= findings.data.total} onClick={() => setPage(page + 1)}>Next</Button>
              </div>
            </div>
          </div>
        )}
    </div>
  )
}

function Dependencies({ writer }: { writer: boolean }) {
  const apps = useApplications()
  const q = useGet<Manifest[]>(['vuln', 'manifests'], '/vulnerabilities/manifests')
  const qc = useQueryClient()
  const [appId, setAppId] = useState('')
  const refresh = () => void qc.invalidateQueries({ queryKey: ['vuln'] })
  const upload = useMutation({
    mutationFn: async (file: File) => (await api.post<Manifest>('/vulnerabilities/manifests', { applicationId: appId, fileName: file.name, content: await file.text() })).data,
    onSuccess: (m) => { refresh(); if (m.scanError) toast.error(m.scanError); else toast.success(`${m.packageCount} packages checked, ${m.openFindings} problems`) },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const remove = useMutation({ mutationFn: async (id: string) => api.delete(`/vulnerabilities/manifests/${id}`), onSuccess: refresh, onError: (e) => toast.error(errorMessage(e)) })

  return (
    <Card className="mb-4 p-4">
      <h2 className="text-sm font-semibold">Dependency files</h2>
      <p className="mt-1 text-xs text-muted">Upload package-lock.json, packages.lock.json, a .csproj, requirements.txt or composer.lock. Package names and versions are checked against the public OSV vulnerability database, and again every day.</p>
      {writer && (
        <div className="mt-3 flex flex-wrap items-center gap-2">
          <select aria-label="Application" className={selectClass} value={appId} onChange={(e) => setAppId(e.target.value)}>
            <option value="">Choose an application…</option>
            {apps.data?.map((a) => <option key={a.id} value={a.id}>{a.name}</option>)}
          </select>
          <label className={`inline-flex h-9 items-center gap-2 rounded-lg border border-line px-3 text-[13px] ${appId ? 'cursor-pointer hover:bg-panel2' : 'opacity-50'}`}>
            <Upload className="h-3.5 w-3.5" />{upload.isPending ? 'Checking…' : 'Upload file'}
            <input type="file" className="sr-only" disabled={!appId || upload.isPending} accept=".json,.txt,.lock,.csproj"
              onChange={(e) => { const file = e.target.files?.[0]; if (file) upload.mutate(file); e.target.value = '' }} />
          </label>
        </div>
      )}
      {q.data?.map((m) => (
        <div key={m.id} className="mt-2 flex flex-wrap items-center gap-2 border-t border-line pt-2 text-xs">
          <span className="font-medium">{m.fileName}</span>
          <span className="text-muted">{apps.data?.find((a) => a.id === m.applicationId)?.name} · {m.packageCount} packages · {m.openFindings} open{m.scannedAt && ` · checked ${timeAgo(m.scannedAt)}`}</span>
          {m.scanError && <span className="text-red-500">{m.scanError}</span>}
          {writer && <button className="ml-auto text-muted hover:text-red-500" aria-label={`Remove ${m.fileName}`} onClick={() => { if (confirm(`Remove ${m.fileName} and its findings?`)) remove.mutate(m.id) }}><Trash2 className="h-3.5 w-3.5" /></button>}
        </div>
      ))}
    </Card>
  )
}
