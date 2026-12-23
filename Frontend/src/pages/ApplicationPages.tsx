import { zodResolver } from '@hookform/resolvers/zod'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Activity, AlertTriangle, ArrowLeft, CheckCircle2, Circle, Gauge, GitBranch, KeyRound, Pencil, Plus, ScrollText, Search, Trash2 } from 'lucide-react'
import { useState } from 'react'
import { useForm } from 'react-hook-form'
import { Link, useNavigate, useParams } from 'react-router-dom'
import { z } from 'zod'
import { DataTable } from '../components/DataTable'
import { Badge, Button, Card, CopyButton, ErrorState, Field, Modal, PageHeader, Skeleton, StatTile, Tabs, selectClass, timeAgo } from '../components/ui'
import { api, errorMessage } from '../lib/api'
import { LIVE, LIVE_HEAVY } from '../lib/live'
import { ENVIRONMENTS, type ApiKey, type ApmService, type Application, type CreatedApiKey, type LogStats } from '../lib/types'
import { useUrlParams } from '../lib/url'
import { ingestUrl, otelEnv } from '../lib/integration'
import { canWrite, useAuth } from '../store/auth'
import { toast } from '../store/ui'
import { fmtMs } from './TracePages'

export const useApplications = () =>
  useQuery({ queryKey: ['applications'], meta: LIVE_HEAVY, queryFn: async () => (await api.get<Application[]>('/applications')).data })

export function HealthBadge({ health }: { health: Application['health'] }) {
  if (health === 'Healthy') return <Badge tone="green">● Receiving data</Badge>
  if (health === 'Stale') return <Badge tone="amber">● No recent data</Badge>
  return <Badge>○ Waiting for first data</Badge>
}

const envTone = (e: string) => (e === 'Production' ? 'red' : e === 'Staging' ? 'amber' : 'blue')

// ------------------------------------------------------------------ list
const createSchema = z.object({
  name: z.string().trim().min(1, 'Name is required').max(120),
  description: z.string().max(500).optional(),
  environment: z.enum(['Development', 'Testing', 'Staging', 'Production']),
  technology: z.string().max(60).optional(),
  url: z.string().max(500).optional().refine((v) => !v || /^https?:\/\/\S+$/i.test(v), 'Must start with http:// or https://'),
})
type CreateForm = z.infer<typeof createSchema>

/** Registers a new application, or edits `app` (name, description, technology, URL and environment). */
function ApplicationFormModal({ onClose, app: existing }: { onClose: () => void; app?: Application }) {
  const qc = useQueryClient()
  const navigate = useNavigate()
  const {
    register,
    handleSubmit,
    formState: { errors },
  } = useForm<CreateForm>({
    resolver: zodResolver(createSchema),
    defaultValues: existing
      ? {
          name: existing.name,
          environment: existing.environment,
          description: existing.description ?? '',
          technology: existing.technology ?? '',
          url: existing.url ?? '',
        }
      : { environment: 'Production' },
  })

  const create = useMutation({
    mutationFn: async (v: CreateForm) => {
      const body = { ...v, description: v.description || null, technology: v.technology || null, url: v.url || null }
      return (existing ? await api.put<Application>(`/applications/${existing.id}`, body) : await api.post<Application>('/applications', body)).data
    },
    onSuccess: (app) => {
      void qc.invalidateQueries({ queryKey: ['applications'] })
      if (existing) {
        toast.success(`Application “${app.name}” updated`)
        onClose()
        return
      }
      toast.success(`Application “${app.name}” created`)
      navigate(`/applications/${app.id}`)
    },
    onError: (e) => toast.error(errorMessage(e)),
  })

  return (
    <Modal title={existing ? 'Edit application' : 'Register application'} onClose={onClose}>
      <form onSubmit={handleSubmit((v) => create.mutate(v))} noValidate className="space-y-3">
        <Field label="Name" placeholder="Orders API" autoFocus error={errors.name?.message} {...register('name')} />
        <div>
          <label htmlFor="env" className="mb-1 block text-xs font-medium text-muted">
            Environment
          </label>
          <select id="env" className={`${selectClass} w-full`} {...register('environment')}>
            {ENVIRONMENTS.map((e) => (
              <option key={e}>{e}</option>
            ))}
          </select>
        </div>
        <Field label="Technology (optional)" placeholder=".NET, Node.js, Python…" error={errors.technology?.message} {...register('technology')} />
        <Field label="Application URL (optional)" placeholder="https://orders.example.com" error={errors.url?.message} {...register('url')} />
        <Field label="Description (optional)" error={errors.description?.message} {...register('description')} />
        <div className="flex justify-end gap-2 pt-1">
          <Button type="button" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" variant="primary" loading={create.isPending}>
            {existing ? 'Save' : 'Register'}
          </Button>
        </div>
      </form>
    </Modal>
  )
}

