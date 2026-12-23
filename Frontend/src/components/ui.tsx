import clsx from 'clsx'
import { AlertTriangle, Check, Copy, Inbox, Loader2, X } from 'lucide-react'
import { useEffect, useState, type ButtonHTMLAttributes, type InputHTMLAttributes, type ReactNode } from 'react'
import { toast, useToasts } from '../store/ui'

type BtnProps = ButtonHTMLAttributes<HTMLButtonElement> & {
  variant?: 'primary' | 'secondary' | 'danger' | 'ghost'
  loading?: boolean
}
export function Button({ variant = 'secondary', loading, className, children, disabled, ...rest }: BtnProps) {
  return (
    <button
      {...rest}
      disabled={disabled || loading}
      className={clsx(
        'inline-flex h-8 items-center justify-center gap-1.5 rounded-md px-3 text-[13px] font-medium transition-colors disabled:cursor-not-allowed disabled:opacity-50',
        variant === 'primary' && 'bg-accent text-accent-fg hover:opacity-90',
        variant === 'secondary' && 'border border-line bg-panel text-fg hover:bg-panel2',
        variant === 'danger' && 'border border-red-500/40 bg-red-500/10 text-red-500 hover:bg-red-500/20',
        variant === 'ghost' && 'text-muted hover:bg-panel2 hover:text-fg',
        className,
      )}
    >
      {loading && <Loader2 className="h-3.5 w-3.5 animate-spin" aria-hidden />}
      {children}
    </button>
  )
}

interface FieldProps extends InputHTMLAttributes<HTMLInputElement> {
  label: string
  error?: string
}
export function Field({ label, error, className, id, ...rest }: FieldProps) {
  const inputId = id ?? `f-${label.replace(/\W+/g, '-').toLowerCase()}`
  return (
    <div className={className}>
      <label htmlFor={inputId} className="mb-1 block text-xs font-medium text-muted">
        {label}
      </label>
      <input
        id={inputId}
        aria-invalid={!!error}
        aria-describedby={error ? `${inputId}-err` : undefined}
        {...rest}
        className={clsx(
          'h-8 w-full rounded-md border bg-panel px-2.5 text-[13px] text-fg placeholder:text-muted/60',
          error ? 'border-red-500' : 'border-line',
        )}
      />
      {error && (
        <p id={`${inputId}-err`} role="alert" className="mt-1 text-xs text-red-500">
          {error}
        </p>
      )}
    </div>
  )
}

export const selectClass = 'h-8 rounded-md border border-line bg-panel px-2 text-[13px] text-fg'

export function Card({ children, className }: { children: ReactNode; className?: string }) {
  return <div className={clsx('rounded-lg border border-line bg-panel', className)}>{children}</div>
}

export function PageHeader({ title, subtitle, actions }: { title: string; subtitle?: string; actions?: ReactNode }) {
  return (
    <div className="mb-4 flex flex-col gap-2 sm:flex-row sm:items-start sm:justify-between sm:gap-4">
      <div className="min-w-0">
        <h1 className="break-words text-lg font-semibold">{title}</h1>
        {subtitle && <p className="mt-0.5 break-words text-xs text-muted">{subtitle}</p>}
      </div>
      {actions && <div className="flex flex-wrap items-center gap-2">{actions}</div>}
    </div>
  )
}

/** Tab strip that scrolls sideways on narrow screens instead of wrapping or widening the page. */
export function Tabs<K extends string>({ tabs, value, onChange, className }: { tabs: readonly { key: K; label: string }[]; value: K; onChange: (key: K) => void; className?: string }) {
  return (
    <div className={clsx('flex overflow-x-auto border-b border-line', className)} role="tablist">
      {tabs.map((t) => (
        <button
          key={t.key}
          role="tab"
          aria-selected={value === t.key}
          onClick={() => onChange(t.key)}
          className={clsx('shrink-0 whitespace-nowrap border-b-2 px-3 py-2.5 text-[13px] font-medium', value === t.key ? 'border-accent text-fg' : 'border-transparent text-muted hover:text-fg')}
        >
          {t.label}
        </button>
      ))}
    </div>
  )
}

export function StatTile({ label, value, tone, hint, onClick, active }: { label: string; value: ReactNode; tone?: string; hint?: string; onClick?: () => void; active?: boolean }) {
  const body = (
    <>
      <div className="text-[11px] uppercase tracking-wide text-muted">{label}</div>
      <div className={clsx('mt-1 truncate font-mono text-lg font-semibold tabular-nums', tone)}>{value}</div>
      {hint && <div className="truncate text-[11px] text-muted">{hint}</div>}
    </>
  )
  const box = clsx('min-w-0 rounded-lg border bg-panel p-3 text-left', active ? 'border-accent' : 'border-line')
  return onClick ? (
    <button type="button" aria-pressed={active} onClick={onClick} className={clsx(box, 'hover:bg-panel2')}>
      {body}
    </button>
  ) : (
    <div className={box}>{body}</div>
  )
}

