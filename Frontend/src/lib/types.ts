export type OrgRole = 'Viewer' | 'Developer' | 'Administrator' | 'Owner'
export type AppEnvironment = 'Development' | 'Testing' | 'Staging' | 'Production'
export type LogSeverity = 'Trace' | 'Debug' | 'Information' | 'Warning' | 'Error' | 'Critical'

export const LOG_LEVELS: LogSeverity[] = ['Trace', 'Debug', 'Information', 'Warning', 'Error', 'Critical']
export const ROLES: OrgRole[] = ['Viewer', 'Developer', 'Administrator', 'Owner']
export const ENVIRONMENTS: AppEnvironment[] = ['Development', 'Testing', 'Staging', 'Production']

export interface User {
  id: string
  email: string
  displayName: string
  organizationId: string
  organizationName: string
  role: OrgRole
  mfaEnabled: boolean
}

export interface RegisterResponse {
  email: string
  verificationRequired: boolean
}

export interface AuthResponse {
  accessToken: string
  expiresAt: string
  user: User
}

export interface Application {
  id: string
  name: string
  description: string | null
  environment: AppEnvironment
  technology: string | null
  url: string | null
  createdAt: string
  lastTelemetryAt: string | null
  health: 'Healthy' | 'Stale' | 'NoData'
  activeKeyCount: number
}

export interface ApiKey {
  id: string
  name: string
  prefix: string
  createdAt: string
  lastUsedAt: string | null
  revokedAt: string | null
}

export interface CreatedApiKey {
  key: ApiKey
  /** Full key. Returned exactly once, at creation. */
  secret: string
}

export interface LogEntry {
  id: number
  applicationId: string
  timestamp: string
  level: LogSeverity
  message: string
  service: string | null
  host: string | null
  environment: string | null
  exception: string | null
  traceId: string | null
  spanId: string | null
  properties: Record<string, unknown> | null
}

export interface Paged<T> {
  items: T[]
  page: number
  pageSize: number
  total: number
}

export interface TraceSummary {
  traceId: string
  applicationId: string
  rootName: string
  service: string | null
  startTime: string
  durationMs: number
  spanCount: number
  hasError: boolean
}

export interface Span {
  spanId: string
  parentSpanId: string | null
  name: string
  service: string | null
  /** OTLP SpanKind: 1 internal, 2 server, 3 client, 4 producer, 5 consumer */
  kind: number
  startTime: string
  durationMs: number
  /** OTLP status: 0 unset, 1 ok, 2 error */
  statusCode: number
  statusMessage: string | null
  attributes: Record<string, string> | null
  events: { name: string; time: string; attributes: Record<string, string> }[] | null
}

export interface TraceDetail {
  traceId: string
  applicationId: string
  spans: Span[]
}

export interface MetricName {
  name: string
  type: 'Gauge' | 'Counter' | 'Histogram'
  unit: string | null
}

export interface SeriesPoint {
  time: string
  value: number
}

export interface MetricSeries {
  name: string
  aggregation: string
  bucketSeconds: number
  points: SeriesPoint[]
}

// ---------- Alerting ----------
export type AlertSignal = 'LogCount' | 'Metric' | 'TraceErrors' | 'TraceLatency'
export type AlertComparison = 'GreaterThan' | 'GreaterOrEqual' | 'LessThan'
export type AlertSeverity = 'Info' | 'Warning' | 'Critical'
export type Aggregation = 'Avg' | 'Sum' | 'Min' | 'Max' | 'Count'
export type ChannelType = 'Webhook' | 'Slack' | 'Teams'
export type IncidentStatus = 'Open' | 'Acknowledged' | 'Resolved'

export const ALERT_SIGNALS: { value: AlertSignal; label: string }[] = [
  { value: 'LogCount', label: 'Log count' },
  { value: 'Metric', label: 'Metric value' },
  { value: 'TraceErrors', label: 'Traces with errors' },
  { value: 'TraceLatency', label: 'Request latency (ms)' },
]
export const COMPARISONS: { value: AlertComparison; label: string; symbol: string }[] = [
  { value: 'GreaterThan', label: 'is above', symbol: '>' },
  { value: 'GreaterOrEqual', label: 'is at least', symbol: '>=' },
  { value: 'LessThan', label: 'is below', symbol: '<' },
]
export const ALERT_SEVERITIES: AlertSeverity[] = ['Info', 'Warning', 'Critical']
export const AGGREGATIONS: Aggregation[] = ['Avg', 'Sum', 'Min', 'Max', 'Count']

/** The shape accepted by POST/PUT /api/alert-rules. */
export interface AlertRuleInput {
  name: string
  applicationId: string | null
  signal: AlertSignal
  severity: AlertSeverity
  metricName: string | null
  aggregation: Aggregation
  minLogLevel: LogSeverity | null
  searchText: string | null
  comparison: AlertComparison
  threshold: number
  windowMinutes: number
  enabled: boolean
  channelIds: string[]
}

export interface AlertRule extends AlertRuleInput {
  id: string
  state: 'Ok' | 'Firing'
  stateSince: string | null
  lastEvaluatedAt: string | null
  lastValue: number | null
  lastError: string | null
  createdAt: string
}

export interface AlertEvent {
  id: number
  ruleId: string | null
  ruleName: string
  kind: 'Fired' | 'Resolved'
  severity: AlertSeverity
  value: number
  threshold: number
  message: string
  incidentId: string | null
  timestamp: string
  deliveryStatus: 'Pending' | 'Delivered' | 'Failed' | 'NoChannels'
  attempts: number
  deliveryError: string | null
}

export interface NotificationChannel {
  id: string
  name: string
  type: ChannelType
  /** Host only; the full URL is a secret and is never returned. */
  destination: string
  createdAt: string
}

export interface Incident {
  id: string
  ruleId: string | null
  title: string
  severity: AlertSeverity
  status: IncidentStatus
  startedAt: string
  acknowledgedAt: string | null
  resolvedAt: string | null
  autoResolved: boolean
}

// ---------- Accounts ----------
export interface MfaSetup {
  /** Shown once so it can be typed into an authenticator app. */
  secret: string
  otpAuthUri: string
}

export interface Session {
  id: string
  organizationName: string
  ip: string | null
  userAgent: string | null
  signedInAt: string
  lastActiveAt: string
  isCurrent: boolean
}

export interface OrganizationSummary {
  id: string
  name: string
  role: OrgRole
  isCurrent: boolean
}

export interface Organization {
  id: string
  name: string
  createdAt: string
  memberCount: number
}

export interface Member {
  userId: string
  email: string
  displayName: string
  role: OrgRole
  joinedAt: string
  mfaEnabled: boolean
}

export interface Invitation {
  id: string
  email: string
  role: OrgRole
  invitedBy: string
  createdAt: string
  expiresAt: string
  expired: boolean
}

export interface InvitationPreview {
  organizationName: string
  email: string
  role: OrgRole
  invitedBy: string
  accountExists: boolean
}

export interface AuditEntry {
  id: number
  timestamp: string
  actorEmail: string | null
  action: string
  targetType: string | null
  targetId: string | null
  detail: string | null
  ip: string | null
}

export interface AuditPage {
  items: AuditEntry[]
  nextBefore: number | null
}
