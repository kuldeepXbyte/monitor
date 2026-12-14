import { zodResolver } from '@hookform/resolvers/zod'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { AlertTriangle, ArrowLeft, KeyRound, Pencil, Plus, ScrollText, Trash2 } from 'lucide-react'
import { useState } from 'react'
import { useForm } from 'react-hook-form'
import { Link, useNavigate, useParams } from 'react-router-dom'
import { z } from 'zod'
import { Badge, Button, Card, CopyButton, EmptyState, ErrorState, Field, Modal, PageHeader, Skeleton, selectClass, timeAgo } from '../components/ui'
import { api, errorMessage } from '../lib/api'
import { ENVIRONMENTS, type ApiKey, type Application, type CreatedApiKey } from '../lib/types'
import { canWrite, useAuth } from '../store/auth'
import { toast } from '../store/ui'

export const useApplications = () =>
  useQuery({ queryKey: ['applications'], queryFn: async () => (await api.get<Application[]>('/applications')).data })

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

export function ApplicationsPage() {
  const { data, isLoading, error, refetch } = useApplications()
  const user = useAuth((s) => s.user)
  const [creating, setCreating] = useState(false)

  const newButton = canWrite(user) ? (
    <Button variant="primary" onClick={() => setCreating(true)}>
      <Plus className="h-3.5 w-3.5" /> Register application
    </Button>
  ) : null

  return (
    <>
      <PageHeader title="Applications" subtitle="Services that send telemetry to NexGuard" actions={newButton} />
      <Card>
        {isLoading ? (
          <div className="space-y-2 p-4">
            {[0, 1, 2].map((i) => (
              <Skeleton key={i} className="h-9 w-full" />
            ))}
          </div>
        ) : error ? (
          <ErrorState message={errorMessage(error)} onRetry={() => void refetch()} />
        ) : !data?.length ? (
          <EmptyState title="No applications yet" hint="Register your first application, generate an API key and start sending logs." action={newButton} />
        ) : (
          <table className="w-full text-left">
            <thead className="border-b border-line text-[11px] uppercase tracking-wide text-muted">
              <tr>
                <th className="px-4 py-2 font-medium">Name</th>
                <th className="px-4 py-2 font-medium">Environment</th>
                <th className="px-4 py-2 font-medium">Technology</th>
                <th className="px-4 py-2 font-medium">Status</th>
                <th className="px-4 py-2 font-medium">Last telemetry</th>
                <th className="px-4 py-2 font-medium">Keys</th>
              </tr>
            </thead>
            <tbody>
              {data.map((a) => (
                <tr key={a.id} className="border-b border-line last:border-0 hover:bg-panel2">
                  <td className="px-4 py-2">
                    <Link to={`/applications/${a.id}`} className="font-medium text-accent hover:underline">
                      {a.name}
                    </Link>
                  </td>
                  <td className="px-4 py-2">
                    <Badge tone={envTone(a.environment)}>{a.environment}</Badge>
                  </td>
                  <td className="px-4 py-2 text-muted">{a.technology ?? '—'}</td>
                  <td className="px-4 py-2">
                    <HealthBadge health={a.health} />
                  </td>
                  <td className="px-4 py-2 text-muted">{timeAgo(a.lastTelemetryAt)}</td>
                  <td className="px-4 py-2 text-muted">{a.activeKeyCount}</td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </Card>
      {creating && <ApplicationFormModal onClose={() => setCreating(false)} />}
    </>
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
        <div className="mt-4 flex justify-end gap-2">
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
      <div className="flex items-center justify-between border-b border-line px-4 py-3">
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
      {isLoading ? (
        <div className="p-4">
          <Skeleton className="h-9 w-full" />
        </div>
      ) : error ? (
        <ErrorState message={errorMessage(error)} onRetry={() => void refetch()} />
      ) : !data?.length ? (
        <EmptyState title="No API keys" hint="Generate a key, then use it in your service as the X-API-Key header." />
      ) : (
        <table className="w-full text-left">
          <thead className="border-b border-line text-[11px] uppercase tracking-wide text-muted">
            <tr>
              <th className="px-4 py-2 font-medium">Name</th>
              <th className="px-4 py-2 font-medium">Key</th>
              <th className="px-4 py-2 font-medium">Created</th>
              <th className="px-4 py-2 font-medium">Last used</th>
              <th className="px-4 py-2 font-medium">Status</th>
              <th className="w-10" />
            </tr>
          </thead>
          <tbody>
            {data.map((k) => (
              <tr key={k.id} className="border-b border-line last:border-0">
                <td className="px-4 py-2 font-medium">{k.name}</td>
                <td className="px-4 py-2 font-mono text-xs text-muted">{k.prefix}…</td>
                <td className="px-4 py-2 text-muted">{timeAgo(k.createdAt)}</td>
                <td className="px-4 py-2 text-muted">{timeAgo(k.lastUsedAt)}</td>
                <td className="px-4 py-2">{k.revokedAt ? <Badge tone="red">Revoked</Badge> : <Badge tone="green">Active</Badge>}</td>
                <td className="px-2 py-2">
                  {writable && !k.revokedAt && (
                    <Button
                      variant="ghost"
                      aria-label={`Revoke key ${k.name}`}
                      onClick={() => {
                        if (confirm(`Revoke “${k.name}”? Anything using this key will stop sending data immediately.`)) revoke.mutate(k.id)
                      }}
                    >
                      <Trash2 className="h-3.5 w-3.5" />
                    </Button>
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
      {generating && <NewKeyModal appId={appId} onClose={() => setGenerating(false)} />}
    </Card>
  )
}

function IntegrationPanel() {
  const origin = typeof window !== 'undefined' ? window.location.origin : 'https://monitor.example.com'
  const curl = `curl -X POST ${origin}/api/ingest/logs \\
  -H "Content-Type: application/json" \\
  -H "X-API-Key: <YOUR_API_KEY>" \\
  -d '{"logs":[{"level":"error","message":"Payment failed","service":"orders","host":"web-1"}]}'`
  const csharp = `using var http = new HttpClient { BaseAddress = new Uri("${origin}") };
http.DefaultRequestHeaders.Add("X-API-Key", Environment.GetEnvironmentVariable("NEXGUARD_API_KEY"));

await http.PostAsJsonAsync("/api/ingest/logs", new {
    logs = new[] { new { level = "info", message = "Hello from my service", service = "orders" } }
});`
  const otel = `# Standard OpenTelemetry environment variables - no NexGuard SDK needed
OTEL_EXPORTER_OTLP_ENDPOINT=${origin}
OTEL_EXPORTER_OTLP_PROTOCOL=http/protobuf
OTEL_EXPORTER_OTLP_HEADERS=X-API-Key=<YOUR_API_KEY>
OTEL_SERVICE_NAME=my-service`
  return (
    <Card className="space-y-4 p-4">
      <div>
        <h2 className="text-sm font-semibold">Send logs, traces and metrics from any service</h2>
        <p className="text-xs text-muted">
          POST JSON to the ingestion endpoint with your key in the <code className="font-mono">X-API-Key</code> header. Keep the key in an environment variable or secret store, never in source control.
        </p>
      </div>
      {[
        ['curl', curl],
        ['C#', csharp],
        ['OpenTelemetry (traces + metrics, any language: standard OTLP exporter settings)', otel],
      ].map(([title, code]) => (
        <div key={title}>
          <div className="mb-1 flex items-center justify-between">
            <span className="text-xs font-medium text-muted">{title}</span>
            <CopyButton text={code} />
          </div>
          <pre className="overflow-x-auto rounded-md border border-line bg-bg p-3 font-mono text-xs leading-relaxed">{code}</pre>
        </div>
      ))}
      <p className="text-xs text-muted">
        Use <code className="font-mono">http/protobuf</code> (gRPC and OTLP/JSON are not supported). When running NexGuard directly with <code className="font-mono">dotnet run</code>, point the endpoint at the API port instead of this page’s address.
      </p>
    </Card>
  )
}

export function ApplicationDetailPage() {
  const { id = '' } = useParams()
  const user = useAuth((s) => s.user)
  const [tab, setTab] = useState<'keys' | 'integration'>('keys')
  const [editing, setEditing] = useState(false)
  const qc = useQueryClient()
  const navigate = useNavigate()
  const { data: app, isLoading, error, refetch } = useQuery({
    queryKey: ['applications', id],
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
            <Link to={`/logs?app=${app.id}`}>
              <Button>
                <ScrollText className="h-3.5 w-3.5" /> View logs
              </Button>
            </Link>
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
        {app.url && <span className="text-muted">· {app.url}</span>}
      </div>
      <div className="mb-3 flex gap-1 border-b border-line" role="tablist">
        {(
          [
            ['keys', 'API keys'],
            ['integration', 'Integration'],
          ] as const
        ).map(([key, label]) => (
          <button
            key={key}
            role="tab"
            aria-selected={tab === key}
            onClick={() => setTab(key)}
            className={`-mb-px border-b-2 px-3 py-2 text-[13px] ${tab === key ? 'border-accent font-medium text-fg' : 'border-transparent text-muted hover:text-fg'}`}
          >
            {label}
          </button>
        ))}
      </div>
      {tab === 'keys' ? <KeysPanel appId={app.id} writable={writable} /> : <IntegrationPanel />}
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
