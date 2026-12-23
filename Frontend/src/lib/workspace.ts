import { useQuery } from '@tanstack/react-query'
import { api } from './api'

export type MonitorType = 'Http' | 'Tcp' | 'Ping' | 'Dns'
export interface Monitor {
  id: string; name: string; type: MonitorType; target: string; intervalSeconds: number; expectedStatus: number | null; keyword: string | null
  failureThreshold: number; enabled: boolean; status: 'Pending' | 'Up' | 'Down'; statusSince: string | null; lastCheckedAt: string | null
  lastLatencyMs: number | null; lastError: string | null; certExpiresAt: string | null; certIssuer: string | null
  dnsAnswer: string | null; dnsChangedAt: string | null; uptime24h: number | null; avgLatency24h: number | null
}
export interface MonitorPoint { time: string; up: boolean; latencyMs: number | null; error: string | null }

export type Severity = 'Info' | 'Low' | 'Medium' | 'High' | 'Critical'
export interface Finding {
  id: string; source: 'Dependency' | 'Host' | 'Endpoint'; sourceName: string; title: string; severity: Severity; detail: string
  remediation: string; status: 'Open' | 'Ignored' | 'Resolved'; firstSeenAt: string; lastSeenAt: string; resolvedAt: string | null
}
export interface Manifest { id: string; applicationId: string; fileName: string; packageCount: number; scannedAt: string | null; scanError: string | null; openFindings: number }
export interface VulnOverview { open: number; ignored: number; resolved30d: number; openBySeverity: { severity: Severity; count: number }[] }

export type WidgetType = 'metric' | 'logs' | 'requests' | 'errors' | 'latency' | 'hosts' | 'security' | 'monitors' | 'vulnerabilities' | 'incidents'
export interface Widget { type: WidgetType; title: string; metric: string | null; aggregation: string | null; applicationId: string | null; service: string | null; wide: boolean }
export interface Dashboard { id: string; name: string; shared: boolean; mine: boolean; widgets: Widget[] }

export type ReportType = 'Performance' | 'Infrastructure' | 'Security' | 'Incidents' | 'Usage'
export interface Report { type: ReportType; title: string; from: string; to: string; sections: { title: string; columns: string[]; rows: string[][] }[] }
export interface Schedule { id: string; type: ReportType; frequency: 'Daily' | 'Weekly' | 'Monthly'; recipients: string; nextRunAt: string; lastRunAt: string | null }

export interface Ticket { id: string; subject: string; category: 'Question' | 'Problem' | 'Billing'; status: 'Open' | 'Answered' | 'Closed'; createdBy: string; organization: string | null; updatedAt: string }
export interface TicketDetail { ticket: Ticket; messages: { author: string; fromStaff: boolean; body: string; createdAt: string }[] }

export interface Invoice {
  id: string; organizationId: string; organization: string | null; number: string; description: string; amount: number; taxPercent: number
  total: number; currency: string; status: 'Unpaid' | 'Paid' | 'Void'; issuedAt: string; dueAt: string; paidAt: string | null
}
export interface Revenue {
  currencies: { currency: string; paid30d: number; paidTotal: number; outstanding: number; overdueCount: number }[]
  paidOrganizations: number; trialOrganizations: number; invoices: Invoice[]
}

export const useGet = <T,>(key: unknown[], url: string, params?: Record<string, unknown>, meta?: Record<string, unknown>) =>
  useQuery({ queryKey: key, queryFn: async () => (await api.get<T>(url, { params })).data, meta })

/** A printable HTML copy of an element, so "print / save as PDF" outputs only the document and not the console around it. */
export function printElement(el: HTMLElement, title: string) {
  const w = window.open('', '_blank', 'width=900,height=700')
  if (!w) return false
  w.document.title = title
  const style = w.document.createElement('style')
  style.textContent = 'body{font-family:system-ui,sans-serif;color:#111;margin:24px}table{border-collapse:collapse;width:100%;margin:8px 0 20px;font-size:12px}th,td{border:1px solid #bbb;padding:4px 8px;text-align:left;vertical-align:top}h1{font-size:20px}h2{font-size:15px}.no-print{display:none}'
  w.document.head.appendChild(style)
  w.document.body.appendChild(w.document.importNode(el, true))
  w.focus()
  w.print()
  return true
}

export function downloadCsv(filename: string, rows: string[][]) {
  // A leading = + - @ would run as a formula when opened in a spreadsheet.
  const cell = (v: string) => `"${(/^[=+\-@]/.test(v) ? `'${v}` : v).replace(/"/g, '""')}"`
  const url = URL.createObjectURL(new Blob([rows.map((r) => r.map(cell).join(',')).join('\r\n')], { type: 'text/csv' }))
  const a = document.createElement('a')
  a.href = url
  a.download = filename
  a.click()
  URL.revokeObjectURL(url)
}