const DAY_MS = 24 * 3600_000
const last24h = () => {
  const to = new Date()
  return { from: new Date(to.getTime() - DAY_MS).toISOString(), to: to.toISOString() }
}

/** APM service rows of the last 24 hours, for one application or all of them. */
const useServices24h = (applicationId?: string) =>
  useQuery({
    queryKey: ['apm-services-24h', applicationId ?? 'all'],
    meta: LIVE_HEAVY,
    queryFn: async () => (await api.get<ApmService[]>('/apm/services', { params: { applicationId, ...last24h() } })).data,
  })

/** Requests and failed requests per application. */
function trafficByApp(services: ApmService[]) {
  const byApp = new Map<string, { requests: number; errors: number }>()
  for (const s of services) {
    const t = byApp.get(s.applicationId) ?? { requests: 0, errors: 0 }
    byApp.set(s.applicationId, { requests: t.requests + s.requests, errors: t.errors + s.errors })
  }
  return byApp
}

const errorShare = (t: { requests: number; errors: number }) => (t.requests ? `${((t.errors / t.requests) * 100).toFixed(1)}%` : '—')

const HEALTH: { key: Application['health']; label: string; tone: string }[] = [
  { key: 'Healthy', label: 'Receiving data', tone: 'text-emerald-500' },
  { key: 'Stale', label: 'No recent data', tone: 'text-amber-500' },
  { key: 'NoData', label: 'Waiting for data', tone: 'text-muted' },
]

function QuickLinks({ app }: { app: Application }) {
  const links = [
    { to: `/logs?app=${app.id}`, label: 'Logs', icon: ScrollText },
    { to: `/apm?app=${app.id}&range=24h`, label: 'APM', icon: Gauge },
    { to: `/traces?app=${app.id}&range=24h`, label: 'Traces', icon: GitBranch },
    { to: `/metrics?app=${app.id}`, label: 'Metrics', icon: Activity },
  ]
  return (
    <span className="inline-flex gap-1">
      {links.map(({ to, label, icon: Icon }) => (
        <Link key={label} to={to} title={`${label} of ${app.name}`} aria-label={`${label} of ${app.name}`} className="grid h-7 w-7 place-items-center rounded-md border border-line text-muted hover:bg-panel2 hover:text-fg">
          <Icon className="h-3.5 w-3.5" aria-hidden />
        </Link>
      ))}
    </span>
  )
}

