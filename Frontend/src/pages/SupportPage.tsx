import { useState } from 'react'
import { useSearchParams } from 'react-router-dom'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { Badge, Button, Card, EmptyState, ErrorState, Field, Modal, PageHeader, Skeleton, selectClass, timeAgo } from '../components/ui'
import { api, errorMessage } from '../lib/api'
import { useGet, type Ticket, type TicketDetail } from '../lib/workspace'

const tone = (s: Ticket['status']) => (s === 'Open' ? 'amber' : s === 'Answered' ? 'green' : 'neutral')
const textarea = 'w-full rounded-lg border border-line bg-panel px-3 py-2 text-[13px] text-fg'

/** Support requests: the organization's own, or (staff) everyone's. */
export function Tickets({ staff = false }: { staff?: boolean }) {
  const base = staff ? '/admin/tickets' : '/support/tickets'
  const q = useGet<Ticket[]>([base], base)
  const [open, setOpen] = useState<string | null>(null)
  if (q.isLoading) return <Skeleton className="h-40" />
  if (q.error) return <ErrorState message={errorMessage(q.error)} onRetry={() => void q.refetch()} />
  return (
    <>
      <Card>
        {!q.data?.length ? <EmptyState title="No support requests" hint={staff ? 'Customer requests appear here.' : 'Ask a question or report a problem with “New request”.'} /> : (
          <ul>
            {q.data.map((t) => (
              <li key={t.id} className="border-b border-line last:border-0">
                <button className="flex w-full flex-wrap items-center gap-2 px-4 py-3 text-left" onClick={() => setOpen(t.id)}>
                  <Badge tone={tone(t.status)}>{t.status}</Badge>
                  <span className="min-w-0 flex-1 truncate text-[13px] font-medium">{t.subject}</span>
                  <span className="text-xs text-muted">{staff && `${t.organization} · `}{t.category} · {timeAgo(t.updatedAt)}</span>
                </button>
              </li>
            ))}
          </ul>
        )}
      </Card>
      {open && <Conversation base={base} id={open} onClose={() => setOpen(null)} />}
    </>
  )
}

function Conversation({ base, id, onClose }: { base: string; id: string; onClose: () => void }) {
  const q = useGet<TicketDetail>([base, id], `${base}/${id}`)
  const qc = useQueryClient()
  const [body, setBody] = useState('')
  const reply = useMutation({
    mutationFn: async (close: boolean) => api.post(`${base}/${id}/reply`, { body, close }),
    onSuccess: () => { setBody(''); void qc.invalidateQueries({ queryKey: [base] }) },
  })
  return (
    <Modal title={q.data?.ticket.subject ?? 'Request'} onClose={onClose} wide>
      {q.isLoading ? <Skeleton className="h-32" /> : q.error ? <ErrorState message={errorMessage(q.error)} /> : (
        <div className="space-y-3">
          {q.data!.messages.map((m, i) => (
            <div key={i} className={`rounded-lg border border-line p-3 ${m.fromStaff ? 'bg-panel2' : ''}`}>
              <div className="mb-1 text-xs text-muted">{m.author} · {new Date(m.createdAt).toLocaleString()}</div>
              <p className="whitespace-pre-wrap break-words text-[13px]">{m.body}</p>
            </div>
          ))}
          <textarea aria-label="Reply" rows={3} maxLength={4000} className={textarea} value={body} onChange={(e) => setBody(e.target.value)} placeholder="Write a reply…" />
          {reply.error && <p role="alert" className="text-xs text-red-500">{errorMessage(reply.error)}</p>}
          <div className="flex justify-end gap-2">
            <Button disabled={!body.trim()} onClick={() => reply.mutate(true)}>Reply and close</Button>
            <Button variant="primary" disabled={!body.trim()} loading={reply.isPending} onClick={() => reply.mutate(false)}>Reply</Button>
          </div>
        </div>
      )}
    </Modal>
  )
}

export default function SupportPage() {
  const [params] = useSearchParams()
  const preset = params.get('new')
  const [creating, setCreating] = useState(preset !== null)
  return (
    <div>
      <PageHeader title="Support" subtitle="Questions, problems and billing requests. Replies also arrive by email."
        actions={<Button variant="primary" onClick={() => setCreating(true)}>New request</Button>} />
      <Tickets />
      {creating && <NewTicket category={preset === 'billing' ? 'Billing' : 'Question'} onClose={() => setCreating(false)} />}
    </div>
  )
}

function NewTicket({ category: initial, onClose }: { category: string; onClose: () => void }) {
  const qc = useQueryClient()
  const [subject, setSubject] = useState('')
  const [category, setCategory] = useState(initial)
  const [body, setBody] = useState('')
  const create = useMutation({
    mutationFn: async () => api.post('/support/tickets', { subject, category, body }),
    onSuccess: () => { void qc.invalidateQueries({ queryKey: ['/support/tickets'] }); onClose() },
  })
  return (
    <Modal title="New support request" onClose={onClose}>
      <form className="space-y-3" onSubmit={(e) => { e.preventDefault(); create.mutate() }}>
        <Field label="Subject" required maxLength={150} value={subject} onChange={(e) => setSubject(e.target.value)} />
        <select aria-label="Category" className={`${selectClass} w-full`} value={category} onChange={(e) => setCategory(e.target.value)}>
          <option>Question</option><option>Problem</option><option value="Billing">Billing (upgrade, downgrade, cancel, invoice)</option>
        </select>
        <textarea aria-label="Message" required rows={5} maxLength={4000} className={textarea} value={body} onChange={(e) => setBody(e.target.value)} placeholder="Tell us what you need. Do not include passwords or API keys." />
        {create.error && <p role="alert" className="text-xs text-red-500">{errorMessage(create.error)}</p>}
        <div className="flex justify-end gap-2"><Button type="button" onClick={onClose}>Cancel</Button><Button type="submit" variant="primary" loading={create.isPending}>Send</Button></div>
      </form>
    </Modal>
  )
}
