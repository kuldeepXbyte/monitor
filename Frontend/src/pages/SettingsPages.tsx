import { zodResolver } from '@hookform/resolvers/zod'
import { useInfiniteQuery, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Download, Laptop, LogOut, Mail, ShieldCheck, Trash2, UserMinus } from 'lucide-react'
import { QRCodeSVG } from 'qrcode.react'
import { useState, type ReactNode } from 'react'
import { useForm } from 'react-hook-form'
import { useNavigate, useSearchParams } from 'react-router-dom'
import { z } from 'zod'
import { Badge, Button, Card, CopyButton, EmptyState, ErrorState, Field, Modal, PageHeader, Skeleton, selectClass, timeAgo } from '../components/ui'
import { api, errorMessage } from '../lib/api'
import {
  ROLES,
  type AuditPage,
  type AuthResponse,
  type Invitation,
  type Member,
  type MfaSetup,
  type Organization,
  type OrganizationSummary,
  type OrgRole,
  type Session,
  type User,
} from '../lib/types'
import { canAdminister, useAuth } from '../store/auth'
import { toast } from '../store/ui'
import { BillingTab } from './BillingTab'

type Tab = 'security' | 'organization' | 'team' | 'billing' | 'audit'

const roleTone = (r: OrgRole) => (r === 'Owner' ? 'purple' : r === 'Administrator' ? 'blue' : r === 'Developer' ? 'green' : 'neutral')
const fmt = (iso: string) => new Date(iso).toLocaleString()

/** Roles the signed-in user may hand out: owners any role, administrators everything below Owner. */
const assignableRoles = (me: OrgRole): OrgRole[] => (me === 'Owner' ? ROLES : me === 'Administrator' ? ROLES.filter((r) => r !== 'Owner') : [])

export function SettingsPage() {
  const user = useAuth((s) => s.user)
  const [params, setParams] = useSearchParams()
  const admin = canAdminister(user)
  const tabs: { key: Tab; label: string }[] = [
    { key: 'security', label: 'Security' },
    { key: 'organization', label: 'Organization' },
    { key: 'team', label: 'Team' },
    { key: 'billing', label: 'Plan & billing' },
    ...(admin ? [{ key: 'audit' as const, label: 'Audit log' }] : []),
  ]
  const requested = params.get('tab') as Tab | null
  const tab = tabs.some((t) => t.key === requested) ? (requested as Tab) : 'security'

  return (
    <>
      <PageHeader title="Settings" subtitle="Your account, your organization and your team" />
      <div className="mb-4 flex gap-1 overflow-x-auto whitespace-nowrap border-b border-line" role="tablist">
        {tabs.map((t) => (
          <button
            key={t.key}
            role="tab"
            aria-selected={tab === t.key}
            onClick={() => setParams({ tab: t.key })}
            className={`-mb-px border-b-2 px-3 py-2 text-[13px] ${tab === t.key ? 'border-accent font-medium text-fg' : 'border-transparent text-muted hover:text-fg'}`}
          >
            {t.label}
          </button>
        ))}
      </div>
      {tab === 'security' && <SecurityTab />}
      {tab === 'organization' && <OrganizationTab />}
      {tab === 'team' && <TeamTab />}
      {tab === 'billing' && <BillingTab />}
      {tab === 'audit' && admin && <AuditTab />}
    </>
  )
}

function Section({ title, hint, actions, children }: { title: string; hint?: string; actions?: ReactNode; children: ReactNode }) {
  return (
    <Card className="mb-4">
      <div className="flex items-center justify-between gap-4 border-b border-line px-4 py-3">
        <div>
          <h2 className="text-sm font-semibold">{title}</h2>
          {hint && <p className="text-xs text-muted">{hint}</p>}
        </div>
        {actions}
      </div>
      {children}
    </Card>
  )
}

const Th = ({ children }: { children?: ReactNode }) => <th className="px-4 py-2 font-medium">{children}</th>
const theadClass = 'border-b border-line text-[11px] uppercase tracking-wide text-muted'