export function Skeleton({ className }: { className?: string }) {
  return <div className={clsx('animate-pulse rounded bg-panel2', className)} aria-hidden />
}

export function EmptyState({ title, hint, action }: { title: string; hint?: string; action?: ReactNode }) {
  return (
    <div className="flex flex-col items-center justify-center gap-2 px-6 py-14 text-center">
      <Inbox className="h-8 w-8 text-muted" aria-hidden />
      <p className="font-medium">{title}</p>
      {hint && <p className="max-w-sm text-xs text-muted">{hint}</p>}
      {action}
    </div>
  )
}

export function ErrorState({ message, onRetry }: { message: string; onRetry?: () => void }) {
  return (
    <div role="alert" className="flex flex-col items-center justify-center gap-2 px-6 py-14 text-center">
      <AlertTriangle className="h-8 w-8 text-red-500" aria-hidden />
      <p className="font-medium">Couldn’t load this</p>
      <p className="max-w-sm text-xs text-muted">{message}</p>
      {onRetry && <Button onClick={onRetry}>Try again</Button>}
    </div>
  )
}

export function Badge({ children, tone = 'neutral' }: { children: ReactNode; tone?: 'neutral' | 'green' | 'amber' | 'red' | 'blue' | 'purple' }) {
  return (
    <span
      className={clsx(
        'inline-flex items-center rounded px-1.5 py-0.5 text-[11px] font-medium',
        tone === 'neutral' && 'bg-panel2 text-muted',
        tone === 'green' && 'bg-emerald-500/15 text-emerald-600 dark:text-emerald-400',
        tone === 'amber' && 'bg-amber-500/15 text-amber-600 dark:text-amber-400',
        tone === 'red' && 'bg-red-500/15 text-red-600 dark:text-red-400',
        tone === 'blue' && 'bg-sky-500/15 text-sky-600 dark:text-sky-400',
        tone === 'purple' && 'bg-fuchsia-500/15 text-fuchsia-600 dark:text-fuchsia-400',
      )}
    >
      {children}
    </span>
  )
}

export function Modal({ title, onClose, children, wide }: { title: string; onClose: () => void; children: ReactNode; wide?: boolean }) {
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === 'Escape' && onClose()
    document.addEventListener('keydown', onKey)
    return () => document.removeEventListener('keydown', onKey)
  }, [onClose])
  return (
    <div className="fixed inset-0 z-40 flex items-center justify-center bg-black/50 p-4" onMouseDown={onClose}>
      <div
        role="dialog"
        aria-modal="true"
        aria-label={title}
        onMouseDown={(e) => e.stopPropagation()}
        className={clsx('max-h-[92vh] w-full overflow-y-auto rounded-lg border border-line bg-panel p-3 shadow-xl sm:p-5', wide ? 'max-w-xl' : 'max-w-md')}
      >
        <div className="mb-4 flex items-center justify-between">
          <h2 className="text-sm font-semibold">{title}</h2>
          <button onClick={onClose} aria-label="Close" className="text-muted hover:text-fg">
            <X className="h-4 w-4" />
          </button>
        </div>
        {children}
      </div>
    </div>
  )
}

export function CopyButton({ text, label = 'Copy' }: { text: string; label?: string }) {
  const [done, setDone] = useState(false)
  return (
    <Button
      type="button"
      onClick={async () => {
        try {
          await navigator.clipboard.writeText(text)
          setDone(true)
          setTimeout(() => setDone(false), 1500)
        } catch {
          toast.error('Copy failed. Select the text and copy it manually.')
        }
      }}
    >
      {done ? <Check className="h-3.5 w-3.5" /> : <Copy className="h-3.5 w-3.5" />}
      {done ? 'Copied' : label}
    </Button>
  )
}

export function Toaster() {
  const { toasts, dismiss } = useToasts()
  return (
    <div className="fixed inset-x-3 bottom-3 z-50 flex flex-col gap-2 sm:left-auto sm:right-4 sm:bottom-4 sm:w-80" aria-live="polite">
      {toasts.map((t) => (
        <div
          key={t.id}
          role="status"
          className={clsx(
            'flex items-start justify-between gap-2 rounded-md border bg-panel px-3 py-2 text-[13px] shadow-lg',
            t.kind === 'success' && 'border-emerald-500/50',
            t.kind === 'error' && 'border-red-500/50',
            t.kind === 'info' && 'border-line',
          )}
        >
          <span>{t.message}</span>
          <button onClick={() => dismiss(t.id)} aria-label="Dismiss" className="text-muted hover:text-fg">
            <X className="h-3.5 w-3.5" />
          </button>
        </div>
      ))}
    </div>
  )
}

export function timeAgo(iso: string | null): string {
  if (!iso) return 'never'
  const s = Math.max(0, Math.floor((Date.now() - new Date(iso).getTime()) / 1000))
  if (s < 60) return `${s}s ago`
  if (s < 3600) return `${Math.floor(s / 60)}m ago`
  if (s < 86400) return `${Math.floor(s / 3600)}h ago`
  return `${Math.floor(s / 86400)}d ago`
}
