import { useState } from 'react'
import { useSearchParams } from 'react-router-dom'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import ReactMarkdown from 'react-markdown'
import remarkGfm from 'remark-gfm'
import { Button, Card, ErrorState, PageHeader, Skeleton, selectClass } from '../components/ui'
import { api, errorMessage } from '../lib/api'
import { useGet } from '../lib/workspace'
import { canAdminister, useAuth } from '../store/auth'
import { toast } from '../store/ui'

const SUGGESTIONS = [
  'What needs my attention right now?', 'Summarize the errors in my logs and their likely causes.', 'Is there anything unusual compared with normal behaviour?',
  'Explain the security events and what I should do.', 'How can I make my slowest endpoints faster?',
]

export default function AssistantPage() {
  const admin = canAdminister(useAuth((s) => s.user))
  const status = useGet<{ configured: boolean; enabled: boolean }>(['ai'], '/ai')
  const qc = useQueryClient()
  const [params] = useSearchParams()
  const subject = { incidentId: params.get('incident'), securityEventId: params.get('event') ? Number(params.get('event')) : null, traceId: params.get('trace') }
  const about = subject.incidentId ? 'this incident' : subject.securityEventId ? 'this security event' : subject.traceId ? 'this trace' : null
  const [question, setQuestion] = useState(about ? `Explain ${about}: what happened, the likely cause and what to do.` : '')
  const [hours, setHours] = useState(24)
  const [history, setHistory] = useState<{ question: string; answer: string }[]>([])
  const toggle = useMutation({
    mutationFn: async (enabled: boolean) => api.put('/ai', { enabled }),
    onSuccess: () => void qc.invalidateQueries({ queryKey: ['ai'] }),
    onError: (e) => toast.error(errorMessage(e)),
  })
  const ask = useMutation({
    mutationFn: async (text: string) => ({ question: text, answer: (await api.post<{ answer: string }>('/ai/ask', { question: text, hours, ...subject })).data.answer }),
    onSuccess: (r) => { setHistory((h) => [r, ...h]); setQuestion('') },
  })

  if (status.isLoading) return <Skeleton className="h-48" />
  if (status.error || !status.data) return <ErrorState message={errorMessage(status.error)} onRetry={() => void status.refetch()} />
  const { configured, enabled } = status.data

  return (
    <div>
      <PageHeader title="Assistant" subtitle="Ask about your logs, performance, incidents and security events in plain language." />
      {!configured ? (
        <Card className="p-4 text-[13px] text-muted">The assistant is not set up on this server. The server operator has to add a Claude API key.</Card>
      ) : !enabled ? (
        <Card className="space-y-3 p-4 text-[13px]">
          <p>The assistant is off for your organization. When it is on, each question sends a summary of your organization's telemetry (log messages, error texts, service and host names, incidents, security findings) to Anthropic, the maker of the Claude AI model.</p>
          {admin ? <Button variant="primary" loading={toggle.isPending} onClick={() => toggle.mutate(true)}>Turn on for this organization</Button> : <p className="text-muted">An administrator can turn it on.</p>}
        </Card>
      ) : (
        <>
          <Card className="space-y-3 p-4">
            <form className="space-y-2" onSubmit={(e) => { e.preventDefault(); if (question.trim()) ask.mutate(question) }}>
              <textarea aria-label="Question" maxLength={2000} rows={3} value={question} onChange={(e) => setQuestion(e.target.value)} placeholder="Ask a question…"
                className="w-full rounded-lg border border-line bg-panel px-3 py-2 text-[13px] text-fg" />
              <div className="flex flex-wrap items-center gap-2">
                <select aria-label="Data from" className={selectClass} value={hours} onChange={(e) => setHours(Number(e.target.value))}>
                  <option value={1}>Last hour</option><option value={24}>Last 24 hours</option><option value={168}>Last 7 days</option>
                </select>
                <Button type="submit" variant="primary" loading={ask.isPending} disabled={!question.trim()}>Ask</Button>
                {admin && <button type="button" className="ml-auto text-xs text-muted hover:text-fg" onClick={() => toggle.mutate(false)}>Turn off</button>}
              </div>
            </form>
            <div className="flex flex-wrap gap-1.5">
              {SUGGESTIONS.map((s) => <button key={s} onClick={() => setQuestion(s)} className="rounded-full border border-line px-2.5 py-1 text-xs text-muted hover:text-fg">{s}</button>)}
            </div>
            {ask.error && <p role="alert" className="text-xs text-red-500">{errorMessage(ask.error)}</p>}
            {ask.isPending && <p className="text-xs text-muted">Reading your data and thinking. This can take up to a minute.</p>}
          </Card>
          {history.map((h, i) => (
            <Card key={history.length - i} className="mt-3 p-4">
              <p className="mb-2 text-[13px] font-semibold">{h.question}</p>
              <div className="guide text-[13px]"><ReactMarkdown remarkPlugins={[remarkGfm]} components={{ img: () => null, a: ({ children }) => <>{children}</> }}>{h.answer}</ReactMarkdown></div>
            </Card>
          ))}
          <p className="mt-3 text-xs text-muted">Answers can be wrong. Check important conclusions against the data.</p>
        </>
      )}
    </div>
  )
}
