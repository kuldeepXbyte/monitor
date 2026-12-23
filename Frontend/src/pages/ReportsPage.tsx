import { useRef, useState } from 'react'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { Download, Printer, Trash2 } from 'lucide-react'
import { Button, Card, ErrorState, Field, PageHeader, Skeleton, selectClass } from '../components/ui'
import { api, errorMessage } from '../lib/api'
import { downloadCsv, printElement, useGet, type Report, type ReportType, type Schedule } from '../lib/workspace'
import { canAdminister, useAuth } from '../store/auth'
import { toast } from '../store/ui'

const TYPES: ReportType[] = ['Performance', 'Infrastructure', 'Security', 'Incidents', 'Usage']

export default function ReportsPage() {
  const [type, setType] = useState<ReportType>('Performance')
  const [days, setDays] = useState(7)
  const q = useGet<Report>(['report', type, days], `/reports/${type}`, { days })
  const doc = useRef<HTMLDivElement>(null)
  const r = q.data

  return (
    <div>
      <PageHeader title="Reports" subtitle="View a report, download it, save it as PDF from the print window, or have it emailed on a schedule." />
      <div className="mb-3 flex flex-wrap gap-2">
        <select aria-label="Report" className={selectClass} value={type} onChange={(e) => setType(e.target.value as ReportType)}>{TYPES.map((t) => <option key={t}>{t}</option>)}</select>
        <select aria-label="Period" className={selectClass} value={days} onChange={(e) => setDays(Number(e.target.value))}>
          <option value={1}>Last 24 hours</option><option value={7}>Last 7 days</option><option value={31}>Last 31 days</option>
        </select>
        <Button disabled={!r} onClick={() => r && downloadCsv(`${type.toLowerCase()}-report.csv`, r.sections.flatMap((s) => [[s.title], s.columns, ...s.rows, []]))}><Download className="h-3.5 w-3.5" />CSV</Button>
        <Button disabled={!r} onClick={() => { if (doc.current && !printElement(doc.current, `${type} report`)) toast.error('Allow pop-ups to print.') }}><Printer className="h-3.5 w-3.5" />Print / PDF</Button>
      </div>
      {q.isLoading ? <Skeleton className="h-64" /> : q.error || !r ? <ErrorState message={errorMessage(q.error)} onRetry={() => void q.refetch()} /> : (
        <Card className="p-4">
          <div ref={doc}>
            <h1 className="text-base font-semibold">{r.title}</h1>
            <p className="text-xs text-muted">{new Date(r.from).toLocaleString()} to {new Date(r.to).toLocaleString()} (times in tables are UTC)</p>
            {r.sections.map((s) => (
              <section key={s.title} className="mt-4">
                <h2 className="mb-1 text-[13px] font-semibold">{s.title}</h2>
                {!s.rows.length ? <p className="text-xs text-muted">Nothing to report.</p> : (
                  <div className="overflow-x-auto">
                    <table data-responsive className="w-full text-xs">
                      <thead className="border-b border-line text-left text-muted"><tr>{s.columns.map((c) => <th key={c} className="px-2 py-1.5">{c}</th>)}</tr></thead>
                      <tbody>{s.rows.map((row, i) => <tr key={i} className="border-b border-line last:border-0">{row.map((c, j) => <td key={j} className="px-2 py-1.5 align-top">{c}</td>)}</tr>)}</tbody>
                    </table>
                  </div>
                )}
              </section>
            ))}
          </div>
        </Card>
      )}
      <Schedules />
    </div>
  )
}

function Schedules() {
  const user = useAuth((s) => s.user)
  const admin = canAdminister(user)
  const q = useGet<Schedule[]>(['schedules'], '/reports/schedules')
  const qc = useQueryClient()
  const [type, setType] = useState<ReportType>('Performance')
  const [frequency, setFrequency] = useState('Weekly')
  const [recipients, setRecipients] = useState(user?.email ?? '')
  const refresh = () => void qc.invalidateQueries({ queryKey: ['schedules'] })
  const add = useMutation({ mutationFn: async () => api.post('/reports/schedules', { type, frequency, recipients }), onSuccess: refresh, onError: (e) => toast.error(errorMessage(e)) })
  const remove = useMutation({ mutationFn: async (id: string) => api.delete(`/reports/schedules/${id}`), onSuccess: refresh, onError: (e) => toast.error(errorMessage(e)) })

  return (
    <Card className="mt-4 p-4">
      <h2 className="text-sm font-semibold">Scheduled emails</h2>
      <p className="mt-1 text-xs text-muted">Sent at 06:00 UTC (daily, Mondays, or the 1st of the month) to members of your organization.</p>
      {q.data?.map((s) => (
        <div key={s.id} className="mt-2 flex flex-wrap items-center gap-2 border-t border-line pt-2 text-xs">
          <span className="font-medium">{s.frequency} {s.type.toLowerCase()} report</span>
          <span className="text-muted">to {s.recipients.replaceAll(',', ', ')} · next {new Date(s.nextRunAt).toLocaleString()}</span>
          {admin && <button className="ml-auto text-muted hover:text-red-500" aria-label="Remove schedule" onClick={() => remove.mutate(s.id)}><Trash2 className="h-3.5 w-3.5" /></button>}
        </div>
      ))}
      {admin && (
        <form className="mt-3 flex flex-wrap items-end gap-2" onSubmit={(e) => { e.preventDefault(); add.mutate() }}>
          <select aria-label="Report to email" className={selectClass} value={type} onChange={(e) => setType(e.target.value as ReportType)}>{TYPES.map((t) => <option key={t}>{t}</option>)}</select>
          <select aria-label="Frequency" className={selectClass} value={frequency} onChange={(e) => setFrequency(e.target.value)}><option>Daily</option><option>Weekly</option><option>Monthly</option></select>
          <Field label="Recipients (comma separated)" className="min-w-52 flex-1" required value={recipients} onChange={(e) => setRecipients(e.target.value)} />
          <Button type="submit" loading={add.isPending}>Schedule</Button>
        </form>
      )}
    </Card>
  )
}
