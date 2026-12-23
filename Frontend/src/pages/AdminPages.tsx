import { RevenueTab } from './Invoices'
import { Tickets } from './SupportPage'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import clsx from 'clsx'
import { Building2, Search, Users } from 'lucide-react'
import { useState, type ReactNode } from 'react'
import { Bar, BarChart, CartesianGrid, Line, LineChart, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts'
import { Link, Navigate, Route, Routes, useNavigate } from 'react-router-dom'
import { Badge, Button, Card, EmptyState, ErrorState, Field, Modal, PageHeader, Skeleton, selectClass, timeAgo } from '../components/ui'
import { api, errorMessage } from '../lib/api'
import type {
  AdminMe, AdminOrg, AdminOrgDetail, AdminOverview, AdminSystem, AdminUsageReport, AdminUser, AdminUserDetail, Announcement,
  AnnouncementSeverity, PlatformAuditPage,
} from '../lib/adminTypes'
import type { AuthResponse, Paged } from '../lib/types'
import { useAuth } from '../store/auth'
import { toast } from '../store/ui'

const n = (v: number) => v.toLocaleString()
const bytes = (b: number) => {
  if (b < 1024) return `${b} B`
  const u = ['KB', 'MB', 'GB', 'TB']
  let i = -1
  let v = b
  do { v /= 1024; i++ } while (v >= 1024 && i < u.length - 1)
  return `${v.toFixed(v < 10 ? 1 : 0)} ${u[i]}`
}
const duration = (s: number) => {
  if (s < 90) return `${Math.round(s)} s`
  if (s < 5400) return `${Math.round(s / 60)} min`
  if (s < 172_800) return `${(s / 3600).toFixed(1)} h`
  return `${(s / 86_400).toFixed(1)} d`
}
const day = (iso: string) => new Date(iso).toLocaleDateString([], { month: 'short', day: 'numeric' })

/** The platform operator's console. Only rendered for super admins; the API enforces the same rule on every call. */
export default function AdminPages() {
  const user = useAuth((s) => s.user)
  const me = useQuery({
    queryKey: ['admin-me'],
    queryFn: async () => (await api.get<AdminMe>('/admin/me')).data,
    enabled: !!user?.isSuperAdmin && !user.impersonatedBy,
  })

  if (!user?.isSuperAdmin || user.impersonatedBy) return <Navigate to="/overview" replace />
  if (me.isLoading) return <Skeleton className="h-6 w-48" />
  if (me.error) return <ErrorState message={errorMessage(me.error)} onRetry={() => void me.refetch()} />
  if (!me.data?.allowed)
    return (
      <Card className="mx-auto mt-10 max-w-lg p-6">
        <h1 className="mb-2 text-base font-semibold">Turn on two-factor authentication first</h1>
        <p className="mb-4 text-[13px] text-muted">
          The platform admin portal can see every customer, so it is only available to accounts that have two-factor authentication enabled.
        </p>
        <Link to="/settings?tab=security"><Button variant="primary">Set up two-factor authentication</Button></Link>
      </Card>
    )

  return (
    <div className="space-y-4">
      <Routes>
        <Route index element={<AdminPage title="Platform admin overview" subtitle="Platform-wide status, growth and ingestion."><OverviewTab /></AdminPage>} />
        <Route path="customers" element={<AdminPage title="Customers & users" subtitle="Create and manage organizations and customer accounts."><CustomersTab /></AdminPage>} />
        <Route path="usage" element={<AdminPage title="Subscriptions & usage" subtitle="Plans, storage and platform usage."><UsageTab /></AdminPage>} />
        <Route path="system" element={<AdminPage title="System health" subtitle="Service health, workers, queues and maintenance controls."><SystemTab /></AdminPage>} />
        <Route path="announcements" element={<AdminPage title="Announcements" subtitle="Publish platform notices for customer organizations."><AnnouncementsTab /></AdminPage>} />
        <Route path="revenue" element={<AdminPage title="Invoices & revenue" subtitle="Raise invoices, record payments and see what has been paid."><RevenueTab /></AdminPage>} />
        <Route path="tickets" element={<AdminPage title="Support requests" subtitle="Answer customers' questions and billing requests."><Tickets staff /></AdminPage>} />
        <Route path="audit" element={<AdminPage title="Audit log" subtitle="Review platform-wide administrative activity."><AuditTab /></AdminPage>} />
        <Route path="*" element={<Navigate to="/admin" replace />} />
      </Routes>
    </div>
  )
}

function AdminPage({ title, subtitle, children }: { title: string; subtitle: string; children: ReactNode }) {
  return (
    <>
      <PageHeader title={title} subtitle={subtitle} />
      {children}
    </>
  )
}

// ---------------------------------------------------------------------------------------------- shared bits

function Stat({ label, value, hint, tone }: { label: string; value: ReactNode; hint?: string; tone?: 'red' }) {
  return (
    <Card className="p-3">
      <div className="text-[11px] uppercase tracking-wide text-muted">{label}</div>
      <div className={clsx('font-mono text-xl font-semibold tabular-nums', tone === 'red' && 'text-red-500')}>{value}</div>
      {hint && <div className="text-[11px] text-muted">{hint}</div>}
    </Card>
  )
}

function Loading() {
  return <Card className="p-4"><Skeleton className="h-40 w-full" /></Card>
}

const th = 'px-3 py-2 text-left text-[11px] font-medium uppercase tracking-wide text-muted'
const td = 'px-3 py-2 align-top text-[13px]'

/** Asks for the written reason that every sensitive action requires (it is stored in the audit log). */
function ReasonDialog({ title, intro, confirmLabel, minLength = 5, danger, onClose, onConfirm }: {
  title: string; intro: ReactNode; confirmLabel: string; minLength?: number; danger?: boolean
  onClose: () => void; onConfirm: (reason: string) => Promise<unknown>
}) {
  const [reason, setReason] = useState('')
  const m = useMutation({ mutationFn: () => onConfirm(reason.trim()), onSuccess: onClose, onError: (e) => toast.error(errorMessage(e)) })
  const ok = reason.trim().length >= minLength
  return (
    <Modal title={title} onClose={onClose}>
      <div className="space-y-3">
        <p className="text-[13px] text-muted">{intro}</p>
        <label className="block text-[13px]">
          <span className="mb-1 block text-muted">Reason (recorded in the audit log, min. {minLength} characters)</span>
          <textarea value={reason} onChange={(e) => setReason(e.target.value)} rows={3} maxLength={500} className="w-full rounded-md border border-line bg-panel p-2 text-[13px]" />
        </label>
        <div className="flex justify-end gap-2">
          <Button variant="ghost" onClick={onClose}>Cancel</Button>
          <Button variant={danger ? 'danger' : 'primary'} disabled={!ok} loading={m.isPending} onClick={() => m.mutate()}>{confirmLabel}</Button>
        </div>
      </div>
    </Modal>
  )
}

function PasswordDialog({ email, onClose, onConfirm }: { email: string; onClose: () => void; onConfirm: (password: string, reason: string) => Promise<unknown> }) {
  const [password, setPassword] = useState('')
  const [confirm, setConfirm] = useState('')
  const [reason, setReason] = useState('')
  const m = useMutation({
    mutationFn: () => onConfirm(password, reason.trim()),
    onSuccess: onClose,
    onError: (e) => toast.error(errorMessage(e)),
  })
  const ok = password.length >= 8 && password === confirm && reason.trim().length >= 5
  return (
    <Modal title="Reset password" onClose={onClose}>
      <div className="space-y-3">
        <p className="text-[13px] text-muted">Set a new password for <b>{email}</b>. The user will be signed out everywhere.</p>
        <Field label="New password" type="password" value={password} minLength={8} maxLength={128} onChange={(e) => setPassword(e.target.value)} />
        <Field label="Confirm password" type="password" value={confirm} maxLength={128} onChange={(e) => setConfirm(e.target.value)} />
        <label className="block text-[13px]">
          <span className="mb-1 block text-muted">Reason (recorded in the audit log, min. 5 characters)</span>
          <textarea value={reason} onChange={(e) => setReason(e.target.value)} rows={3} maxLength={500} className="w-full rounded-md border border-line bg-panel p-2 text-[13px]" />
        </label>
        {confirm && password !== confirm && <div className="text-[12px] text-red-500">Passwords do not match.</div>}
        <div className="flex justify-end gap-2">
          <Button variant="ghost" onClick={onClose}>Cancel</Button>
          <Button variant="danger" disabled={!ok} loading={m.isPending} onClick={() => m.mutate()}>Reset password</Button>
        </div>
      </div>
    </Modal>
  )
}

function EditUserDialog({ user, onClose, onSaved }: { user: AdminUser; onClose: () => void; onSaved: (email: string, displayName: string) => Promise<unknown> }) {
  const [email, setEmail] = useState(user.email)
  const [displayName, setDisplayName] = useState(user.displayName)
  const save = useMutation({ mutationFn: () => onSaved(email, displayName), onSuccess: onClose, onError: (e) => toast.error(errorMessage(e)) })
  return (
    <Modal title="Edit user" onClose={onClose}>
      <div className="space-y-3">
        <Field label="Email" type="email" value={email} onChange={(e) => setEmail(e.target.value)} />
        <Field label="Display name" value={displayName} onChange={(e) => setDisplayName(e.target.value)} />
        <div className="flex justify-end gap-2"><Button variant="ghost" onClick={onClose}>Cancel</Button><Button disabled={!email.trim() || !displayName.trim()} loading={save.isPending} onClick={() => save.mutate()}>Save</Button></div>
      </div>
    </Modal>
  )
}

function Pager({ page, pageSize, total, onPage }: { page: number; pageSize: number; total: number; onPage: (p: number) => void }) {
  const pages = Math.max(1, Math.ceil(total / pageSize))
  return (
    <div className="flex items-center justify-between border-t border-line px-3 py-2 text-[12px] text-muted">
      <span>{n(total)} total</span>
      <div className="flex items-center gap-2">
        <Button variant="ghost" disabled={page <= 1} onClick={() => onPage(page - 1)}>Previous</Button>
        <span>Page {page} of {pages}</span>
        <Button variant="ghost" disabled={page >= pages} onClick={() => onPage(page + 1)}>Next</Button>
      </div>
    </div>
  )
}

// ---------------------------------------------------------------------------------------------- overview

function OverviewTab() {
  const q = useQuery({ queryKey: ['admin-overview'], queryFn: async () => (await api.get<AdminOverview>('/admin/overview')).data, refetchInterval: 60_000 })
  if (q.isLoading) return <Loading />
  if (q.error) return <ErrorState message={errorMessage(q.error)} onRetry={() => void q.refetch()} />
  const o = q.data!
  const growth = o.customerGrowth.map((d, i) => ({ day: day(d.day), customers: d.count, organizations: o.organizationGrowth[i]?.count ?? 0 }))
  const ingest = o.ingestionByHour.map((h) => ({ hour: new Date(h.hour).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }), logs: h.logs, spans: h.spans, metrics: h.metricPoints }))
  return (
    <div className="space-y-3">
      <div className="grid grid-cols-2 gap-3 md:grid-cols-4">
        <Stat label="Customers" value={n(o.customers)} hint={`${n(o.verifiedCustomers)} verified · ${n(o.disabledCustomers)} disabled`} />
        <Stat label="New customers" value={n(o.newCustomers7d)} hint={`last 7 days · ${n(o.newCustomers30d)} in 30 days`} />
        <Stat label="Organizations" value={n(o.organizations)} hint={`${n(o.activeOrganizations7d)} sent data in 7 days`} />
        <Stat label="Suspended" value={n(o.suspendedOrganizations)} tone={o.suspendedOrganizations ? 'red' : undefined} hint={`${n(o.newOrganizations30d)} new organizations in 30 days`} />
        <Stat label="Logs (24 h)" value={n(o.ingestion24h.logs)} />
        <Stat label="Spans (24 h)" value={n(o.ingestion24h.spans)} />
        <Stat label="Metric points (24 h)" value={n(o.ingestion24h.metricPoints)} />
        <Stat label="Open incidents" value={n(o.openIncidents)} hint={`${n(o.firingRules)} alert rules firing`} tone={o.openIncidents ? 'red' : undefined} />
      </div>
      <Card className="p-4">
        <div className="mb-2 text-[11px] uppercase tracking-wide text-muted">Sign-ups and new organizations · last 30 days</div>
        <div className="h-52" role="img" aria-label="Line chart of daily sign-ups and new organizations">
          <ResponsiveContainer width="100%" height="100%">
            <LineChart data={growth} margin={{ top: 4, right: 8, bottom: 0, left: 0 }}>
              <CartesianGrid stroke="var(--line)" vertical={false} />
              <XAxis dataKey="day" stroke="var(--muted)" fontSize={10} tickLine={false} interval={4} />
              <YAxis stroke="var(--muted)" fontSize={10} tickLine={false} allowDecimals={false} width={32} />
              <Tooltip contentStyle={{ background: 'var(--panel)', border: '1px solid var(--line)', fontSize: 12 }} />
              <Line type="monotone" dataKey="customers" name="Customers" stroke="#38bdf8" strokeWidth={2} dot={false} />
              <Line type="monotone" dataKey="organizations" name="Organizations" stroke="#a78bfa" strokeWidth={2} dot={false} />
            </LineChart>
          </ResponsiveContainer>
        </div>
      </Card>
      <Card className="p-4">
        <div className="mb-2 text-[11px] uppercase tracking-wide text-muted">Platform-wide ingestion · last 24 hours</div>
        <div className="h-52" role="img" aria-label="Stacked bar chart of hourly ingestion">
          <ResponsiveContainer width="100%" height="100%">
            <BarChart data={ingest} margin={{ top: 4, right: 8, bottom: 0, left: 0 }}>
              <CartesianGrid stroke="var(--line)" vertical={false} />
              <XAxis dataKey="hour" stroke="var(--muted)" fontSize={10} tickLine={false} interval={2} />
              <YAxis stroke="var(--muted)" fontSize={10} tickLine={false} width={44} tickFormatter={(v: number) => (v >= 1000 ? `${Math.round(v / 1000)}k` : String(v))} />
              <Tooltip contentStyle={{ background: 'var(--panel)', border: '1px solid var(--line)', fontSize: 12 }} />
              <Bar dataKey="logs" name="Logs" stackId="a" fill="#38bdf8" />
              <Bar dataKey="spans" name="Spans" stackId="a" fill="#a78bfa" />
              <Bar dataKey="metrics" name="Metric points" stackId="a" fill="#34d399" />
            </BarChart>
          </ResponsiveContainer>
        </div>
      </Card>
    </div>
  )
}

