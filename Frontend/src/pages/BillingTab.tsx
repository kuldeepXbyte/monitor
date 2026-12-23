import { useQuery } from '@tanstack/react-query'
import { Link } from 'react-router-dom'
import { canAdminister, useAuth } from '../store/auth'
import { MyInvoices } from './Invoices'
import { Badge, Card, ErrorState, Skeleton } from '../components/ui'
import { api, errorMessage } from '../lib/api'
import type { Billing, PlanLimits } from '../lib/types'

const lim = (n: number | null, unit = '') => (n === null ? 'Unlimited' : `${n.toLocaleString()}${unit}`)

function UsageRow({ label, used, max }: { label: string; used: number; max: number | null }) {
  const pct = max ? Math.min(100, Math.round((used / max) * 100)) : 0
  return (
    <div>
      <div className="mb-1 flex justify-between text-[13px]">
        <span>{label}</span>
        <span className="text-muted">{used.toLocaleString()} / {lim(max)}</span>
      </div>
      <div className="h-1.5 overflow-hidden rounded bg-panel2">
        <div className={`h-full ${pct >= 100 ? 'bg-red-500' : pct >= 80 ? 'bg-amber-500' : 'bg-accent'}`} style={{ width: `${max ? pct : 0}%` }} />
      </div>
    </div>
  )
}

const FEATURES: { label: string; key: keyof PlanLimits; unit?: string }[] = [
  { label: 'Team members', key: 'members' },
  { label: 'Applications', key: 'applications' },
  { label: 'Hosts', key: 'hosts' },
  { label: 'Log retention', key: 'logRetentionDays', unit: ' days' },
]

/** The organization's plan, what it uses against that plan, and the plans on offer. Plans are assigned by dSecure staff after purchase. */
export function BillingTab() {
  const admin = canAdminister(useAuth((s) => s.user))
  const q = useQuery({ queryKey: ['billing'], queryFn: async () => (await api.get<Billing>('/billing')).data })
  if (q.isLoading) return <Skeleton className="h-48 w-full" />
  if (q.isError || !q.data) return <ErrorState message={errorMessage(q.error)} onRetry={() => void q.refetch()} />
  const b = q.data
  const tone = b.status === 'Expired' ? 'red' : b.status === 'Trial' ? 'amber' : 'green'

  return (
    <div className="space-y-4">
      <Card className="space-y-4 p-4">
        <div className="flex flex-wrap items-center gap-2">
          <h2 className="text-sm font-semibold">{b.planName}</h2>
          <Badge tone={tone}>{b.status === 'Expired' ? 'expired' : b.status === 'Trial' ? 'trial' : 'active'}</Badge>
        </div>
        <p className="text-[13px] text-muted">
          {b.status === 'Expired'
            ? `Your plan ended ${new Date(b.endsAt!).toLocaleDateString()}. Data collection and the console are paused; your data is kept.`
            : b.endsAt
              ? `${b.status === 'Trial' ? 'Free trial' : 'Current period'} ends ${new Date(b.endsAt).toLocaleDateString()} (${b.daysLeft} ${b.daysLeft === 1 ? 'day' : 'days'} left).`
              : 'No end date.'}
        </p>
        <div className="grid gap-3 sm:grid-cols-3">
          <UsageRow label="Members" used={b.usage.members} max={b.limits.members} />
          <UsageRow label="Applications" used={b.usage.applications} max={b.limits.applications} />
          <UsageRow label="Hosts" used={b.usage.hosts} max={b.limits.hosts} />
        </div>
        <p className="text-[12px] text-muted">Log retention on this plan: {lim(b.limits.logRetentionDays, ' days')}.</p>
      </Card>

      <div className="grid gap-3 md:grid-cols-3">
        {b.plans.map((p) => (
          <Card key={p.plan} className={`space-y-3 p-4 ${p.plan === b.plan ? 'ring-1 ring-accent' : ''}`}>
            <div className="flex items-center justify-between">
              <h3 className="text-sm font-semibold">{p.name}</h3>
              {p.plan === b.plan && <Badge tone="blue">current</Badge>}
            </div>
            <ul className="space-y-1 text-[13px]">
              {FEATURES.map((f) => (
                <li key={f.key} className="flex justify-between">
                  <span className="text-muted">{f.label}</span>
                  <span>{lim(p.limits[f.key], f.unit)}</span>
                </li>
              ))}
            </ul>
          </Card>
        ))}
      </div>

      <Card className="flex flex-wrap items-center justify-between gap-3 p-4 text-[13px]">
        <span className="text-muted">To upgrade, downgrade or cancel, send us a billing request. Your plan is switched as soon as we confirm it; no reinstall is needed.</span>
        <Link to="/support?new=billing" className="text-accent hover:underline">Request a plan change</Link>
        {b.contactUrl && /^(https?:\/\/|mailto:)/i.test(b.contactUrl) && (
          <a href={b.contactUrl} target="_blank" rel="noopener noreferrer" className="rounded-md bg-accent px-3 py-1.5 text-[13px] font-medium text-accent-fg hover:opacity-90">
            Contact sales
          </a>
        )}
      </Card>

      {admin && (
        <div>
          <h2 className="mb-2 text-sm font-semibold">Invoices</h2>
          <MyInvoices />
        </div>
      )}
    </div>
  )
}