export function ApplicationsPage() {
  const { data, isLoading, error, refetch } = useApplications()
  const services = useServices24h()
  const user = useAuth((s) => s.user)
  const navigate = useNavigate()
  const [creating, setCreating] = useState(false)
  const [params, set] = useUrlParams()
  const [find, setFind] = useState('')
  const health = HEALTH.find((h) => h.key === params.get('health'))?.key
  const environment = ENVIRONMENTS.find((e) => e === params.get('environment'))
  const text = find.trim().toLowerCase()
  const rows = data?.filter(
    (a) => (!health || a.health === health) && (!environment || a.environment === environment) && (!text || `${a.name} ${a.technology ?? ''} ${a.description ?? ''}`.toLowerCase().includes(text)),
  )
  const traffic = trafficByApp(services.data ?? [])

  const newButton = canWrite(user) ? (
    <Button variant="primary" onClick={() => setCreating(true)}>
      <Plus className="h-3.5 w-3.5" /> Register application
    </Button>
  ) : null

  return (
    <>
      <PageHeader title="Applications" subtitle="Services that send telemetry to dSecure" actions={newButton} />
      {!!data?.length && (
        <>
          <div className="mb-3 grid grid-cols-2 gap-3 lg:grid-cols-4">
            <StatTile label="All applications" value={data.length} onClick={() => set({ health: '' })} active={!health} />
            {HEALTH.map((h) => (
              <StatTile key={h.key} label={h.label} tone={h.tone} value={data.filter((a) => a.health === h.key).length} active={health === h.key} onClick={() => set({ health: health === h.key ? '' : h.key })} />
            ))}
          </div>
          <Card className="mb-3 flex flex-wrap items-center gap-2 p-2.5">
            <div className="relative w-full min-w-0 sm:w-auto sm:flex-1">
              <Search className="pointer-events-none absolute left-2 top-2 h-4 w-4 text-muted" aria-hidden />
              <input
                aria-label="Find an application"
                value={find}
                onChange={(e) => setFind(e.target.value)}
                placeholder="Find by name, technology or description…"
                className="h-8 w-full rounded-md border border-line bg-panel pl-8 pr-2 text-[13px] placeholder:text-muted/60"
              />
            </div>
            <select aria-label="Environment" className={`${selectClass} w-full sm:w-auto`} value={environment ?? ''} onChange={(e) => set({ environment: e.target.value })}>
              <option value="">All environments</option>
              {ENVIRONMENTS.map((e) => (
                <option key={e}>{e}</option>
              ))}
            </select>
          </Card>
        </>
      )}
      {services.error && <p role="alert" className="mb-2 text-xs text-red-500">Request figures could not be loaded: {errorMessage(services.error)}</p>}
      <Card>
        <DataTable
          q={{ data: rows, isLoading, error, refetch }}
          rowKey={(a) => a.id}
          onRow={(a) => navigate(`/applications/${a.id}`)}
          minWidth={940}
          empty={
            data?.length
              ? { title: 'No application matches', hint: 'Clear the search or filters to see all of them.' }
              : { title: 'No applications yet', hint: 'Register your first application, generate an API key and start sending logs.', action: newButton }
          }
          cols={[
            {
              header: 'Name',
              card: 'title',
              sort: (a) => a.name,
              cell: (a) => (
                <Link to={`/applications/${a.id}`} className="font-medium text-accent hover:underline">
                  {a.name}
                </Link>
              ),
            },
            { header: 'Environment', width: '7.5rem', cell: (a) => <Badge tone={envTone(a.environment)}>{a.environment}</Badge> },
            { header: 'Status', width: '10rem', cell: (a) => <HealthBadge health={a.health} /> },
            {
              header: 'Requests 24h',
              width: '7.5rem',
              right: true,
              sort: (a) => traffic.get(a.id)?.requests ?? 0,
              cell: (a) => (services.data ? (traffic.get(a.id)?.requests ?? 0).toLocaleString() : '—'),
            },
            {
              header: 'Errors 24h',
              width: '6.5rem',
              right: true,
              sort: (a) => traffic.get(a.id)?.errors ?? 0,
              cell: (a) => {
                const t = traffic.get(a.id)
                return <span className={t?.errors ? 'text-red-500' : ''}>{t ? errorShare(t) : '—'}</span>
              },
            },
            { header: 'Last telemetry', width: '7.5rem', cell: (a) => <span className="text-muted">{timeAgo(a.lastTelemetryAt)}</span> },
            { header: 'Keys', width: '4rem', right: true, cell: (a) => a.activeKeyCount },
            { header: 'Open', width: '10rem', cell: (a) => <QuickLinks app={a} /> },
          ]}
        />
      </Card>
      {creating && <ApplicationFormModal onClose={() => setCreating(false)} />}
    </>
  )
}

