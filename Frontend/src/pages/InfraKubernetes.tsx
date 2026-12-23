import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import clsx from 'clsx'
import { Trash2 } from 'lucide-react'
import { useMemo, useState } from 'react'
import { Link, useNavigate, useParams } from 'react-router-dom'
import { Badge, Button, Card, EmptyState, ErrorState, Skeleton, selectClass, timeAgo } from '../components/ui'
import { api, errorMessage } from '../lib/api'
import { LIVE } from '../lib/live'
import { formatBytes } from '../lib/infra'
import { InfraRules } from '../lib/infraRules'
import type { KubernetesCluster, KubernetesClusterDetail } from '../lib/infraTypes'
import { canWrite, useAuth } from '../store/auth'
import { toast } from '../store/ui'
import { Stat, StatusBadge, UsageBar, td, th, useInfraApp } from './InfraShared'

function Loading() {
  return <Card className="p-4"><Skeleton className="h-40 w-full" /></Card>
}

export function KubernetesTab() {
  const { app, search } = useInfraApp()
  const q = useQuery({
    queryKey: ['infra-clusters', app],
    queryFn: async () => (await api.get<KubernetesCluster[]>('/infra/kubernetes/clusters', { params: { applicationId: app } })).data,
    meta: LIVE,
  })
  if (q.isLoading) return <Loading />
  if (q.error) return <Card><ErrorState message={errorMessage(q.error)} onRetry={() => void q.refetch()} /></Card>
  if (!q.data?.length)
    return (
      <Card>
        <EmptyState title="No Kubernetes clusters" hint="Deploy the agent inside a cluster (Agent/deploy/kubernetes.yaml) and it will report nodes, pods and workloads."
          action={<Link to={`/infrastructure/setup${search}`}><Button>See setup</Button></Link>} />
      </Card>
    )
  return (
    <Card className="overflow-x-auto p-0">
      <table className="w-full">
        <thead><tr><th className={th}>Status</th><th className={th}>Cluster</th><th className={th}>Nodes ready</th><th className={th}>Pods</th><th className={th}>Workloads</th><th className={th}>Namespaces</th><th className={th}>Last report</th></tr></thead>
        <tbody>
          {q.data.map((c) => (
            <tr key={c.id} className="border-t border-line hover:bg-panel2">
              <td className={td}><StatusBadge status={c.status} /></td>
              <td className={td}>
                <Link to={`/infrastructure/kubernetes/${c.id}${search}`} className="font-medium text-accent hover:underline">{c.name}</Link>
                <div className="text-[11px] text-muted">{c.version ?? ''}</div>
              </td>
              <td className={td}>{c.status === 'stale' ? '—' : <span className={clsx(c.nodesReady < c.nodeCount && 'text-red-500')}>{c.nodesReady} / {c.nodeCount}</span>}</td>
              <td className={td}>{c.podCount}{c.podsUnhealthy > 0 && <> <Badge tone="red">{c.podsUnhealthy} unhealthy</Badge></>}</td>
              <td className={td}>{c.workloads}{c.workloadsDegraded > 0 && <> <Badge tone="amber">{c.workloadsDegraded} degraded</Badge></>}</td>
              <td className={td}>{c.namespaces}</td>
              <td className={td}>{timeAgo(c.lastSeenAt)}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </Card>
  )
}

type Section = 'nodes' | 'workloads' | 'pods'

export function KubernetesDetailPage() {
  const { id } = useParams()
  const { search } = useInfraApp()
  const navigate = useNavigate()
  const qc = useQueryClient()
  const user = useAuth((s) => s.user)
  const [section, setSection] = useState<Section>('pods')
  const [ns, setNs] = useState('')
  const [text, setText] = useState('')
  const [onlyBad, setOnlyBad] = useState(false)

  const q = useQuery({
    queryKey: ['infra-cluster', id],
    queryFn: async () => (await api.get<KubernetesClusterDetail>(`/infra/kubernetes/clusters/${id}`)).data,
    meta: LIVE,
  })
  const remove = useMutation({
    mutationFn: async () => api.delete(`/infra/kubernetes/clusters/${id}`),
    onSuccess: () => { toast.success('Cluster removed'); void qc.invalidateQueries({ queryKey: ['infra-clusters'] }); navigate(`/infrastructure/kubernetes${search}`) },
    onError: (e) => toast.error(errorMessage(e)),
  })

  const snap = q.data?.snapshot
  const namespaces = useMemo(() => [...new Set((snap?.pods ?? []).map((p) => p.namespace))].sort(), [snap])
  const pods = useMemo(() => {
    const t = text.trim().toLowerCase()
    return (snap?.pods ?? [])
      .filter((p) => (!ns || p.namespace === ns) && (!onlyBad || !InfraRules.podHealthy(p)) && (!t || p.name.toLowerCase().includes(t) || (p.node ?? '').toLowerCase().includes(t) || (p.ownerName ?? '').toLowerCase().includes(t)))
      .sort((a, b) => Number(InfraRules.podHealthy(a)) - Number(InfraRules.podHealthy(b)) || b.restarts - a.restarts || a.name.localeCompare(b.name))
  }, [snap, ns, text, onlyBad])
  const workloads = useMemo(
    () => [...(snap?.workloads ?? [])].filter((w) => !ns || w.namespace === ns).sort((a, b) => Number(a.ready >= a.desired) - Number(b.ready >= b.desired) || a.namespace.localeCompare(b.namespace) || a.name.localeCompare(b.name)),
    [snap, ns],
  )

  if (q.isLoading) return <Loading />
  if (q.error) return <Card><ErrorState message={errorMessage(q.error)} onRetry={() => void q.refetch()} /></Card>
  const c = q.data!.cluster

  return (
    <div className="space-y-3">
      <div className="flex flex-wrap items-start justify-between gap-3">
        <div>
          <Link to={`/infrastructure/kubernetes${search}`} className="text-[12px] text-muted hover:text-fg">← All clusters</Link>
          <div className="flex items-center gap-2"><h2 className="text-base font-semibold">{c.name}</h2><StatusBadge status={c.status} /></div>
          <div className="text-[12px] text-muted">{c.version ?? 'unknown version'} · last report {timeAgo(c.lastSeenAt)}</div>
        </div>
        {canWrite(user) && (
          <Button variant="danger" aria-label={`Remove ${c.name}`} loading={remove.isPending}
            onClick={() => { if (confirm(`Remove cluster ${c.name}? A running collector will register it again.`)) remove.mutate() }}>
            <Trash2 className="h-3.5 w-3.5" /> Remove
          </Button>
        )}
      </div>
      {c.status === 'stale' && (
        <div role="alert" className="rounded-md border border-amber-500/40 bg-amber-500/10 p-3 text-[13px] text-amber-700 dark:text-amber-300">
          The cluster collector has not reported since {new Date(c.lastSeenAt).toLocaleString()}. Values are from the last report.
        </div>
      )}
      <div className="grid grid-cols-2 gap-3 md:grid-cols-4">
        <Stat label="Nodes ready" value={`${c.nodesReady} / ${c.nodeCount}`} tone={c.nodesReady < c.nodeCount ? 'red' : undefined} />
        <Stat label="Pods" value={c.podCount} hint={`${c.namespaces} namespaces`} />
        <Stat label="Unhealthy pods" value={c.podsUnhealthy} tone={c.podsUnhealthy ? 'red' : undefined} />
        <Stat label="Degraded workloads" value={c.workloadsDegraded} hint={`of ${c.workloads}`} tone={c.workloadsDegraded ? 'amber' : undefined} />
      </div>

      {!snap ? <Card><EmptyState title="No detail yet" /></Card> : (
        <>
          <div className="flex flex-wrap items-center gap-2">
            <div className="flex rounded-md border border-line p-0.5" role="group" aria-label="Section">
              {(['pods', 'workloads', 'nodes'] as const).map((s) => (
                <button key={s} aria-pressed={section === s} onClick={() => setSection(s)} className={clsx('h-7 rounded px-3 text-[13px] capitalize', section === s ? 'bg-panel2 text-fg' : 'text-muted hover:text-fg')}>{s}</button>
              ))}
            </div>
            {section !== 'nodes' && (
              <select value={ns} onChange={(e) => setNs(e.target.value)} aria-label="Namespace" className={selectClass}>
                <option value="">All namespaces</option>
                {namespaces.map((n) => <option key={n}>{n}</option>)}
              </select>
            )}
            {section === 'pods' && (
              <>
                <input value={text} onChange={(e) => setText(e.target.value)} placeholder="Search pod, node or owner" aria-label="Search pods" className="h-8 w-56 rounded-md border border-line bg-panel px-2 text-[13px]" />
                <label className="flex items-center gap-1.5 text-[13px]"><input type="checkbox" checked={onlyBad} onChange={(e) => setOnlyBad(e.target.checked)} /> Only unhealthy</label>
              </>
            )}
          </div>

          {section === 'nodes' && (
            <Card className="overflow-x-auto p-0">
              <table className="w-full">
                <thead><tr><th className={th}>Node</th><th className={th}>Ready</th><th className={th}>CPU</th><th className={th}>Memory</th><th className={th}>Pods</th><th className={th}>Pressure</th></tr></thead>
                <tbody>
                  {snap.nodes.map((n) => (
                    <tr key={n.name} className="border-t border-line">
                      <td className={td}><div className="font-medium">{n.name}</div><div className="text-[11px] text-muted">{[n.roles, n.kubeletVersion].filter(Boolean).join(' · ')}</div></td>
                      <td className={td}><Badge tone={n.ready ? 'green' : 'red'}>{n.ready ? 'ready' : 'not ready'}</Badge></td>
                      <td className={clsx(td, 'w-44')}>
                        {n.cpuUsageCores != null && n.cpuCapacityCores > 0 ? <><UsageBar percent={(100 * n.cpuUsageCores) / n.cpuCapacityCores} label={`CPU ${n.name}`} /><div className="text-[11px] text-muted">{n.cpuUsageCores.toFixed(2)} of {n.cpuCapacityCores} cores</div></> : <span className="text-muted">{n.cpuCapacityCores} cores</span>}
                      </td>
                      <td className={clsx(td, 'w-44')}>
                        {n.memoryUsageBytes != null && n.memoryCapacityBytes > 0 ? <><UsageBar percent={(100 * n.memoryUsageBytes) / n.memoryCapacityBytes} label={`Memory ${n.name}`} /><div className="text-[11px] text-muted">{formatBytes(n.memoryUsageBytes)} of {formatBytes(n.memoryCapacityBytes)}</div></> : <span className="text-muted">{formatBytes(n.memoryCapacityBytes)}</span>}
                      </td>
                      <td className={td}>{n.podCount} / {n.podCapacity}</td>
                      <td className={clsx(td, n.pressure && 'text-amber-500')}>{n.pressure ?? '—'}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </Card>
          )}

          {section === 'workloads' && (
            <Card className="overflow-x-auto p-0">
              {!workloads.length ? <EmptyState title="No workloads" /> : (
                <table className="w-full">
                  <thead><tr><th className={th}>Workload</th><th className={th}>Namespace</th><th className={th}>Ready</th></tr></thead>
                  <tbody>
                    {workloads.map((w) => (
                      <tr key={`${w.namespace}/${w.kind}/${w.name}`} className="border-t border-line">
                        <td className={td}><span className="font-medium">{w.name}</span> <Badge>{w.kind}</Badge></td>
                        <td className={td}>{w.namespace}</td>
                        <td className={td}><Badge tone={w.ready >= w.desired ? 'green' : w.ready === 0 ? 'red' : 'amber'}>{w.ready} / {w.desired}</Badge></td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              )}
            </Card>
          )}

          {section === 'pods' && (
            <Card className="overflow-x-auto p-0">
              {!pods.length ? <EmptyState title="No pods match" /> : (
                <table className="w-full">
                  <thead><tr><th className={th}>Pod</th><th className={th}>Phase</th><th className={th}>Ready</th><th className={th}>Restarts</th><th className={th}>Node</th><th className={th}>Usage</th></tr></thead>
                  <tbody>
                    {pods.slice(0, 500).map((p) => {
                      const ok = InfraRules.podHealthy(p)
                      return (
                        <tr key={`${p.namespace}/${p.name}`} className="border-t border-line">
                          <td className={td}>
                            <div className="font-medium">{p.name}</div>
                            <div className="text-[11px] text-muted">{p.namespace}{p.ownerName ? ` · ${p.ownerKind} ${p.ownerName}` : ''}</div>
                          </td>
                          <td className={td}><Badge tone={ok ? 'green' : p.phase === 'Pending' ? 'amber' : 'red'}>{p.phase}</Badge>{p.reason && <div className="text-[11px] text-red-500">{p.reason}</div>}</td>
                          <td className={td}>{p.readyContainers} / {p.totalContainers}</td>
                          <td className={clsx(td, p.restarts >= 5 && 'text-amber-500')}>{p.restarts}</td>
                          <td className={clsx(td, 'text-muted')}>{p.node ?? '—'}</td>
                          <td className={clsx(td, 'whitespace-nowrap text-[12px] text-muted')}>{p.cpuCores != null ? `${(p.cpuCores * 1000).toFixed(0)}m` : '—'} · {p.memoryBytes != null ? formatBytes(p.memoryBytes) : '—'}</td>
                        </tr>
                      )
                    })}
                  </tbody>
                </table>
              )}
              {pods.length > 500 && <p className="border-t border-line p-2 text-center text-[12px] text-muted">Showing the first 500 of {pods.length}. Narrow with the filters.</p>}
            </Card>
          )}
        </>
      )}
    </div>
  )
}
