import type { AppEnvironment, OrgRole, Paged, PlanTier } from './types'

export interface AdminMe { isSuperAdmin: boolean; mfaEnabled: boolean; mfaRequired: boolean; allowed: boolean }

export interface AdminOrg {
  id: string; name: string; createdAt: string; members: number; applications: number; ownerEmail: string | null
  lastIngestAt: string | null; suspendedAt: string | null; suspendedReason: string | null; isPlatform: boolean
  plan: PlanTier; planEndsAt: string | null
}
export interface AdminOrgLimits { maxMembers: number | null; maxApplications: number | null; logRetentionMaxDays: number | null; logRetentionDays: number; serverMaxLogRetentionDays: number }
export interface AdminOrgMember { userId: string; email: string; displayName: string; role: OrgRole; joinedAt: string; disabled: boolean; mfaEnabled: boolean }
export interface AdminApp { id: string; name: string; environment: AppEnvironment; archived: boolean; createdAt: string; activeKeys: number; lastKeyUseAt: string | null }
export interface AdminUsage { logs: number; spans: number; metricPoints: number }
export interface AuditEntry { id: number; timestamp: string; actorEmail: string | null; action: string; targetType: string | null; targetId: string | null; detail: string | null; ip: string | null }
export interface AdminOrgDetail {
  organization: AdminOrg; limits: AdminOrgLimits; members: AdminOrgMember[]; applications: AdminApp[]; usage24h: AdminUsage; recentActivity: AuditEntry[]
}

export interface AdminUser {
  id: string; email: string; displayName: string; createdAt: string; emailVerifiedAt: string | null; disabledAt: string | null; disabledReason: string | null
  mfaEnabled: boolean; isSuperAdmin: boolean; organizations: number; lastActiveAt: string | null
}
export interface AdminMembership { organizationId: string; organizationName: string; role: OrgRole; organizationSuspended: boolean }
export interface AdminSession { familyId: string; organizationId: string; createdAt: string; expiresAt: string; ip: string | null; userAgent: string | null }
export interface AdminUserDetail { user: AdminUser; memberships: AdminMembership[]; sessions: AdminSession[] }

export interface DailyCount { day: string; count: number }
export interface HourlyIngest { hour: string; logs: number; spans: number; metricPoints: number }
export interface AdminOverview {
  customers: number; verifiedCustomers: number; disabledCustomers: number; newCustomers7d: number; newCustomers30d: number
  organizations: number; activeOrganizations7d: number; suspendedOrganizations: number; newOrganizations30d: number
  openIncidents: number; firingRules: number; ingestion24h: AdminUsage
  customerGrowth: DailyCount[]; organizationGrowth: DailyCount[]; ingestionByHour: HourlyIngest[]
}
export interface AdminUsageRow { organizationId: string; name: string; suspended: boolean; logs: number; spans: number; metricPoints: number; total: number }
export interface AdminUsageReport { hours: number; totals: AdminUsage; organizations: AdminUsageRow[]; storage: { name: string; bytes: number }[]; databaseBytes: number }

export interface ComponentHealth { name: string; status: 'ok' | 'degraded' | 'down'; detail: string | null }
export interface WorkerSnapshot { name: string; enabled: boolean; intervalSeconds: number; runs: number; failures: number; lastRunAt: string | null; lastSuccessAt: string | null; lastError: string | null }
export interface QueueInfo { name: string; pending: number; failed: number; oldestPendingSeconds: number | null }
export interface AdminSystem {
  components: ComponentHealth[]; workers: WorkerSnapshot[]; queues: QueueInfo[]; maintenanceMode: boolean; maintenanceMessage: string | null
  serverTime: string; uptimeSeconds: number; environment: string; runtime: string
}

export type AnnouncementSeverity = 'Info' | 'Warning' | 'Critical'
export interface Announcement { id: string; title: string; body: string; severity: AnnouncementSeverity; startsAt: string; endsAt: string | null; createdAt: string; createdBy: string | null; archived: boolean }
export interface PlatformAuditPage { items: AuditEntry[]; nextBefore: number | null }
export type AdminPaged<T> = Paged<T>