function OverviewPanel({ app, onTab }: { app: Application; onTab: (tab: 'keys') => void }) {
  const services = useServices24h(app.id)
  const logs = useQuery({
    queryKey: ['app-log-stats', app.id],
    meta: LIVE_HEAVY,
    queryFn: async () => (await api.get<LogStats>('/logs/stats', { params: { applicationId: app.id, ...last24h() } })).data,
  })
  const traffic = trafficByApp(services.data ?? []).get(app.id) ?? { requests: 0, errors: 0 }
  const errorLogs = logs.data?.levels.filter((l) => l.level === 'Error' || l.level === 'Critical').reduce((n, l) => n + l.count, 0)
  const steps = [
    { done: app.activeKeyCount > 0, label: 'Generate an API key', tab: 'keys' as const },
    { done: !!app.lastTelemetryAt, label: 'Connect your service and send data', tab: 'keys' as const },
  ]

  return (
    <div className="space-y-3">
      {steps.some((s) => !s.done) && (
        <Card className="p-3">
          <h2 className="mb-2 text-sm font-semibold">Finish setting up</h2>
          <ul className="space-y-1.5">
            {steps.map((s) => (
              <li key={s.label} className="flex items-center gap-2 text-[13px]">
                {s.done ? <CheckCircle2 className="h-4 w-4 text-emerald-500" aria-label="Done" /> : <Circle className="h-4 w-4 text-muted" aria-label="To do" />}
                <button className={s.done ? 'text-muted line-through' : 'text-accent hover:underline'} onClick={() => onTab(s.tab)}>
                  {s.label}
                </button>
              </li>
            ))}
          </ul>
        </Card>
      )}
      {(services.error || logs.error) && (
        <Card>
          <ErrorState message={errorMessage(services.error ?? logs.error)} onRetry={() => void Promise.all([services.refetch(), logs.refetch()])} />
        </Card>
      )}
      <div className="grid grid-cols-2 gap-3 lg:grid-cols-4">
        <StatTile label="Requests (24h)" value={services.data ? traffic.requests.toLocaleString() : '—'} />
        <StatTile label="Failed requests" value={services.data ? errorShare(traffic) : '—'} tone={traffic.errors ? 'text-red-500' : undefined} />
        <StatTile label="Logs (24h)" value={logs.data ? logs.data.total.toLocaleString() : '—'} />
        <StatTile label="Error logs (24h)" value={errorLogs?.toLocaleString() ?? '—'} tone={errorLogs ? 'text-red-500' : undefined} />
      </div>
      <Card>
        <h2 className="border-b border-line px-3 py-2.5 text-sm font-semibold">Services (24h)</h2>
        <DataTable
          q={services}
          rowKey={(s) => s.service}
          minWidth={560}
          empty={{ title: 'No traced requests in the last 24 hours', hint: 'Services appear once this application sends OpenTelemetry traces. See “How to connect” on the API keys tab.' }}
          cols={[
            {
              header: 'Service',
              cell: (s) => (
                <Link className="font-medium text-accent hover:underline" to={`/apm?app=${app.id}&service=${encodeURIComponent(s.service)}&range=24h`}>
                  {s.service}
                </Link>
              ),
            },
            { header: 'Requests', width: '8rem', right: true, cell: (s) => s.requests.toLocaleString() },
            { header: 'Error rate', width: '8rem', right: true, cell: (s) => <span className={s.errors ? 'text-red-500' : ''}>{errorShare(s)}</span> },
            { header: 'p95', width: '8rem', right: true, cell: (s) => fmtMs(s.p95Ms) },
          ]}
        />
      </Card>
    </div>
  )
}

// ------------------------------------------------------------------ detail
const keyNameSchema = z.object({ name: z.string().trim().min(1, 'Give the key a name').max(120) })