// ---------------------------------------------------------------------------------------------- customers

function CreateUserDialog({ organizations, onClose, onCreated }: {
  organizations: AdminOrg[]
  onClose: () => void
  onCreated: () => void
}) {
  const [email, setEmail] = useState('')
  const [displayName, setDisplayName] = useState('')
  const [password, setPassword] = useState('')
  const [confirm, setConfirm] = useState('')
  const [organizationId, setOrganizationId] = useState('')
  const [role, setRole] = useState('Viewer')
  const create = useMutation({
    mutationFn: () => api.post('/admin/users', { email, displayName, password, organizationId: organizationId || null, role }),
    onSuccess: () => { toast.success('User created'); onCreated(); onClose() },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const ok = email.includes('@') && displayName.trim() && password.length >= 8 && password === confirm
  return (
    <Modal title="Add user" onClose={onClose}>
      <div className="space-y-3">
        <Field label="Email" type="email" value={email} onChange={(e) => setEmail(e.target.value)} />
        <Field label="Display name" value={displayName} onChange={(e) => setDisplayName(e.target.value)} />
        <Field label="Password" type="password" value={password} minLength={8} onChange={(e) => setPassword(e.target.value)} />
        <Field label="Confirm password" type="password" value={confirm} onChange={(e) => setConfirm(e.target.value)} />
        <label className="block text-[13px]"><span className="mb-1 block text-muted">Organization (optional)</span>
          <select value={organizationId} onChange={(e) => setOrganizationId(e.target.value)} className={selectClass + ' w-full'}>
            <option value="">No organization</option>
            {organizations.map((o) => <option key={o.id} value={o.id}>{o.name}</option>)}
          </select>
        </label>
        {organizationId && <label className="block text-[13px]"><span className="mb-1 block text-muted">Role</span>
          <select value={role} onChange={(e) => setRole(e.target.value)} className={selectClass + ' w-full'}>
            <option>Viewer</option><option>Developer</option><option>Administrator</option><option>Owner</option>
          </select>
        </label>}
        {confirm && password !== confirm && <div className="text-[12px] text-red-500">Passwords do not match.</div>}
        <div className="flex justify-end gap-2"><Button variant="ghost" onClick={onClose}>Cancel</Button><Button disabled={!ok} loading={create.isPending} onClick={() => create.mutate()}>Create user</Button></div>
      </div>
    </Modal>
  )
}

function CreateOrganizationDialog({ users, onClose, onCreated }: {
  users: AdminUser[]
  onClose: () => void
  onCreated: () => void
}) {
  const [name, setName] = useState('')
  const [ownerUserId, setOwnerUserId] = useState('')
  const [plan, setPlan] = useState('Trial')
  const [days, setDays] = useState('14')
  const create = useMutation({
    mutationFn: () => api.post('/admin/organizations', { name, ownerUserId, plan, trialDays: plan === 'Trial' ? Number(days) : null }),
    onSuccess: () => { toast.success('Organization created'); onCreated(); onClose() },
    onError: (e) => toast.error(errorMessage(e)),
  })
  return (
    <Modal title="Add organization" onClose={onClose}>
      <div className="space-y-3">
        <Field label="Organization name" value={name} onChange={(e) => setName(e.target.value)} />
        <label className="block text-[13px]"><span className="mb-1 block text-muted">Owner user</span>
          <select value={ownerUserId} onChange={(e) => setOwnerUserId(e.target.value)} className={selectClass + ' w-full'}>
            <option value="">Select owner</option>
            {users.map((u) => <option key={u.id} value={u.id}>{u.email}</option>)}
          </select>
        </label>
        <label className="block text-[13px]"><span className="mb-1 block text-muted">Plan</span>
          <select value={plan} onChange={(e) => setPlan(e.target.value)} className={selectClass + ' w-full'}>
            <option>Trial</option><option>Starter</option><option>Team</option><option>Business</option>
          </select>
        </label>
        {plan === 'Trial' && <Field label="Trial days" type="number" min={1} max={90} value={days} onChange={(e) => setDays(e.target.value)} />}
        <div className="flex justify-end gap-2"><Button variant="ghost" onClick={onClose}>Cancel</Button><Button disabled={!name.trim() || !ownerUserId} loading={create.isPending} onClick={() => create.mutate()}>Create organization</Button></div>
      </div>
    </Modal>
  )
}

function CustomersTab() {
  const [view, setView] = useState<'orgs' | 'users'>('orgs')
  const [search, setSearch] = useState('')
  const [status, setStatus] = useState('')
  const [page, setPage] = useState(1)
  const [org, setOrg] = useState<string | null>(null)
  const [usr, setUsr] = useState<string | null>(null)
  const [create, setCreate] = useState<'user' | 'organization' | null>(null)
  const qc = useQueryClient()

  const params = { search: search.trim() || undefined, status: status || undefined, page, pageSize: 25 }
  const organizationOptions = useQuery({
    queryKey: ['admin-create-organization-options'],
    queryFn: async () => (await api.get<Paged<AdminOrg>>('/admin/organizations', { params: { pageSize: 100 } })).data,
  })
  const userOptions = useQuery({
    queryKey: ['admin-create-user-options'],
    queryFn: async () => (await api.get<Paged<AdminUser>>('/admin/users', { params: { pageSize: 100 } })).data,
  })
  const orgs = useQuery({
    queryKey: ['admin-orgs', params], enabled: view === 'orgs',
    queryFn: async () => (await api.get<Paged<AdminOrg>>('/admin/organizations', { params })).data,
  })
  const users = useQuery({
    queryKey: ['admin-users', params], enabled: view === 'users',
    queryFn: async () => (await api.get<Paged<AdminUser>>('/admin/users', { params })).data,
  })
  const list = view === 'orgs' ? orgs : users
  const refresh = () => {
    void qc.invalidateQueries({ queryKey: ['admin-orgs'] })
    void qc.invalidateQueries({ queryKey: ['admin-users'] })
    void qc.invalidateQueries({ queryKey: ['admin-create-organization-options'] })
    void qc.invalidateQueries({ queryKey: ['admin-create-user-options'] })
  }

  return (
    <div className="space-y-4">
      <div className="grid gap-3 sm:grid-cols-2">
        <Card className="flex items-center gap-3 p-4">
          <div className="rounded-md bg-sky-500/10 p-2 text-sky-500"><Building2 className="h-5 w-5" /></div>
          <div>
            <div className="text-[11px] uppercase tracking-wide text-muted">Organizations</div>
            <div className="font-mono text-xl font-semibold tabular-nums">{n(view === 'orgs' ? (list.data?.total ?? 0) : (organizationOptions.data?.total ?? 0))}</div>
          </div>
        </Card>
        <Card className="flex items-center gap-3 p-4">
          <div className="rounded-md bg-violet-500/10 p-2 text-violet-500"><Users className="h-5 w-5" /></div>
          <div>
            <div className="text-[11px] uppercase tracking-wide text-muted">Users</div>
            <div className="font-mono text-xl font-semibold tabular-nums">{n(view === 'users' ? (list.data?.total ?? 0) : (userOptions.data?.total ?? 0))}</div>
          </div>
        </Card>
      </div>

      <Card className="overflow-hidden">
        <div className="flex flex-wrap items-center gap-3 border-b border-line p-3">
          <div className="flex rounded-md border border-line p-0.5" role="group" aria-label="Customer view">
            {(['orgs', 'users'] as const).map((v) => (
              <button key={v} aria-pressed={view === v} onClick={() => { setView(v); setStatus(''); setPage(1) }}
                className={clsx('h-8 rounded px-3 text-[13px]', view === v ? 'bg-panel2 text-fg shadow-sm' : 'text-muted hover:text-fg')}>
                {v === 'orgs' ? 'Organizations' : 'Users'}
              </button>
            ))}
          </div>
          <div className="relative min-w-64 flex-1 sm:max-w-sm">
            <Search className="absolute left-2.5 top-2 h-4 w-4 text-muted" />
            <input value={search} onChange={(e) => { setSearch(e.target.value); setPage(1) }} placeholder={view === 'orgs' ? 'Search name or owner email' : 'Search email or name'}
              aria-label="Search" className="h-8 w-full rounded-md border border-line bg-panel pl-8 pr-2 text-[13px]" />
          </div>
          <select value={status} onChange={(e) => { setStatus(e.target.value); setPage(1) }} aria-label="Status filter" className={selectClass}>
            <option value="">All statuses</option>
            {view === 'orgs'
              ? <><option value="active">Active</option><option value="suspended">Suspended</option></>
              : <><option value="active">Active</option><option value="disabled">Disabled</option><option value="unverified">Unverified</option><option value="admin">Platform admins</option></>}
          </select>
          <div className="flex gap-2 sm:ml-auto">
            <Button onClick={() => setCreate('user')}>Add user</Button>
            <Button variant="primary" onClick={() => setCreate('organization')}>Add organization</Button>
          </div>
        </div>

      {list.isLoading ? <Loading /> : list.error ? <ErrorState message={errorMessage(list.error)} onRetry={() => void list.refetch()} /> : (
        <div className="overflow-x-auto">
          {!list.data?.items.length ? <EmptyState title="Nothing matches" hint="Try another search or filter." /> : view === 'orgs' ? (
            <table className="w-full min-w-[900px]">
              <thead><tr><th className={th}>Organization</th><th className={th}>Owner</th><th className={th}>Members</th><th className={th}>Apps</th><th className={th}>Plan</th><th className={th}>Last data</th><th className={th}>Status</th></tr></thead>
              <tbody>
                {orgs.data!.items.map((o) => (
                  <tr key={o.id} className="cursor-pointer border-t border-line hover:bg-panel2" onClick={() => setOrg(o.id)}>
                    <td className={td}><button className="text-left font-medium text-accent hover:underline" onClick={() => setOrg(o.id)}>{o.name}</button>{o.isPlatform && <> <Badge tone="purple">platform</Badge></>}</td>
                    <td className={td}>{o.ownerEmail ?? '—'}</td>
                    <td className={td}>{o.members}</td>
                    <td className={td}>{o.applications}</td>
                    <td className={td}><PlanBadge org={o} /></td>
                    <td className={td}>{o.lastIngestAt ? timeAgo(o.lastIngestAt) : 'never'}</td>
                    <td className={td}>{o.suspendedAt ? <Badge tone="red">suspended</Badge> : <Badge tone="green">active</Badge>}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          ) : (
            <table className="w-full min-w-[780px]">
              <thead><tr><th className={th}>User</th><th className={th}>Joined</th><th className={th}>Orgs</th><th className={th}>Last sign-in</th><th className={th}>Status</th></tr></thead>
              <tbody>
                {users.data!.items.map((u) => (
                  <tr key={u.id} className="cursor-pointer border-t border-line hover:bg-panel2" onClick={() => setUsr(u.id)}>
                    <td className={td}><button className="text-left font-medium text-accent hover:underline" onClick={() => setUsr(u.id)}>{u.email}</button><div className="text-[11px] text-muted">{u.displayName}</div></td>
                    <td className={td}>{day(u.createdAt)}</td>
                    <td className={td}>{u.organizations}</td>
                    <td className={td}>{u.lastActiveAt ? timeAgo(u.lastActiveAt) : 'never'}</td>
                    <td className={td}>
                      <div className="flex flex-wrap gap-1">
                        {u.isSuperAdmin && <Badge tone="purple">platform admin</Badge>}
                        {u.disabledAt ? <Badge tone="red">disabled</Badge> : <Badge tone="green">active</Badge>}
                        {!u.emailVerifiedAt && <Badge tone="amber">unverified</Badge>}
                        {u.mfaEnabled && <Badge tone="blue">MFA</Badge>}
                      </div>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
          {list.data && <Pager page={list.data.page} pageSize={list.data.pageSize} total={list.data.total} onPage={setPage} />}
        </div>
      )}
      </Card>
      {org && <OrgDialog id={org} onClose={() => setOrg(null)} onOpenUser={(id) => { setOrg(null); setView('users'); setUsr(id) }} />}
      {usr && <UserDialog id={usr} onClose={() => setUsr(null)} onOpenOrg={(id) => { setUsr(null); setView('orgs'); setOrg(id) }} />}
      {create === 'user' && <CreateUserDialog organizations={organizationOptions.data?.items ?? []} onClose={() => setCreate(null)} onCreated={refresh} />}
      {create === 'organization' && <CreateOrganizationDialog users={userOptions.data?.items ?? []} onClose={() => setCreate(null)} onCreated={refresh} />}
    </div>
  )
}

function EditOrganizationDialog({ organization, onClose, onSaved }: { organization: AdminOrg; onClose: () => void; onSaved: (name: string) => Promise<unknown> }) {
  const [name, setName] = useState(organization.name)
  const save = useMutation({ mutationFn: () => onSaved(name), onSuccess: onClose, onError: (e) => toast.error(errorMessage(e)) })
  return (
    <Modal title="Edit organization" onClose={onClose}>
      <div className="space-y-3">
        <Field label="Organization name" value={name} maxLength={120} onChange={(e) => setName(e.target.value)} />
        <div className="flex justify-end gap-2"><Button variant="ghost" onClick={onClose}>Cancel</Button><Button disabled={!name.trim()} loading={save.isPending} onClick={() => save.mutate()}>Save</Button></div>
      </div>
    </Modal>
  )
}

function ConfirmDeleteDialog({ title, name, onClose, onConfirm }: { title: string; name: string; onClose: () => void; onConfirm: () => Promise<unknown> }) {
  const [confirmed, setConfirmed] = useState('')
  const remove = useMutation({ mutationFn: onConfirm, onSuccess: onClose, onError: (e) => toast.error(errorMessage(e)) })
  return (
    <Modal title={title} onClose={onClose}>
      <div className="space-y-3">
        <p className="text-[13px] text-muted">This permanently deletes <b>{name}</b> and associated tenant data.</p>
        <Field label={`Type "${name}" to confirm`} value={confirmed} onChange={(e) => setConfirmed(e.target.value)} />
        <div className="flex justify-end gap-2"><Button variant="ghost" onClick={onClose}>Cancel</Button><Button variant="danger" disabled={confirmed !== name} loading={remove.isPending} onClick={() => remove.mutate()}>{title}</Button></div>
      </div>
    </Modal>
  )
}

function OrgDialog({ id, onClose, onOpenUser }: { id: string; onClose: () => void; onOpenUser: (userId: string) => void }) {
  const qc = useQueryClient()
  const q = useQuery({ queryKey: ['admin-org', id], queryFn: async () => (await api.get<AdminOrgDetail>(`/admin/organizations/${id}`)).data })
  const [dialog, setDialog] = useState<'suspend' | 'edit' | 'delete' | null>(null)
  const refresh = () => { void qc.invalidateQueries({ queryKey: ['admin-org', id] }); void qc.invalidateQueries({ queryKey: ['admin-orgs'] }) }

  const unsuspend = useMutation({
    mutationFn: async () => api.post(`/admin/organizations/${id}/unsuspend`),
    onSuccess: () => { toast.success('Organization reactivated'); refresh() },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const d = q.data
  return (
    <Modal title={d ? d.organization.name : 'Organization'} onClose={onClose} wide>
      {q.isLoading ? <Skeleton className="h-40 w-full" /> : q.error ? <ErrorState message={errorMessage(q.error)} /> : d && (
        <div className="space-y-4 text-[13px]">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <div className="text-muted">Created {day(d.organization.createdAt)} · owner {d.organization.ownerEmail ?? '—'}</div>
            {d.organization.isPlatform ? <Badge tone="purple">platform organization</Badge> : (
              <div className="flex flex-wrap gap-2">
                <Button onClick={() => setDialog('edit')}>Edit</Button>
                <Button variant="danger" onClick={() => setDialog('delete')}>Delete</Button>
                {d.organization.suspendedAt
                  ? <Button loading={unsuspend.isPending} onClick={() => unsuspend.mutate()}>Reactivate</Button>
                  : <Button variant="danger" onClick={() => setDialog('suspend')}>Suspend…</Button>}
              </div>
            )}
          </div>
          {d.organization.suspendedAt && (
            <div className="rounded-md border border-red-500/30 bg-red-500/10 p-2 text-red-600 dark:text-red-400">
              Suspended {timeAgo(d.organization.suspendedAt)}: {d.organization.suspendedReason}. Members cannot use the app and API keys are refused.
            </div>
          )}
          <div className="grid grid-cols-3 gap-2">
            <Stat label="Logs (24 h)" value={n(d.usage24h.logs)} />
            <Stat label="Spans (24 h)" value={n(d.usage24h.spans)} />
            <Stat label="Metrics (24 h)" value={n(d.usage24h.metricPoints)} />
          </div>
          {!d.organization.isPlatform && <PlanForm orgId={id} org={d.organization} onSaved={refresh} />}
          <LimitsForm orgId={id} limits={d.limits} usage={{ members: d.organization.members, apps: d.organization.applications }} onSaved={refresh} />
          <section>
            <h3 className="mb-1 text-[11px] font-medium uppercase tracking-wide text-muted">Members ({d.members.length})</h3>
            <ul className="divide-y divide-line rounded-md border border-line">
              {d.members.map((m) => (
                <li key={m.userId} className="flex items-center justify-between gap-2 px-2 py-1.5">
                  <button className="text-left text-accent hover:underline" onClick={() => onOpenUser(m.userId)}>{m.email}</button>
                  <span className="flex gap-1"><Badge>{m.role}</Badge>{m.disabled && <Badge tone="red">disabled</Badge>}{m.mfaEnabled && <Badge tone="blue">MFA</Badge>}</span>
                </li>
              ))}
            </ul>
          </section>
          <section>
            <h3 className="mb-1 text-[11px] font-medium uppercase tracking-wide text-muted">Applications ({d.applications.length})</h3>
            {d.applications.length === 0 ? <div className="text-muted">None.</div> : (
              <ul className="divide-y divide-line rounded-md border border-line">
                {d.applications.map((a) => (
                  <li key={a.id} className="flex items-center justify-between gap-2 px-2 py-1.5">
                    <span>{a.name} <span className="text-muted">· {a.environment}</span></span>
                    <span className="flex gap-1 text-muted">{a.archived ? <Badge>archived</Badge> : <>{a.activeKeys} key(s) · {a.lastKeyUseAt ? `used ${timeAgo(a.lastKeyUseAt)}` : 'never used'}</>}</span>
                  </li>
                ))}
              </ul>
            )}
          </section>
          <section>
            <h3 className="mb-1 text-[11px] font-medium uppercase tracking-wide text-muted">Recent activity in this organization</h3>
            {d.recentActivity.length === 0 ? <div className="text-muted">Nothing recorded.</div> : (
              <ul className="space-y-0.5 text-[12px]">
                {d.recentActivity.map((e) => <li key={e.id}><span className="text-muted">{timeAgo(e.timestamp)}</span> {e.actorEmail ?? 'system'} · <code>{e.action}</code> {e.detail}</li>)}
              </ul>
            )}
          </section>
        </div>
      )}
      {dialog === 'suspend' && (
        <ReasonDialog title="Suspend organization" danger confirmLabel="Suspend" onClose={() => setDialog(null)}
          intro="Every member is locked out at once and its API keys are refused until you reactivate it. No data is deleted."
          onConfirm={async (reason) => { await api.post(`/admin/organizations/${id}/suspend`, { reason }); toast.success('Organization suspended'); refresh() }} />
      )}
      {dialog === 'edit' && d && (
        <EditOrganizationDialog organization={d.organization} onClose={() => setDialog(null)} onSaved={async (name) => {
          await api.put(`/admin/organizations/${id}`, { name })
          toast.success('Organization updated')
          refresh()
        }} />
      )}
      {dialog === 'delete' && d && (
        <ConfirmDeleteDialog title="Delete organization" name={d.organization.name} onClose={() => setDialog(null)} onConfirm={async () => {
          await api.delete(`/admin/organizations/${id}`)
          toast.success('Organization deleted')
          onClose()
        }} />
      )}
    </Modal>
  )
}

const PLAN_OPTIONS = ['Trial', 'Starter', 'Team', 'Business'] as const

function PlanBadge({ org }: { org: AdminOrg }) {
  if (org.plan === 'Internal') return <Badge tone="purple">internal</Badge>
  const expired = org.planEndsAt !== null && new Date(org.planEndsAt) <= new Date()
  return <Badge tone={expired ? 'red' : org.plan === 'Trial' ? 'amber' : 'green'}>{org.plan}{expired ? ' · ended' : ''}</Badge>
}

/** Assign a plan after a sale, extend a trial, or end access. Empty days = no end date (paid plans only). */
function PlanForm({ orgId, org, onSaved }: { orgId: string; org: AdminOrg; onSaved: () => void }) {
  const [plan, setPlan] = useState<(typeof PLAN_OPTIONS)[number]>(org.plan === 'Internal' ? 'Starter' : org.plan)
  const [days, setDays] = useState('30')
  const [note, setNote] = useState('')
  const save = useMutation({
    mutationFn: async (end: boolean) =>
      api.put(`/admin/organizations/${orgId}/plan`, end
        ? { plan, endsAt: new Date().toISOString(), note: note || undefined }
        : { plan, days: days.trim() === '' ? undefined : Number(days), note: note || undefined }),
    onSuccess: () => { toast.success('Plan saved'); onSaved() },
    onError: (e) => toast.error(errorMessage(e)),
  })
  return (
    <section>
      <h3 className="mb-1 flex items-center gap-2 text-[11px] font-medium uppercase tracking-wide text-muted">Plan <PlanBadge org={org} />
        {org.planEndsAt && <span className="normal-case">ends {new Date(org.planEndsAt).toLocaleString()}</span>}</h3>
      <div className="grid grid-cols-3 gap-2">
        <label className="text-[13px]">
          <span className="mb-1 block text-muted">Plan</span>
          <select className={selectClass + ' w-full'} value={plan} onChange={(e) => setPlan(e.target.value as typeof plan)}>
            {PLAN_OPTIONS.map((p) => <option key={p}>{p}</option>)}
          </select>
        </label>
        <Field label="Runs for (days from now)" type="number" min={1} value={days} onChange={(e) => setDays(e.target.value)} />
        <Field label="Note (invoice / order no.)" value={note} maxLength={300} onChange={(e) => setNote(e.target.value)} />
      </div>
      <div className="mt-1 flex items-center justify-between text-[12px] text-muted">
        <span>Empty days = no end date (paid plans). “End access now” locks the organization immediately; its data is kept.</span>
        <span className="flex gap-2">
          <Button variant="danger" loading={save.isPending} onClick={() => save.mutate(true)}>End access now</Button>
          <Button variant="primary" loading={save.isPending} onClick={() => save.mutate(false)}>Save plan</Button>
        </span>
      </div>
    </section>
  )
}

function LimitsForm({ orgId, limits, usage, onSaved }: {
  orgId: string; limits: AdminOrgDetail['limits']; usage: { members: number; apps: number }; onSaved: () => void
}) {
  const [members, setMembers] = useState(limits.maxMembers?.toString() ?? '')
  const [apps, setApps] = useState(limits.maxApplications?.toString() ?? '')
  const [retention, setRetention] = useState(limits.logRetentionMaxDays?.toString() ?? '')
  const toNum = (s: string) => (s.trim() === '' ? null : Number(s))
  const save = useMutation({
    mutationFn: async () => api.put(`/admin/organizations/${orgId}/limits`, { maxMembers: toNum(members), maxApplications: toNum(apps), logRetentionMaxDays: toNum(retention) }),
    onSuccess: () => { toast.success('Limits saved'); onSaved() },
    onError: (e) => toast.error(errorMessage(e)),
  })
  return (
    <section>
      <h3 className="mb-1 text-[11px] font-medium uppercase tracking-wide text-muted">Limits (leave empty for no limit)</h3>
      <div className="grid grid-cols-3 gap-2">
        <Field label={`Max members (now ${usage.members})`} type="number" min={1} value={members} onChange={(e) => setMembers(e.target.value)} />
        <Field label={`Max applications (now ${usage.apps})`} type="number" min={1} value={apps} onChange={(e) => setApps(e.target.value)} />
        <Field label={`Log retention ceiling, days (max ${limits.serverMaxLogRetentionDays})`} type="number" min={1} max={limits.serverMaxLogRetentionDays} value={retention} onChange={(e) => setRetention(e.target.value)} />
      </div>
      <div className="mt-1 flex items-center justify-between text-[12px] text-muted">
        <span>Effective log retention now: {limits.logRetentionDays} days. Lowering the ceiling deletes older logs at the next cleanup. Existing members/apps above a new limit are kept.</span>
        <Button variant="primary" loading={save.isPending} onClick={() => save.mutate()}>Save limits</Button>
      </div>
    </section>
  )
}

function UserDialog({ id, onClose, onOpenOrg }: { id: string; onClose: () => void; onOpenOrg: (orgId: string) => void }) {
  const qc = useQueryClient()
  const navigate = useNavigate()
  const q = useQuery({ queryKey: ['admin-user', id], queryFn: async () => (await api.get<AdminUserDetail>(`/admin/users/${id}`)).data })
  const [dialog, setDialog] = useState<'disable' | 'impersonate' | 'password' | 'edit' | 'delete' | null>(null)
  const [orgId, setOrgId] = useState('')
  const refresh = () => { void qc.invalidateQueries({ queryKey: ['admin-user', id] }); void qc.invalidateQueries({ queryKey: ['admin-users'] }) }
  const act = useMutation({
    mutationFn: async (a: () => Promise<unknown>) => a(),
    onSuccess: () => { toast.success('Done'); refresh() },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const d = q.data
  const u = d?.user

  async function impersonate(reason: string) {
    const { data } = await api.post<AuthResponse>(`/admin/users/${id}/impersonate`, { organizationId: orgId || null, reason })
    qc.clear() // the admin's cached data must not leak into the customer's view
    useAuth.getState().setSession(data)
    navigate('/overview')
  }

  return (
    <Modal title={u ? u.email : 'User'} onClose={onClose} wide>
      {q.isLoading ? <Skeleton className="h-40 w-full" /> : q.error ? <ErrorState message={errorMessage(q.error)} /> : d && u && (
        <div className="space-y-4 text-[13px]">
          <div className="flex flex-wrap items-center gap-2">
            <span className="text-muted">{u.displayName} · joined {day(u.createdAt)}</span>
            {u.isSuperAdmin && <Badge tone="purple">platform admin</Badge>}
            {u.disabledAt ? <Badge tone="red">disabled</Badge> : <Badge tone="green">active</Badge>}
            {u.emailVerifiedAt ? <Badge tone="green">email verified</Badge> : <Badge tone="amber">email not verified</Badge>}
            {u.mfaEnabled && <Badge tone="blue">MFA</Badge>}
          </div>
          {u.disabledAt && <div className="rounded-md border border-red-500/30 bg-red-500/10 p-2 text-red-600 dark:text-red-400">Disabled {timeAgo(u.disabledAt)}: {u.disabledReason}</div>}

          {u.isSuperAdmin ? (
            <div className="text-muted">Platform admin accounts are managed through server configuration and cannot be changed here.</div>
          ) : (
            <div className="flex flex-wrap gap-2">
              <Button onClick={() => setDialog('edit')}>Edit</Button>
              <Button variant="danger" onClick={() => setDialog('delete')}>Delete</Button>
              {u.disabledAt
                ? <Button onClick={() => act.mutate(() => api.post(`/admin/users/${id}/enable`))}>Enable account</Button>
                : <Button variant="danger" onClick={() => setDialog('disable')}>Disable account…</Button>}
              <Button onClick={() => act.mutate(() => api.put(`/admin/users/${id}/verification`, { verified: !u.emailVerifiedAt }))}>
                {u.emailVerifiedAt ? 'Mark email unverified' : 'Mark email verified'}
              </Button>
              <Button onClick={() => act.mutate(() => api.post(`/admin/users/${id}/revoke-sessions`))}>Sign out everywhere</Button>
              <Button onClick={() => setDialog('password')}>Reset password…</Button>
              {!u.disabledAt && d.memberships.length > 0 && <Button variant="primary" onClick={() => setDialog('impersonate')}>View as this user…</Button>}
            </div>
          )}

          <section>
            <h3 className="mb-1 text-[11px] font-medium uppercase tracking-wide text-muted">Organizations</h3>
            <ul className="divide-y divide-line rounded-md border border-line">
              {d.memberships.map((m) => (
                <li key={m.organizationId} className="flex items-center justify-between gap-2 px-2 py-1.5">
                  <button className="text-left text-accent hover:underline" onClick={() => onOpenOrg(m.organizationId)}>{m.organizationName}</button>
                  <span className="flex gap-1"><Badge>{m.role}</Badge>{m.organizationSuspended && <Badge tone="red">suspended</Badge>}</span>
                </li>
              ))}
            </ul>
          </section>
          <section>
            <h3 className="mb-1 text-[11px] font-medium uppercase tracking-wide text-muted">Active sessions ({d.sessions.length})</h3>
            {d.sessions.length === 0 ? <div className="text-muted">No active sessions.</div> : (
              <ul className="space-y-0.5 text-[12px]">
                {d.sessions.map((s) => <li key={s.familyId}>Started {timeAgo(s.createdAt)} · {s.ip ?? 'unknown IP'} · <span className="text-muted">{s.userAgent ?? ''}</span></li>)}
              </ul>
            )}
          </section>
        </div>
      )}
      {dialog === 'disable' && (
        <ReasonDialog title="Disable account" danger confirmLabel="Disable" onClose={() => setDialog(null)}
          intro="The user is signed out everywhere and cannot sign in until you enable the account again. Their data and organizations are not touched."
          onConfirm={async (reason) => { await api.post(`/admin/users/${id}/disable`, { reason }); toast.success('Account disabled'); refresh() }} />
      )}
      {dialog === 'password' && u && (
        <PasswordDialog email={u.email} onClose={() => setDialog(null)}
          onConfirm={async (password, reason) => {
            await api.put(`/admin/users/${id}/password`, { newPassword: password, reason })
            toast.success('Password reset')
            refresh()
          }} />
      )}
      {dialog === 'edit' && u && (
        <EditUserDialog user={u} onClose={() => setDialog(null)} onSaved={async (email, displayName) => {
          await api.put(`/admin/users/${id}`, { email, displayName })
          toast.success('User updated')
          refresh()
        }} />
      )}
      {dialog === 'delete' && u && (
        <ConfirmDeleteDialog title="Delete user" name={u.email} onClose={() => setDialog(null)} onConfirm={async () => {
          await api.delete(`/admin/users/${id}`)
          toast.success('User deleted')
          onClose()
        }} />
      )}
      {dialog === 'impersonate' && d && (
        <ReasonDialog title="View as this user" confirmLabel="Start support session" minLength={10} onClose={() => setDialog(null)}
          intro={<>
            You will see the product exactly as {u?.email} does, <b>read-only</b>, for a short time. The reason is recorded in the platform audit log and in the customer&apos;s own audit log.
            {d.memberships.length > 1 && (
              <select value={orgId} onChange={(e) => setOrgId(e.target.value)} aria-label="Organization to open" className={clsx(selectClass, 'mt-2 block w-full')}>
                <option value="">First organization</option>
                {d.memberships.map((m) => <option key={m.organizationId} value={m.organizationId}>{m.organizationName}</option>)}
              </select>
            )}
          </>}
          onConfirm={impersonate} />
      )}
    </Modal>
  )
}

// ---------------------------------------------------------------------------------------------- usage

function UsageTab() {
  const [hours, setHours] = useState(24)
  const q = useQuery({ queryKey: ['admin-usage', hours], queryFn: async () => (await api.get<AdminUsageReport>('/admin/usage', { params: { hours } })).data })
  if (q.isLoading) return <Loading />
  if (q.error) return <ErrorState message={errorMessage(q.error)} onRetry={() => void q.refetch()} />
  const u = q.data!
  const max = Math.max(1, ...u.storage.map((s) => s.bytes))
  return (
    <div className="space-y-3">
      <div className="flex items-center gap-2 text-[13px]">
        <span className="text-muted">Window</span>
        <select value={hours} onChange={(e) => setHours(Number(e.target.value))} aria-label="Window" className={selectClass}>
          <option value={1}>Last hour</option><option value={24}>Last 24 hours</option><option value={168}>Last 7 days</option><option value={720}>Last 30 days</option>
        </select>
      </div>
      <div className="grid grid-cols-2 gap-3 md:grid-cols-4">
        <Stat label="Logs" value={n(u.totals.logs)} /><Stat label="Spans" value={n(u.totals.spans)} />
        <Stat label="Metric points" value={n(u.totals.metricPoints)} /><Stat label="Database size" value={bytes(u.databaseBytes)} />
      </div>
      <Card className="overflow-x-auto p-0">
        <div className="px-3 pt-3 text-[11px] uppercase tracking-wide text-muted">Heaviest organizations</div>
        {u.organizations.length === 0 ? <EmptyState title="No data in this window" /> : (
          <table className="w-full">
            <thead><tr><th className={th}>Organization</th><th className={th}>Logs</th><th className={th}>Spans</th><th className={th}>Metric points</th><th className={th}>Total</th></tr></thead>
            <tbody>
              {u.organizations.map((r) => (
                <tr key={r.organizationId} className="border-t border-line">
                  <td className={td}>{r.name} {r.suspended && <Badge tone="red">suspended</Badge>}</td>
                  <td className={td}>{n(r.logs)}</td><td className={td}>{n(r.spans)}</td><td className={td}>{n(r.metricPoints)}</td>
                  <td className={clsx(td, 'font-semibold')}>{n(r.total)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </Card>
      <Card className="p-3">
        <div className="mb-2 text-[11px] uppercase tracking-wide text-muted">Largest tables (data + indexes)</div>
        <ul className="space-y-1">
          {u.storage.map((s) => (
            <li key={s.name} className="flex items-center gap-2 text-[12px]">
              <span className="w-44 truncate font-mono">{s.name}</span>
              <span className="h-2 flex-1 rounded bg-panel2"><span className="block h-2 rounded bg-accent" style={{ width: `${(s.bytes / max) * 100}%` }} /></span>
              <span className="w-16 text-right tabular-nums text-muted">{bytes(s.bytes)}</span>
            </li>
          ))}
        </ul>
      </Card>
    </div>
  )
}

// ---------------------------------------------------------------------------------------------- system

const STATUS_TONE = { ok: 'green', degraded: 'amber', down: 'red' } as const

function SystemTab() {
  const qc = useQueryClient()
  const q = useQuery({ queryKey: ['admin-system'], queryFn: async () => (await api.get<AdminSystem>('/admin/system')).data, refetchInterval: 15_000 })
  const [message, setMessage] = useState('')
  const maintenance = useMutation({
    mutationFn: async (enabled: boolean) => api.put('/admin/maintenance', { enabled, message: message.trim() || null }),
    onSuccess: () => { toast.success('Maintenance setting saved'); void qc.invalidateQueries({ queryKey: ['admin-system'] }) },
    onError: (e) => toast.error(errorMessage(e)),
  })
  if (q.isLoading) return <Loading />
  if (q.error) return <ErrorState message={errorMessage(q.error)} onRetry={() => void q.refetch()} />
  const s = q.data!
  return (
    <div className="space-y-3">
      <Card className="p-3">
        <div className="mb-2 flex items-center justify-between">
          <div className="text-[11px] uppercase tracking-wide text-muted">Service health</div>
          <div className="text-[11px] text-muted">{s.environment} · {s.runtime} · up {duration(s.uptimeSeconds)}</div>
        </div>
        <ul className="divide-y divide-line">
          {s.components.map((c) => (
            <li key={c.name} className="flex items-center justify-between gap-3 py-1.5 text-[13px]">
              <span>{c.name}</span>
              <span className="flex items-center gap-2 text-right text-[12px] text-muted">{c.detail}<Badge tone={STATUS_TONE[c.status]}>{c.status}</Badge></span>
            </li>
          ))}
        </ul>
      </Card>
      <div className="grid gap-3 md:grid-cols-2">
        <Card className="overflow-x-auto p-0">
          <div className="px-3 pt-3 text-[11px] uppercase tracking-wide text-muted">Background jobs (this server)</div>
          <table className="w-full">
            <thead><tr><th className={th}>Job</th><th className={th}>Last run</th><th className={th}>Runs</th><th className={th}>Failures</th></tr></thead>
            <tbody>
              {s.workers.map((w) => (
                <tr key={w.name} className="border-t border-line">
                  <td className={td}>{w.name} {!w.enabled && <Badge>disabled</Badge>}{w.lastError && <div className="max-w-[260px] truncate text-[11px] text-red-500" title={w.lastError}>{w.lastError}</div>}</td>
                  <td className={td}>{w.lastRunAt ? timeAgo(w.lastRunAt) : '—'}<div className="text-[11px] text-muted">every {duration(w.intervalSeconds)}</div></td>
                  <td className={td}>{n(w.runs)}</td><td className={clsx(td, w.failures && 'text-red-500')}>{n(w.failures)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </Card>
        <Card className="overflow-x-auto p-0">
          <div className="px-3 pt-3 text-[11px] uppercase tracking-wide text-muted">Queues</div>
          <table className="w-full">
            <thead><tr><th className={th}>Queue</th><th className={th}>Pending</th><th className={th}>Failed</th><th className={th}>Oldest waiting</th></tr></thead>
            <tbody>
              {s.queues.map((x) => (
                <tr key={x.name} className="border-t border-line">
                  <td className={td}>{x.name}</td><td className={td}>{n(x.pending)}</td>
                  <td className={clsx(td, x.failed && 'text-red-500')}>{n(x.failed)}</td>
                  <td className={td}>{x.oldestPendingSeconds == null ? '—' : duration(x.oldestPendingSeconds)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </Card>
      </div>
      <Card className="space-y-2 p-3">
        <div className="flex items-center justify-between">
          <div className="text-[11px] uppercase tracking-wide text-muted">Maintenance mode</div>
          {s.maintenanceMode ? <Badge tone="amber">ON</Badge> : <Badge tone="green">off</Badge>}
        </div>
        <p className="text-[13px] text-muted">
          While on, customers get a &ldquo;maintenance&rdquo; response from every API call, including data ingestion (exporters retry). Sign-in, announcements and this portal keep working.
        </p>
        <Field label="Message shown to customers" value={message} onChange={(e) => setMessage(e.target.value)} placeholder={s.maintenanceMessage ?? 'Back at 14:00 UTC'} maxLength={500} />
        <div className="flex gap-2">
          {s.maintenanceMode
            ? <Button variant="primary" loading={maintenance.isPending} onClick={() => maintenance.mutate(false)}>Turn off maintenance</Button>
            : <Button variant="danger" loading={maintenance.isPending} onClick={() => { if (window.confirm('Customers will be blocked until you turn this off. Continue?')) maintenance.mutate(true) }}>Turn on maintenance</Button>}
        </div>
      </Card>
    </div>
  )
}

// ---------------------------------------------------------------------------------------------- announcements

const SEVERITY_TONE = { Info: 'blue', Warning: 'amber', Critical: 'red' } as const

function AnnouncementsTab() {
  const qc = useQueryClient()
  const q = useQuery({ queryKey: ['admin-announcements'], queryFn: async () => (await api.get<Announcement[]>('/admin/announcements')).data })
  const [title, setTitle] = useState('')
  const [body, setBody] = useState('')
  const [severity, setSeverity] = useState<AnnouncementSeverity>('Info')
  const [ends, setEnds] = useState('')
  const create = useMutation({
    mutationFn: async () => api.post('/admin/announcements', { title: title.trim(), body: body.trim(), severity, endsAt: ends ? new Date(ends).toISOString() : null }),
    onSuccess: () => { toast.success('Announcement published'); setTitle(''); setBody(''); setEnds(''); void qc.invalidateQueries({ queryKey: ['admin-announcements'] }) },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const archive = useMutation({
    mutationFn: async (id: string) => api.delete(`/admin/announcements/${id}`),
    onSuccess: () => void qc.invalidateQueries({ queryKey: ['admin-announcements'] }),
    onError: (e) => toast.error(errorMessage(e)),
  })
  return (
    <div className="space-y-3">
      <Card className="space-y-2 p-3">
        <div className="text-[11px] uppercase tracking-wide text-muted">New announcement (shown as a banner to every signed-in customer)</div>
        <Field label="Title" value={title} onChange={(e) => setTitle(e.target.value)} maxLength={150} />
        <label className="block text-[13px]"><span className="mb-1 block text-muted">Message</span>
          <textarea value={body} onChange={(e) => setBody(e.target.value)} rows={2} maxLength={2000} className="w-full rounded-md border border-line bg-panel p-2 text-[13px]" /></label>
        <div className="flex flex-wrap items-end gap-3">
          <label className="text-[13px]"><span className="mb-1 block text-muted">Severity</span>
            <select value={severity} onChange={(e) => setSeverity(e.target.value as AnnouncementSeverity)} className={selectClass}><option>Info</option><option>Warning</option><option>Critical</option></select></label>
          <label className="text-[13px]"><span className="mb-1 block text-muted">Hide after (optional)</span>
            <input type="datetime-local" value={ends} onChange={(e) => setEnds(e.target.value)} className="h-8 rounded-md border border-line bg-panel px-2 text-[13px]" /></label>
          <Button variant="primary" disabled={!title.trim() || !body.trim()} loading={create.isPending} onClick={() => create.mutate()}>Publish</Button>
        </div>
      </Card>
      {q.isLoading ? <Loading /> : q.error ? <ErrorState message={errorMessage(q.error)} /> : !q.data?.length ? <EmptyState title="No announcements yet" /> : (
        <Card className="divide-y divide-line p-0">
          {q.data.map((a) => (
            <div key={a.id} className="flex items-start justify-between gap-3 p-3 text-[13px]">
              <div className="min-w-0">
                <div className="flex items-center gap-2"><Badge tone={SEVERITY_TONE[a.severity]}>{a.severity}</Badge><b>{a.title}</b>{a.archived && <Badge>archived</Badge>}</div>
                <div className="mt-1 text-muted">{a.body}</div>
                <div className="mt-1 text-[11px] text-muted">{a.createdBy} · {timeAgo(a.createdAt)}{a.endsAt ? ` · until ${new Date(a.endsAt).toLocaleString()}` : ''}</div>
              </div>
              {!a.archived && <Button variant="ghost" onClick={() => archive.mutate(a.id)}>Archive</Button>}
            </div>
          ))}
        </Card>
      )}
    </div>
  )
}

// ---------------------------------------------------------------------------------------------- audit

function AuditTab() {
  const [action, setAction] = useState('')
  const [pages, setPages] = useState<(number | undefined)[]>([undefined])
  const before = pages[pages.length - 1]
  const q = useQuery({
    queryKey: ['admin-audit', action, before],
    queryFn: async () => (await api.get<PlatformAuditPage>('/admin/audit', { params: { action: action || undefined, before, limit: 50 } })).data,
  })
  return (
    <div className="space-y-3">
      <div className="flex items-center gap-2 text-[13px]">
        <select value={action} onChange={(e) => { setAction(e.target.value); setPages([undefined]) }} aria-label="Action filter" className={selectClass}>
          <option value="">All actions</option><option value="org.">Organizations</option><option value="user.">Users</option>
          <option value="platform.">Platform</option><option value="announcement.">Announcements</option><option value="admin.">Admin accounts</option>
        </select>
        <span className="text-muted">Append-only record of everything platform admins do.</span>
      </div>
      {q.isLoading ? <Loading /> : q.error ? <ErrorState message={errorMessage(q.error)} onRetry={() => void q.refetch()} /> : !q.data?.items.length ? <EmptyState title="No entries" /> : (
        <Card className="overflow-x-auto p-0">
          <table className="w-full">
            <thead><tr><th className={th}>When</th><th className={th}>Admin</th><th className={th}>Action</th><th className={th}>Detail</th><th className={th}>IP</th></tr></thead>
            <tbody>
              {q.data.items.map((e) => (
                <tr key={e.id} className="border-t border-line">
                  <td className={clsx(td, 'whitespace-nowrap')} title={new Date(e.timestamp).toLocaleString()}>{timeAgo(e.timestamp)}</td>
                  <td className={td}>{e.actorEmail ?? 'system'}</td>
                  <td className={td}><code className="text-[12px]">{e.action}</code></td>
                  <td className={clsx(td, 'max-w-md break-words')}>{e.detail}</td>
                  <td className={clsx(td, 'text-muted')}>{e.ip}</td>
                </tr>
              ))}
            </tbody>
          </table>
          <div className="flex justify-between border-t border-line px-3 py-2">
            <Button variant="ghost" disabled={pages.length <= 1} onClick={() => setPages((p) => p.slice(0, -1))}>Newer</Button>
            <Button variant="ghost" disabled={q.data.nextBefore == null} onClick={() => setPages((p) => [...p, q.data!.nextBefore!])}>Older</Button>
          </div>
        </Card>
      )}
    </div>
  )
}
