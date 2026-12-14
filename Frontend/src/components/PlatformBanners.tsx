import { useQuery, useQueryClient } from '@tanstack/react-query'
import clsx from 'clsx'
import { AlertTriangle, CreditCard, Eye, Megaphone, Wrench } from 'lucide-react'
import { useNavigate } from 'react-router-dom'
import { api, exitImpersonation } from '../lib/api'
import type { Announcement } from '../lib/adminTypes'
import type { Billing } from '../lib/types'
import { useAuth } from '../store/auth'
import { useGate } from '../store/gate'
import { Button } from './ui'

const TONE = {
  Info: 'border-sky-500/30 bg-sky-500/10 text-sky-700 dark:text-sky-300',
  Warning: 'border-amber-500/30 bg-amber-500/10 text-amber-700 dark:text-amber-300',
  Critical: 'border-red-500/30 bg-red-500/10 text-red-700 dark:text-red-300',
} as const

/** Everything the platform can put above the page: support-session notice, maintenance notice, announcements. */
export function PlatformBanners() {
  const user = useAuth((s) => s.user)
  const gate = useGate()
  const qc = useQueryClient()
  const navigate = useNavigate()
  const announcements = useQuery({
    queryKey: ['announcements'],
    queryFn: async () => (await api.get<Announcement[]>('/announcements')).data,
    refetchInterval: 5 * 60_000,
    enabled: !user?.impersonatedBy,
  })

  // Trial countdown: shown from 7 days before the end, so nobody is surprised by the lock.
  const billing = useQuery({
    queryKey: ['billing'],
    queryFn: async () => (await api.get<Billing>('/billing')).data,
    refetchInterval: 10 * 60_000,
    enabled: !user?.impersonatedBy,
    retry: false,
  })
  const trialEnding = billing.data?.status === 'Trial' && (billing.data.daysLeft ?? 99) <= 7

  async function exit() {
    qc.clear() // never leave the customer's cached data in the admin's session
    await exitImpersonation()
    navigate('/admin/customers', { replace: true })
  }

  return (
    <div className="shrink-0">
      {user?.impersonatedBy && (
        <div role="status" className="flex items-center gap-3 border-b border-fuchsia-500/40 bg-fuchsia-500/15 px-4 py-2 text-[13px] text-fuchsia-700 dark:text-fuchsia-300">
          <Eye className="h-4 w-4 shrink-0" aria-hidden />
          <span className="min-w-0 flex-1">
            Support session: viewing as <b>{user.email}</b> ({user.organizationName}) read-only. Everything you open here is recorded and visible to the customer.
          </span>
          <Button onClick={() => void exit()}>Exit support session</Button>
        </div>
      )}
      {gate.code === 'maintenance' && (
        <div role="alert" className="flex items-center gap-3 border-b border-amber-500/40 bg-amber-500/15 px-4 py-2 text-[13px] text-amber-700 dark:text-amber-300">
          <Wrench className="h-4 w-4 shrink-0" aria-hidden />
          <span className="min-w-0 flex-1">{gate.message}</span>
          <Button variant="ghost" onClick={() => { gate.clear(); qc.invalidateQueries() }}>Retry</Button>
        </div>
      )}
      {trialEnding && (
        <div role="status" className="flex items-center gap-3 border-b border-amber-500/40 bg-amber-500/15 px-4 py-2 text-[13px] text-amber-700 dark:text-amber-300">
          <CreditCard className="h-4 w-4 shrink-0" aria-hidden />
          <span className="min-w-0 flex-1">
            Your free trial ends in <b>{billing.data!.daysLeft} {billing.data!.daysLeft === 1 ? 'day' : 'days'}</b>. Choose a plan to keep your data flowing.
          </span>
          <Button onClick={() => navigate('/settings?tab=billing')}>View plans</Button>
        </div>
      )}
      {(announcements.data ?? []).map((a) => (
        <div key={a.id} className={clsx('flex items-start gap-3 border-b px-4 py-2 text-[13px]', TONE[a.severity])}>
          {a.severity === 'Info' ? <Megaphone className="mt-0.5 h-4 w-4 shrink-0" aria-hidden /> : <AlertTriangle className="mt-0.5 h-4 w-4 shrink-0" aria-hidden />}
          <span className="min-w-0 flex-1"><b>{a.title}</b> · {a.body}</span>
        </div>
      ))}
    </div>
  )
}

/** Replaces the page when the organization is suspended: nothing in it can work, so say why instead of showing errors. */
export function SuspendedNotice({ onSwitch, onLogout }: { onSwitch: () => void; onLogout: () => void }) {
  const message = useGate((s) => s.message)
  return (
    <div className="mx-auto mt-16 max-w-md rounded-lg border border-red-500/30 bg-red-500/10 p-6 text-center">
      <AlertTriangle className="mx-auto mb-3 h-8 w-8 text-red-500" aria-hidden />
      <h1 className="mb-1 text-base font-semibold">Organization suspended</h1>
      <p className="mb-4 text-[13px] text-muted">{message}</p>
      <div className="flex justify-center gap-2">
        <Button onClick={onSwitch}>Switch organization</Button>
        <Button variant="ghost" onClick={onLogout}>Sign out</Button>
      </div>
    </div>
  )
}

/** Replaces the page when the organization has no valid plan (trial over, paid period ended). */
export function PlanRequiredNotice({ onPlans, onSwitch, onLogout }: { onPlans: () => void; onSwitch: () => void; onLogout: () => void }) {
  const message = useGate((s) => s.message)
  return (
    <div className="mx-auto mt-16 max-w-md rounded-lg border border-amber-500/30 bg-amber-500/10 p-6 text-center">
      <CreditCard className="mx-auto mb-3 h-8 w-8 text-amber-500" aria-hidden />
      <h1 className="mb-1 text-base font-semibold">A plan is required</h1>
      <p className="mb-4 text-[13px] text-muted">{message} Your data is kept; it becomes available again as soon as a plan is active.</p>
      <div className="flex justify-center gap-2">
        <Button variant="primary" onClick={onPlans}>View plans</Button>
        <Button onClick={onSwitch}>Switch organization</Button>
        <Button variant="ghost" onClick={onLogout}>Sign out</Button>
      </div>
    </div>
  )
}
