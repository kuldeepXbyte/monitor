import { useRef, useState } from 'react'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { Badge, Button, Card, EmptyState, ErrorState, Field, Modal, Skeleton, StatTile, selectClass } from '../components/ui'
import { api, errorMessage } from '../lib/api'
import { printElement, useGet, type Invoice, type Revenue } from '../lib/workspace'
import { toast } from '../store/ui'

const money = (n: number, currency: string) => `${currency} ${n.toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 })}`
const tone = (s: Invoice['status']) => (s === 'Paid' ? 'green' : s === 'Unpaid' ? 'amber' : 'neutral')

function InvoiceList({ invoices, onStatus }: { invoices: Invoice[]; onStatus?: (id: string, status: Invoice['status']) => void }) {
  const [viewing, setViewing] = useState<Invoice | null>(null)
  const doc = useRef<HTMLDivElement>(null)
  if (!invoices.length) return <Card><EmptyState title="No invoices" /></Card>
  return (
    <Card>
      {invoices.map((i) => (
        <div key={i.id} className="flex flex-wrap items-center gap-2 border-b border-line px-4 py-2.5 text-[13px] last:border-0">
          <button className="font-medium text-accent" onClick={() => setViewing(i)}>{i.number}</button>
          <span className="min-w-0 flex-1 truncate text-muted">{onStatus && `${i.organization} · `}{i.description}</span>
          <span>{money(i.total, i.currency)}</span>
          <Badge tone={tone(i.status)}>{i.status}</Badge>
          {onStatus && (
            <select aria-label={`Status of ${i.number}`} className={selectClass} value={i.status} onChange={(e) => onStatus(i.id, e.target.value as Invoice['status'])}>
              <option>Unpaid</option><option>Paid</option><option>Void</option>
            </select>
          )}
        </div>
      ))}
      {viewing && (
        <Modal title={viewing.number} onClose={() => setViewing(null)} wide>
          <div ref={doc} className="text-[13px]">
            <h1 className="text-base font-semibold">Invoice {viewing.number}</h1>
            <p>Billed to: {viewing.organization}</p>
            <p>Issued {new Date(viewing.issuedAt).toLocaleDateString()} · due {new Date(viewing.dueAt).toLocaleDateString()} · {viewing.status}{viewing.paidAt && ` on ${new Date(viewing.paidAt).toLocaleDateString()}`}</p>
            <table data-responsive className="mt-3 w-full">
              <tbody>
                <tr><td>{viewing.description}</td><td className="text-right">{money(viewing.amount, viewing.currency)}</td></tr>
                <tr><td>Tax ({viewing.taxPercent}%)</td><td className="text-right">{money(viewing.total - viewing.amount, viewing.currency)}</td></tr>
                <tr><th className="text-left">Total</th><th className="text-right">{money(viewing.total, viewing.currency)}</th></tr>
              </tbody>
            </table>
          </div>
          <div className="mt-3 flex justify-end">
            <Button onClick={() => { if (doc.current && !printElement(doc.current, viewing.number)) toast.error('Allow pop-ups to print.') }}>Print / save as PDF</Button>
          </div>
        </Modal>
      )}
    </Card>
  )
}

export function MyInvoices() {
  const q = useGet<Invoice[]>(['invoices'], '/billing/invoices')
  if (q.isLoading) return <Skeleton className="h-24" />
  if (q.error) return <ErrorState message={errorMessage(q.error)} />
  return <InvoiceList invoices={q.data ?? []} />
}

/** Platform operator: revenue from invoices, raising and settling them. */
export function RevenueTab() {
  const q = useGet<Revenue>(['admin-revenue'], '/admin/invoices')
  const orgs = useGet<{ items: { id: string; name: string }[] }>(['admin-orgs-pick'], '/admin/organizations', { pageSize: 100 })
  const qc = useQueryClient()
  const [f, setF] = useState({ organizationId: '', description: '', amount: '', taxPercent: '0', currency: 'USD' })
  const refresh = () => void qc.invalidateQueries({ queryKey: ['admin-revenue'] })
  const raise = useMutation({
    mutationFn: async () => api.post(`/admin/organizations/${f.organizationId}/invoices`, { description: f.description, amount: Number(f.amount), taxPercent: Number(f.taxPercent), currency: f.currency }),
    onSuccess: () => { toast.success('Invoice raised and emailed'); setF((s) => ({ ...s, description: '', amount: '' })); refresh() },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const status = useMutation({
    mutationFn: async (v: { id: string; status: string }) => api.put(`/admin/invoices/${v.id}/status`, { status: v.status }),
    onSuccess: refresh,
    onError: (e) => toast.error(errorMessage(e)),
  })
  if (q.isLoading) return <Skeleton className="h-48" />
  if (q.error || !q.data) return <ErrorState message={errorMessage(q.error)} />
  const r = q.data
  const field = (label: string, key: keyof typeof f, props: Record<string, unknown> = {}) => (
    <Field label={label} required value={f[key]} onChange={(e) => setF((s) => ({ ...s, [key]: e.target.value }))} {...props} />
  )
  return (
    <div className="space-y-4">
      <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
        <StatTile label="Paying organizations" value={r.paidOrganizations} />
        <StatTile label="On trial" value={r.trialOrganizations} />
        {r.currencies.map((c) => (
          <StatTile key={c.currency} label={`Paid in 30 days (${c.currency})`} value={money(c.paid30d, c.currency)}
            hint={`Outstanding ${money(c.outstanding, c.currency)}, ${c.overdueCount} overdue · all time ${money(c.paidTotal, c.currency)}`} />
        ))}
      </div>
      <Card className="p-4">
        <h2 className="mb-2 text-sm font-semibold">Raise an invoice</h2>
        <form className="grid items-end gap-2 sm:grid-cols-3 lg:grid-cols-6" onSubmit={(e) => { e.preventDefault(); raise.mutate() }}>
          <select aria-label="Organization" required className={selectClass} value={f.organizationId} onChange={(e) => setF((s) => ({ ...s, organizationId: e.target.value }))}>
            <option value="">Organization…</option>
            {orgs.data?.items.map((o) => <option key={o.id} value={o.id}>{o.name}</option>)}
          </select>
          {field('Description', 'description', { maxLength: 300 })}
          {field('Amount before tax', 'amount', { type: 'number', min: 0.01, step: 0.01 })}
          {field('Tax %', 'taxPercent', { type: 'number', min: 0, max: 100, step: 0.01 })}
          {field('Currency', 'currency', { minLength: 3, maxLength: 3 })}
          <Button type="submit" variant="primary" loading={raise.isPending}>Raise</Button>
        </form>
        <p className="mt-2 text-xs text-muted">Payment is collected outside dSecure. Mark the invoice Paid when you receive it.</p>
      </Card>
      <InvoiceList invoices={r.invoices} onStatus={(id, s) => status.mutate({ id, status: s })} />
    </div>
  )
}