// ====================================================================== Security

function SecurityTab() {
  return (
    <>
      <PasswordCard />
      <MfaCard />
      <SessionsCard />
    </>
  )
}

const passwordSchema = z
  .object({
    currentPassword: z.string().min(1, 'Enter your current password'),
    newPassword: z.string().min(8, 'Use at least 8 characters').max(128),
    confirm: z.string(),
  })
  .refine((v) => v.newPassword === v.confirm, { message: 'Passwords do not match', path: ['confirm'] })

function PasswordCard() {
  const {
    register,
    handleSubmit,
    reset,
    formState: { errors },
  } = useForm<z.infer<typeof passwordSchema>>({ resolver: zodResolver(passwordSchema) })
  const qc = useQueryClient()
  const change = useMutation({
    mutationFn: async (v: z.infer<typeof passwordSchema>) => api.post('/auth/change-password', { currentPassword: v.currentPassword, newPassword: v.newPassword }),
    onSuccess: () => {
      toast.success('Password changed. Your other sessions were signed out.')
      reset()
      void qc.invalidateQueries({ queryKey: ['sessions'] })
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  return (
    <Section title="Password" hint="Changing it signs you out everywhere else.">
      <form onSubmit={handleSubmit((v) => change.mutate(v))} noValidate className="grid max-w-md gap-3 p-4">
        <Field label="Current password" type="password" autoComplete="current-password" error={errors.currentPassword?.message} {...register('currentPassword')} />
        <Field label="New password" type="password" autoComplete="new-password" error={errors.newPassword?.message} {...register('newPassword')} />
        <Field label="Confirm new password" type="password" autoComplete="new-password" error={errors.confirm?.message} {...register('confirm')} />
        <div>
          <Button type="submit" variant="primary" loading={change.isPending}>
            Change password
          </Button>
        </div>
      </form>
    </Section>
  )
}

async function refreshProfile() {
  const { data } = await api.get<User>('/auth/me')
  useAuth.getState().setUser(data)
}

function MfaCard() {
  const user = useAuth((s) => s.user)
  const [dialog, setDialog] = useState<'enable' | 'disable' | null>(null)
  return (
    <Section
      title="Two-factor authentication"
      hint="Ask for a code from an authenticator app (Google Authenticator, 1Password, Authy…) when you sign in."
      actions={
        user?.mfaEnabled ? (
          <Button variant="danger" onClick={() => setDialog('disable')}>
            Turn off
          </Button>
        ) : (
          <Button variant="primary" className="shrink-0" onClick={() => setDialog('enable')}>
            <ShieldCheck className="h-3.5 w-3.5" /> Set up
          </Button>
        )
      }
    >
      <div className="p-4 text-[13px]">
        {user?.mfaEnabled ? <Badge tone="green">● On</Badge> : <Badge tone="amber">○ Off</Badge>}
        <span className="ml-2 text-muted">{user?.mfaEnabled ? 'A code is required at every sign-in.' : 'Your account is protected by your password only.'}</span>
      </div>
      {dialog === 'enable' && <EnableMfaModal onClose={() => setDialog(null)} />}
      {dialog === 'disable' && <DisableMfaModal onClose={() => setDialog(null)} />}
    </Section>
  )
}

function EnableMfaModal({ onClose }: { onClose: () => void }) {
  const [setup, setSetup] = useState<MfaSetup | null>(null)
  const [codes, setCodes] = useState<string[] | null>(null)
  const [code, setCode] = useState('')
  const start = useMutation({
    mutationFn: async () => (await api.post<MfaSetup>('/auth/mfa/setup')).data,
    onSuccess: setSetup,
    onError: (e) => toast.error(errorMessage(e)),
  })
  const enable = useMutation({
    mutationFn: async () => (await api.post<{ recoveryCodes: string[] }>('/auth/mfa/enable', { code: code.trim() })).data,
    onSuccess: async (r) => {
      setCodes(r.recoveryCodes)
      await refreshProfile()
    },
    onError: (e) => toast.error(errorMessage(e)),
  })

  if (codes) {
    const text = codes.join('\n')
    return (
      <Modal title="Save your recovery codes" onClose={onClose}>
        <p className="mb-3 text-xs text-muted">
          Two-factor authentication is on. If you lose your phone, each of these codes signs you in once. They are shown only now, so store them somewhere safe.
        </p>
        <div className="grid grid-cols-2 gap-1 rounded-md border border-line bg-bg p-3 font-mono text-xs" data-testid="recovery-codes">
          {codes.map((c) => (
            <span key={c}>{c}</span>
          ))}
        </div>
        <div className="mt-4 flex justify-end gap-2">
          <CopyButton text={text} label="Copy codes" />
          <Button
            onClick={() => {
              const a = document.createElement('a')
              a.href = URL.createObjectURL(new Blob([text + '\n'], { type: 'text/plain' }))
              a.download = 'dsecure-recovery-codes.txt'
              a.click()
              URL.revokeObjectURL(a.href)
            }}
          >
            <Download className="h-3.5 w-3.5" /> Download
          </Button>
          <Button variant="primary" onClick={onClose}>
            I’ve saved them
          </Button>
        </div>
      </Modal>
    )
  }

  return (
    <Modal title="Set up two-factor authentication" onClose={onClose}>
      {!setup ? (
        <div className="space-y-3 text-xs text-muted">
          <p>You’ll need an authenticator app on your phone. We’ll show a QR code to scan, then ask for the 6-digit code it displays.</p>
          <div className="flex justify-end gap-2">
            <Button onClick={onClose}>Cancel</Button>
            <Button variant="primary" onClick={() => start.mutate()} loading={start.isPending}>
              Start
            </Button>
          </div>
        </div>
      ) : (
        <form
          onSubmit={(e) => {
            e.preventDefault()
            enable.mutate()
          }}
          className="space-y-3"
        >
          <p className="text-xs text-muted">1. Scan this QR code with your authenticator app.</p>
          <div className="mx-auto w-fit rounded-md bg-white p-3">
            <QRCodeSVG value={setup.otpAuthUri} size={168} />
          </div>
          <p className="text-xs text-muted">
            Can’t scan? Enter this key manually: <code className="break-all font-mono text-fg">{setup.secret}</code>
          </p>
          <p className="text-xs text-muted">2. Enter the 6-digit code it shows.</p>
          <Field label="Code" inputMode="numeric" autoComplete="one-time-code" maxLength={6} value={code} onChange={(e) => setCode(e.target.value)} autoFocus />
          <div className="flex justify-end gap-2">
            <Button type="button" onClick={onClose}>
              Cancel
            </Button>
            <Button type="submit" variant="primary" loading={enable.isPending} disabled={code.trim().length !== 6}>
              Turn on
            </Button>
          </div>
        </form>
      )}
    </Modal>
  )
}

function DisableMfaModal({ onClose }: { onClose: () => void }) {
  const [password, setPassword] = useState('')
  const [code, setCode] = useState('')
  const disable = useMutation({
    mutationFn: async () => api.post('/auth/mfa/disable', { password, code: code.trim() }),
    onSuccess: async () => {
      await refreshProfile()
      toast.success('Two-factor authentication turned off')
      onClose()
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  return (
    <Modal title="Turn off two-factor authentication" onClose={onClose}>
      <form
        onSubmit={(e) => {
          e.preventDefault()
          disable.mutate()
        }}
        className="space-y-3"
      >
        <p className="text-xs text-muted">Confirm it’s you: enter your password and a current code (or a recovery code).</p>
        <Field label="Password" type="password" autoComplete="current-password" value={password} onChange={(e) => setPassword(e.target.value)} autoFocus />
        <Field label="Authentication code" autoComplete="one-time-code" value={code} onChange={(e) => setCode(e.target.value)} />
        <div className="flex justify-end gap-2">
          <Button type="button" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" variant="danger" loading={disable.isPending} disabled={!password || !code.trim()}>
            Turn off
          </Button>
        </div>
      </form>
    </Modal>
  )
}

/** "Chrome on Windows"-style label from a user-agent string; falls back to the raw text. */
function deviceLabel(ua: string | null): string {
  if (!ua) return 'Unknown device'
  const browser = /Edg\//.test(ua) ? 'Edge' : /OPR\//.test(ua) ? 'Opera' : /Chrome\//.test(ua) ? 'Chrome' : /Firefox\//.test(ua) ? 'Firefox' : /Safari\//.test(ua) ? 'Safari' : null
  const os = /Windows/.test(ua) ? 'Windows' : /Android/.test(ua) ? 'Android' : /iPhone|iPad/.test(ua) ? 'iOS' : /Mac OS X/.test(ua) ? 'macOS' : /Linux/.test(ua) ? 'Linux' : null
  return browser && os ? `${browser} on ${os}` : (browser ?? os ?? ua.slice(0, 60))
}

function SessionsCard() {
  const qc = useQueryClient()
  const { data, isLoading, error, refetch } = useQuery({ queryKey: ['sessions'], queryFn: async () => (await api.get<Session[]>('/auth/sessions')).data })
  const done = () => void qc.invalidateQueries({ queryKey: ['sessions'] })
  const revoke = useMutation({
    mutationFn: async (id: string) => api.delete(`/auth/sessions/${id}`),
    onSuccess: () => {
      toast.success('Session signed out')
      done()
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const revokeOthers = useMutation({
    mutationFn: async () => api.post('/auth/sessions/revoke-others'),
    onSuccess: () => {
      toast.success('Signed out of all other sessions')
      done()
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const others = data?.filter((s) => !s.isCurrent).length ?? 0
  return (
    <Section
      title="Active sessions"
      hint="Where you are signed in. A signed-out device stops working within about 15 minutes."
      actions={
        others > 0 && (
          <Button onClick={() => revokeOthers.mutate()} loading={revokeOthers.isPending}>
            <LogOut className="h-3.5 w-3.5" /> Sign out all others
          </Button>
        )
      }
    >
      {isLoading ? (
        <div className="p-4">
          <Skeleton className="h-9 w-full" />
        </div>
      ) : error ? (
        <ErrorState message={errorMessage(error)} onRetry={() => void refetch()} />
      ) : (
        <table className="w-full text-left">
          <thead className={theadClass}>
            <tr>
              <Th>Device</Th>
              <Th>Organization</Th>
              <Th>IP address</Th>
              <Th>Signed in</Th>
              <Th>Last active</Th>
              <th className="w-10" />
            </tr>
          </thead>
          <tbody>
            {data?.map((s) => (
              <tr key={s.id} className="border-b border-line last:border-0">
                <td className="px-4 py-2" title={s.userAgent ?? undefined}>
                  <Laptop className="mr-1.5 inline h-3.5 w-3.5 text-muted" aria-hidden />
                  {deviceLabel(s.userAgent)} {s.isCurrent && <Badge tone="green">This device</Badge>}
                </td>
                <td className="px-4 py-2 text-muted">{s.organizationName}</td>
                <td className="px-4 py-2 font-mono text-xs text-muted">{s.ip ?? '—'}</td>
                <td className="px-4 py-2 text-muted">{timeAgo(s.signedInAt)}</td>
                <td className="px-4 py-2 text-muted">{timeAgo(s.lastActiveAt)}</td>
                <td className="px-2 py-2">
                  {!s.isCurrent && (
                    <Button variant="ghost" aria-label="Sign out this session" onClick={() => revoke.mutate(s.id)}>
                      <LogOut className="h-3.5 w-3.5" />
                    </Button>
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </Section>
  )
}

// ====================================================================== Organization

function OrganizationTab() {
  const user = useAuth((s) => s.user)
  const qc = useQueryClient()
  const navigate = useNavigate()
  const admin = canAdminister(user)
  const [name, setName] = useState('')
  const [newOrg, setNewOrg] = useState('')
  const [retentionDays, setRetentionDays] = useState('')

  const org = useQuery({ queryKey: ['organization'], queryFn: async () => (await api.get<Organization>('/organization')).data })
  const mine = useQuery({ queryKey: ['organizations'], queryFn: async () => (await api.get<OrganizationSummary[]>('/organizations')).data })

  const rename = useMutation({
    mutationFn: async () => api.put('/organization', { name: name.trim() }),
    onSuccess: async () => {
      toast.success('Organization renamed')
      setName('')
      await refreshProfile()
      void qc.invalidateQueries({ queryKey: ['organization'] })
      void qc.invalidateQueries({ queryKey: ['organizations'] })
    },
    onError: (e) => toast.error(errorMessage(e)),
  })

  const setRetention = useMutation({
    mutationFn: async (days: number | null) => api.put('/organization/log-retention', { days }),
    onSuccess: () => {
      toast.success('Log retention updated')
      setRetentionDays('')
      void qc.invalidateQueries({ queryKey: ['organization'] })
    },
    onError: (e) => toast.error(errorMessage(e)),
  })

  async function switchTo(id: string) {
    const { data } = await api.post<AuthResponse>('/auth/switch-organization', { organizationId: id })
    qc.clear() // never leave the previous organization's data in the cache
    useAuth.getState().setSession(data)
    navigate('/overview')
  }
  const switchOrg = useMutation({ mutationFn: switchTo, onError: (e) => toast.error(errorMessage(e)) })
  const create = useMutation({
    mutationFn: async () => {
      const { data } = await api.post<OrganizationSummary>('/organizations', { name: newOrg.trim() })
      await switchTo(data.id)
    },
    onSuccess: () => toast.success('Organization created'),
    onError: (e) => toast.error(errorMessage(e)),
  })

  return (
    <>
      <Section title="This organization" hint={org.data ? `${org.data.memberCount} member${org.data.memberCount === 1 ? '' : 's'} · created ${fmt(org.data.createdAt)}` : undefined}>
        <form
          className="flex max-w-md items-end gap-2 p-4"
          onSubmit={(e) => {
            e.preventDefault()
            if (name.trim()) rename.mutate()
          }}
        >
          <Field className="flex-1" label="Organization name" placeholder={org.data?.name} value={name} onChange={(e) => setName(e.target.value)} disabled={!admin} maxLength={120} />
          {admin && (
            <Button type="submit" variant="primary" loading={rename.isPending} disabled={!name.trim()}>
              Rename
            </Button>
          )}
        </form>
        {!admin && <p className="px-4 pb-4 text-xs text-muted">Only owners and administrators can rename the organization.</p>}
      </Section>

      <Section
        title="Log retention"
        hint={org.data ? `Logs older than ${org.data.logRetentionDays} days are deleted automatically${org.data.logRetentionIsDefault ? ' (server default)' : ''}. Maximum ${org.data.maxLogRetentionDays} days.` : undefined}
      >
        <form
          className="flex max-w-md flex-wrap items-end gap-2 p-4"
          onSubmit={(e) => {
            e.preventDefault()
            const days = Number(retentionDays)
            if (Number.isInteger(days) && days >= 1) setRetention.mutate(days)
          }}
        >
          <Field
            className="w-40"
            label="Keep logs for (days)"
            type="number"
            min={1}
            max={org.data?.maxLogRetentionDays}
            placeholder={String(org.data?.logRetentionDays ?? '')}
            value={retentionDays}
            onChange={(e) => setRetentionDays(e.target.value)}
            disabled={!admin}
          />
          {admin && (
            <>
              <Button type="submit" variant="primary" loading={setRetention.isPending} disabled={!retentionDays}>
                Save
              </Button>
              <Button type="button" variant="ghost" disabled={org.data?.logRetentionIsDefault || setRetention.isPending} onClick={() => setRetention.mutate(null)}>
                Use default
              </Button>
            </>
          )}
        </form>
        <p className="px-4 pb-4 text-xs text-muted">
          {admin ? 'Shortening retention permanently deletes older logs at the next cleanup (hourly). This cannot be undone.' : 'Only owners and administrators can change log retention.'}
        </p>
      </Section>

      <Section title="Your organizations" hint="Switch between the organizations you belong to, or start a new one.">
        <table className="w-full text-left">
          <thead className={theadClass}>
            <tr>
              <Th>Name</Th>
              <Th>Your role</Th>
              <th className="w-28" />
            </tr>
          </thead>
          <tbody>
            {mine.data?.map((o) => (
              <tr key={o.id} className="border-b border-line last:border-0">
                <td className="px-4 py-2 font-medium">{o.name}</td>
                <td className="px-4 py-2">
                  <Badge tone={roleTone(o.role)}>{o.role}</Badge>
                </td>
                <td className="px-2 py-2 text-right">
                  {o.isCurrent ? <Badge tone="green">Current</Badge> : <Button onClick={() => switchOrg.mutate(o.id)}>Switch</Button>}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
        <form
          className="flex max-w-md items-end gap-2 border-t border-line p-4"
          onSubmit={(e) => {
            e.preventDefault()
            if (newOrg.trim()) create.mutate()
          }}
        >
          <Field className="flex-1" label="New organization" placeholder="Acme Staging Ltd" value={newOrg} onChange={(e) => setNewOrg(e.target.value)} maxLength={120} />
          <Button type="submit" loading={create.isPending} disabled={!newOrg.trim()}>
            Create
          </Button>
        </form>
      </Section>
    </>
  )
}

// ====================================================================== Team

function TeamTab() {
  const me = useAuth((s) => s.user)!
  const qc = useQueryClient()
  const admin = canAdminister(me)
  const grantable = assignableRoles(me.role)

  const members = useQuery({ queryKey: ['members'], queryFn: async () => (await api.get<Member[]>('/members')).data })
  const invitations = useQuery({ queryKey: ['invitations'], queryFn: async () => (await api.get<Invitation[]>('/invitations')).data, enabled: admin })
  const refresh = () => {
    void qc.invalidateQueries({ queryKey: ['members'] })
    void qc.invalidateQueries({ queryKey: ['invitations'] })
  }

  const setRole = useMutation({
    mutationFn: async (v: { id: string; role: OrgRole }) => api.put(`/members/${v.id}/role`, { role: v.role }),
    onSuccess: () => {
      toast.success('Role updated')
      refresh()
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const remove = useMutation({
    mutationFn: async (id: string) => api.delete(`/members/${id}`),
    onSuccess: () => {
      toast.success('Member removed')
      refresh()
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const invite = useMutation({
    mutationFn: async (v: { email: string; role: OrgRole }) => api.post('/invitations', v),
    onSuccess: (_r, v) => {
      toast.success(`Invitation sent to ${v.email}`)
      refresh()
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const revoke = useMutation({
    mutationFn: async (id: string) => api.delete(`/invitations/${id}`),
    onSuccess: () => {
      toast.success('Invitation cancelled')
      refresh()
    },
    onError: (e) => toast.error(errorMessage(e)),
  })

  const [email, setEmail] = useState('')
  const [inviteRole, setInviteRole] = useState<OrgRole>('Developer')

  return (
    <>
      <Section title="Members" hint="Viewers read, Developers also change applications and alerts, Administrators also manage people and the audit log, Owners can do everything.">
        {members.isLoading ? (
          <div className="p-4">
            <Skeleton className="h-9 w-full" />
          </div>
        ) : members.error ? (
          <ErrorState message={errorMessage(members.error)} onRetry={() => void members.refetch()} />
        ) : (
          <table className="w-full text-left">
            <thead className={theadClass}>
              <tr>
                <Th>Name</Th>
                <Th>Email</Th>
                <Th>Role</Th>
                <Th>2FA</Th>
                <Th>Joined</Th>
                <th className="w-10" />
              </tr>
            </thead>
            <tbody>
              {members.data?.map((m) => {
                const isMe = m.userId === me.id
                // Mirrors the server's rule (RolePolicy); the server is what actually enforces it.
                const manageable = admin && !isMe && (m.role !== 'Owner' || me.role === 'Owner')
                return (
                  <tr key={m.userId} className="border-b border-line last:border-0">
                    <td className="px-4 py-2 font-medium">
                      {m.displayName} {isMe && <span className="text-xs font-normal text-muted">(you)</span>}
                    </td>
                    <td className="px-4 py-2 text-muted">{m.email}</td>
                    <td className="px-4 py-2">
                      {manageable ? (
                        <select
                          aria-label={`Role of ${m.displayName}`}
                          className={selectClass}
                          value={m.role}
                          onChange={(e) => setRole.mutate({ id: m.userId, role: e.target.value as OrgRole })}
                        >
                          {ROLES.filter((r) => grantable.includes(r) || r === m.role).map((r) => (
                            <option key={r} disabled={!grantable.includes(r)}>
                              {r}
                            </option>
                          ))}
                        </select>
                      ) : (
                        <Badge tone={roleTone(m.role)}>{m.role}</Badge>
                      )}
                    </td>
                    <td className="px-4 py-2">{m.mfaEnabled ? <Badge tone="green">On</Badge> : <Badge>Off</Badge>}</td>
                    <td className="px-4 py-2 text-muted">{timeAgo(m.joinedAt)}</td>
                    <td className="px-2 py-2">
                      {(manageable || (isMe && admin && m.role !== 'Owner')) && (
                        <Button
                          variant="ghost"
                          aria-label={isMe ? 'Leave organization' : `Remove ${m.displayName}`}
                          onClick={() => {
                            const msg = isMe ? 'Leave this organization? You will lose access to it.' : `Remove ${m.displayName}? They lose access immediately.`
                            if (confirm(msg)) remove.mutate(m.userId)
                          }}
                        >
                          <UserMinus className="h-3.5 w-3.5" />
                        </Button>
                      )}
                    </td>
                  </tr>
                )
              })}
            </tbody>
          </table>
        )}
      </Section>

      {admin && (
        <Section title="Invite people" hint="They get an email with a link. The invitation works once and expires after 7 days.">
          <form
            className="flex flex-wrap items-end gap-2 p-4"
            onSubmit={(e) => {
              e.preventDefault()
              invite.mutate({ email: email.trim(), role: inviteRole }, { onSuccess: () => setEmail('') })
            }}
          >
            <Field className="w-full sm:w-72" label="Email" type="email" placeholder="teammate@company.com" value={email} onChange={(e) => setEmail(e.target.value)} />
            <div>
              <label htmlFor="invite-role" className="mb-1 block text-xs font-medium text-muted">
                Role
              </label>
              <select id="invite-role" className={selectClass} value={inviteRole} onChange={(e) => setInviteRole(e.target.value as OrgRole)}>
                {grantable.map((r) => (
                  <option key={r}>{r}</option>
                ))}
              </select>
            </div>
            <Button type="submit" variant="primary" loading={invite.isPending} disabled={!email.trim()}>
              <Mail className="h-3.5 w-3.5" /> Send invitation
            </Button>
          </form>
          {invitations.data?.length ? (
            <table className="w-full border-t border-line text-left">
              <thead className={theadClass}>
                <tr>
                  <Th>Email</Th>
                  <Th>Role</Th>
                  <Th>Invited by</Th>
                  <Th>Status</Th>
                  <th className="w-24" />
                </tr>
              </thead>
              <tbody>
                {invitations.data.map((i) => (
                  <tr key={i.id} className="border-b border-line last:border-0">
                    <td className="px-4 py-2">{i.email}</td>
                    <td className="px-4 py-2">
                      <Badge tone={roleTone(i.role)}>{i.role}</Badge>
                    </td>
                    <td className="px-4 py-2 text-muted">{i.invitedBy}</td>
                    <td className="px-4 py-2">{i.expired ? <Badge tone="red">Expired</Badge> : <Badge tone="amber">Pending</Badge>}</td>
                    <td className="px-2 py-2 text-right">
                      <Button variant="ghost" title="Send again" aria-label={`Send invitation again to ${i.email}`} onClick={() => invite.mutate({ email: i.email, role: i.role })}>
                        <Mail className="h-3.5 w-3.5" />
                      </Button>
                      <Button variant="ghost" aria-label={`Cancel invitation for ${i.email}`} onClick={() => revoke.mutate(i.id)}>
                        <Trash2 className="h-3.5 w-3.5" />
                      </Button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          ) : null}
        </Section>
      )}
    </>
  )
}

// ====================================================================== Audit log

const AUDIT_FILTERS: { value: string; label: string }[] = [
  { value: '', label: 'All activity' },
  { value: 'auth.', label: 'Sign-in & security' },
  { value: 'org.', label: 'Organization' },
  { value: 'member.', label: 'Members & invitations' },
  { value: 'application.', label: 'Applications' },
  { value: 'apikey.', label: 'API keys' },
  { value: 'alertrule.', label: 'Alert rules' },
  { value: 'channel.', label: 'Notification channels' },
]

function AuditTab() {
  const [filter, setFilter] = useState('')
  const q = useInfiniteQuery({
    queryKey: ['audit', filter],
    queryFn: async ({ pageParam }) => (await api.get<AuditPage>('/audit-logs', { params: { action: filter || undefined, before: pageParam, limit: 50 } })).data,
    initialPageParam: undefined as number | undefined,
    getNextPageParam: (last) => last.nextBefore ?? undefined,
  })
  const rows = q.data?.pages.flatMap((p) => p.items) ?? []
  return (
    <Section
      title="Audit log"
      hint="Who did what, newest first. Entries cannot be edited or deleted."
      actions={
        <select aria-label="Filter activity" className={selectClass} value={filter} onChange={(e) => setFilter(e.target.value)}>
          {AUDIT_FILTERS.map((f) => (
            <option key={f.value} value={f.value}>
              {f.label}
            </option>
          ))}
        </select>
      }
    >
      {q.isLoading ? (
        <div className="p-4">
          <Skeleton className="h-9 w-full" />
        </div>
      ) : q.error ? (
        <ErrorState message={errorMessage(q.error)} onRetry={() => void q.refetch()} />
      ) : !rows.length ? (
        <EmptyState title="Nothing recorded yet" />
      ) : (
        <>
          <table className="w-full text-left">
            <thead className={theadClass}>
              <tr>
                <Th>When</Th>
                <Th>Who</Th>
                <Th>Action</Th>
                <Th>Details</Th>
                <Th>IP</Th>
              </tr>
            </thead>
            <tbody>
              {rows.map((e) => (
                <tr key={e.id} className="border-b border-line align-top last:border-0">
                  <td className="whitespace-nowrap px-4 py-2 text-muted">{fmt(e.timestamp)}</td>
                  <td className="px-4 py-2">{e.actorEmail ?? <span className="text-muted">system</span>}</td>
                  <td className="px-4 py-2 font-mono text-xs">{e.action}</td>
                  <td className="px-4 py-2 text-muted">{e.detail ?? '—'}</td>
                  <td className="px-4 py-2 font-mono text-xs text-muted">{e.ip ?? '—'}</td>
                </tr>
              ))}
            </tbody>
          </table>
          {q.hasNextPage && (
            <div className="border-t border-line p-3 text-center">
              <Button onClick={() => void q.fetchNextPage()} loading={q.isFetchingNextPage}>
                Load older entries
              </Button>
            </div>
          )}
        </>
      )}
    </Section>
  )
}