function NewKeyModal({ appId, onClose }: { appId: string; onClose: () => void }) {
  const qc = useQueryClient()
  const [created, setCreated] = useState<CreatedApiKey | null>(null)
  const {
    register,
    handleSubmit,
    formState: { errors },
  } = useForm<{ name: string }>({ resolver: zodResolver(keyNameSchema) })

  const create = useMutation({
    mutationFn: async (v: { name: string }) => (await api.post<CreatedApiKey>(`/applications/${appId}/api-keys`, v)).data,
    onSuccess: (r) => {
      setCreated(r)
      void qc.invalidateQueries({ queryKey: ['api-keys', appId] })
      void qc.invalidateQueries({ queryKey: ['applications'] })
    },
    onError: (e) => toast.error(errorMessage(e)),
  })

  if (created) {
    return (
      <Modal title="API key created" onClose={onClose}>
        <div className="mb-3 flex items-start gap-2 rounded-md border border-amber-500/40 bg-amber-500/10 p-3 text-xs">
          <AlertTriangle className="mt-0.5 h-4 w-4 shrink-0 text-amber-500" aria-hidden />
          <span>Copy this key now. For security it is stored only as a hash — it can’t be shown again.</span>
        </div>
        <code className="block break-all rounded-md border border-line bg-bg p-2.5 font-mono text-xs" data-testid="api-key-secret">
          {created.secret}
        </code>
        <p className="mt-3 text-xs text-muted">To connect without code changes, copy these settings into your application’s environment. “How to connect” below the key list shows how to start it.</p>
        <pre className="mt-1 overflow-x-auto rounded-md border border-line bg-bg p-2.5 font-mono text-[11px]">{otelEnv(created.secret)}</pre>
        <div className="mt-4 flex flex-wrap justify-end gap-2">
          <CopyButton text={otelEnv(created.secret)} label="Copy settings" />
          <CopyButton text={created.secret} label="Copy key" />
          <Button variant="primary" onClick={onClose}>
            I’ve saved it
          </Button>
        </div>
      </Modal>
    )
  }
  return (
    <Modal title="Generate API key" onClose={onClose}>
      <form onSubmit={handleSubmit((v) => create.mutate(v))} noValidate className="space-y-3">
        <Field label="Key name" placeholder="prod-server-1" autoFocus error={errors.name?.message} {...register('name')} />
        <div className="flex justify-end gap-2">
          <Button type="button" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" variant="primary" loading={create.isPending}>
            Generate
          </Button>
        </div>
      </form>
    </Modal>
  )
}

function KeysPanel({ appId, writable }: { appId: string; writable: boolean }) {
  const qc = useQueryClient()
  const [generating, setGenerating] = useState(false)
  const { data, isLoading, error, refetch } = useQuery({
    queryKey: ['api-keys', appId],
    meta: LIVE_HEAVY,
    queryFn: async () => (await api.get<ApiKey[]>(`/applications/${appId}/api-keys`)).data,
  })
  const revoke = useMutation({
    mutationFn: async (id: string) => api.delete(`/applications/${appId}/api-keys/${id}`),
    onSuccess: () => {
      toast.success('Key revoked. Applications using it can no longer send data.')
      void qc.invalidateQueries({ queryKey: ['api-keys', appId] })
      void qc.invalidateQueries({ queryKey: ['applications'] })
    },
    onError: (e) => toast.error(errorMessage(e)),
  })

  return (
    <Card>
      <div className="flex flex-wrap items-center justify-between gap-2 border-b border-line px-4 py-3">
        <div>
          <h2 className="text-sm font-semibold">API keys</h2>
          <p className="text-xs text-muted">Keys authenticate this application when it sends telemetry.</p>
        </div>
        {writable && (
          <Button variant="primary" onClick={() => setGenerating(true)}>
            <KeyRound className="h-3.5 w-3.5" /> Generate key
          </Button>
        )}
      </div>
      <DataTable
        q={{ data, isLoading, error, refetch }}
        rowKey={(k) => k.id}
        minWidth={620}
        empty={{ title: 'No API keys', hint: 'Generate a key, then use it in your service as the X-API-Key header.' }}
        cols={[
          { header: 'Name', cell: (k) => <span className="font-medium">{k.name}</span> },
          { header: 'Key', width: '9rem', cell: (k) => <span className="font-mono text-muted">{k.prefix}…</span> },
          { header: 'Created', width: '7rem', cell: (k) => <span className="text-muted">{timeAgo(k.createdAt)}</span> },
          { header: 'Last used', width: '7rem', cell: (k) => <span className="text-muted">{timeAgo(k.lastUsedAt)}</span> },
          { header: 'Status', width: '6rem', cell: (k) => (k.revokedAt ? <Badge tone="red">Revoked</Badge> : <Badge tone="green">Active</Badge>) },
          {
            header: 'Actions',
            width: '5rem',
            cell: (k) =>
              writable && !k.revokedAt ? (
                <Button
                  variant="ghost"
                  aria-label={`Revoke key ${k.name}`}
                  onClick={() => {
                    if (confirm(`Revoke “${k.name}”? Anything using this key will stop sending data immediately.`)) revoke.mutate(k.id)
                  }}
                >
                  <Trash2 className="h-3.5 w-3.5" />
                </Button>
              ) : (
                '—'
              ),
          },
        ]}
      />
      {generating && <NewKeyModal appId={appId} onClose={() => setGenerating(false)} />}
    </Card>
  )
}

const AGENTS = [
  {
    key: 'dotnet',
    label: '.NET',
    code: `# 1. Add the package (no code changes)
dotnet add package OpenTelemetry.AutoInstrumentation
# 2. Build, then start through the script in the build output folder
instrument.cmd dotnet YourApp.dll      # Linux: instrument.sh dotnet YourApp.dll`,
    note: 'On IIS, put the step 1 settings in web.config as <environmentVariable> entries inside <aspNetCore>, then run iisreset.',
  },
  {
    key: 'node',
    label: 'Node.js',
    code: `npm install --save @opentelemetry/api @opentelemetry/auto-instrumentations-node
NODE_OPTIONS="--require @opentelemetry/auto-instrumentations-node/register" node app.js`,
  },
  {
    key: 'python',
    label: 'Python',
    code: `pip install opentelemetry-distro opentelemetry-exporter-otlp
opentelemetry-bootstrap -a install
opentelemetry-instrument python app.py`,
  },
  {
    key: 'java',
    label: 'Java',
    code: `# Download once: https://github.com/open-telemetry/opentelemetry-java-instrumentation/releases/latest/download/opentelemetry-javaagent.jar
java -javaagent:opentelemetry-javaagent.jar -jar app.jar`,
  },
  {
    key: 'php',
    label: 'PHP',
    code: `pecl install opentelemetry   # then add extension=opentelemetry.so to php.ini
composer require open-telemetry/sdk open-telemetry/exporter-otlp php-http/guzzle7-adapter
# one package per framework you use, for example:
composer require open-telemetry/opentelemetry-auto-laravel
OTEL_PHP_AUTOLOAD_ENABLED=true php artisan serve`,
  },
] as const

function Snippet({ title, code }: { title: string; code: string }) {
  return (
    <div className="min-w-0">
      <div className="mb-1 flex items-center justify-between gap-2">
        <span className="text-xs font-medium text-muted">{title}</span>
        <CopyButton text={code} />
      </div>
      <pre className="overflow-x-auto rounded-md border border-line bg-bg p-3 font-mono text-xs leading-relaxed">{code}</pre>
    </div>
  )
}

function IntegrationPanel({ appName }: { appName: string }) {
  const [language, setLanguage] = useState<(typeof AGENTS)[number]['key']>('dotnet')
  const agent = AGENTS.find((a) => a.key === language)!
  const serviceName = appName.trim().toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, '') || 'my-service'
  const curl = `curl -X POST ${ingestUrl}/api/ingest/logs \\
  -H "Content-Type: application/json" \\
  -H "X-API-Key: <YOUR_API_KEY>" \\
  -d '{"logs":[{"level":"error","message":"Payment failed","service":"${serviceName}"}]}'`
  return (
    <Card className="space-y-4 p-4">
      <div>
        <h2 className="text-sm font-semibold">How to connect (no code changes)</h2>
        <p className="break-words text-xs text-muted">
          Your application sends to <code className="font-mono text-fg">{ingestUrl}</code>. You see the data here at <code className="font-mono text-fg">{window.location.origin}</code>. Keep the API key in an environment variable or secret store, never in source control.
        </p>
      </div>
      <Snippet title="1. Set these environment variables where the application runs" code={otelEnv(undefined, serviceName)} />
      <div>
        <div className="mb-1 text-xs font-medium text-muted">2. Start it with the OpenTelemetry agent for its language</div>
        <Tabs tabs={AGENTS} value={language} onChange={setLanguage} className="mb-2" />
        <Snippet title={agent.label} code={agent.code} />
        {'note' in agent && <p className="mt-1 text-xs text-muted">{agent.note}</p>}
      </div>
      <Snippet title="No agent for your language? Post logs directly" code={curl} />
      <p className="text-xs text-muted">
        Only <code className="font-mono">http/protobuf</code> is accepted (not gRPC or OTLP/JSON). Which logs are captured depends on the language and its logging library.
      </p>
    </Card>
  )
}

const APP_TABS = [
  { key: 'overview', label: 'Overview' },
  { key: 'keys', label: 'API keys' },
] as const

export function ApplicationDetailPage() {
  const { id = '' } = useParams()
  const user = useAuth((s) => s.user)
  const [params, set] = useUrlParams()
  const tab = APP_TABS.find((t) => t.key === params.get('tab'))?.key ?? 'overview'
  const setTab = (next: (typeof APP_TABS)[number]['key']) => set({ tab: next === 'overview' ? '' : next })
  const [editing, setEditing] = useState(false)
  const qc = useQueryClient()
  const navigate = useNavigate()
  const { data: app, isLoading, error, refetch } = useQuery({
    queryKey: ['applications', id],
    meta: LIVE,
    queryFn: async () => (await api.get<Application>(`/applications/${id}`)).data,
  })
  const archive = useMutation({
    mutationFn: async () => api.delete(`/applications/${id}`),
    onSuccess: () => {
      void qc.invalidateQueries({ queryKey: ['applications'] })
      toast.success('Application deleted')
      navigate('/applications')
    },
    onError: (e) => toast.error(errorMessage(e)),
  })

  if (isLoading) return <Skeleton className="h-24 w-full" />
  if (error || !app) return <Card><ErrorState message={error ? errorMessage(error) : 'Application not found.'} onRetry={() => void refetch()} /></Card>

  const writable = canWrite(user)
  return (
    <>
      <Link to="/applications" className="mb-3 inline-flex items-center gap-1 text-xs text-muted hover:text-fg">
        <ArrowLeft className="h-3 w-3" /> Applications
      </Link>
      <PageHeader
        title={app.name}
        subtitle={app.description ?? undefined}
        actions={
          <>
            <QuickLinks app={app} />
            {writable && (
              <Button onClick={() => setEditing(true)}>
                <Pencil className="h-3.5 w-3.5" /> Edit
              </Button>
            )}
            {writable && (
              <Button
                variant="danger"
                onClick={() => {
                  if (confirm(`Delete “${app.name}”? Its API keys will be revoked.`)) archive.mutate()
                }}
              >
                <Trash2 className="h-3.5 w-3.5" /> Delete
              </Button>
            )}
          </>
        }
      />
      <div className="mb-4 flex flex-wrap items-center gap-2 text-xs">
        <Badge tone={envTone(app.environment)}>{app.environment}</Badge>
        {app.technology && <Badge>{app.technology}</Badge>}
        <HealthBadge health={app.health} />
        <span className="text-muted">Last telemetry: {timeAgo(app.lastTelemetryAt)}</span>
        {app.url && <span className="break-all text-muted">· {app.url}</span>}
      </div>
      <Tabs tabs={APP_TABS} value={tab} onChange={setTab} className="mb-3" />
      {tab === 'overview' ? <OverviewPanel app={app} onTab={setTab} /> : (
        <div className="space-y-3">
          <KeysPanel appId={app.id} writable={writable} />
          <IntegrationPanel appName={app.name} />
        </div>
      )}
      {editing && (
        <ApplicationFormModal
          app={app}
          onClose={() => {
            setEditing(false)
            void qc.invalidateQueries({ queryKey: ['applications', id] })
          }}
        />
      )}
    </>
  )
}
