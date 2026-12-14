import clsx from 'clsx'
import { useSearchParams } from 'react-router-dom'
import { Badge } from '../components/ui'
import { barTone } from '../lib/infra'
import type { HostStatus } from '../lib/infraTypes'

/** The optional application filter, kept in `?app=` so views are linkable. */
export function useInfraApp(): { app: string | undefined; search: string } {
  const [params] = useSearchParams()
  const app = params.get('app') || undefined
  return { app, search: app ? `?app=${app}` : '' }
}

const BAR = { ok: 'bg-emerald-500', warn: 'bg-amber-500', bad: 'bg-red-500' } as const

/** A thin horizontal bar with the value next to it. Red from 90 %, amber from 75 %. */
export function UsageBar({ percent, label, className }: { percent: number; label?: string; className?: string }) {
  const p = Math.max(0, Math.min(100, Number.isFinite(percent) ? percent : 0))
  return (
    <div className={clsx('flex items-center gap-2', className)}>
      <div
        className="h-1.5 min-w-12 flex-1 rounded bg-panel2"
        role="meter"
        aria-valuenow={Math.round(p)}
        aria-valuemin={0}
        aria-valuemax={100}
        aria-label={label ?? 'Usage'}
      >
        <div className={clsx('h-1.5 rounded', BAR[barTone(p)])} style={{ width: `${p}%` }} />
      </div>
      <span className="w-10 text-right font-mono text-[12px] tabular-nums">{p.toFixed(p < 10 ? 1 : 0)}%</span>
    </div>
  )
}

export function StatusBadge({ status }: { status: HostStatus | 'stale' }) {
  return <Badge tone={status === 'up' ? 'green' : 'red'}>{status}</Badge>
}

export const th = 'px-3 py-2 text-left text-[11px] font-medium uppercase tracking-wide text-muted'
export const td = 'px-3 py-2 align-middle text-[13px]'

export function Stat({ label, value, hint, tone }: { label: string; value: React.ReactNode; hint?: string; tone?: 'red' | 'amber' | 'green' }) {
  return (
    <div className="rounded-lg border border-line bg-panel p-3">
      <div className="text-[11px] uppercase tracking-wide text-muted">{label}</div>
      <div className={clsx('font-mono text-xl font-semibold tabular-nums', tone === 'red' && 'text-red-500', tone === 'amber' && 'text-amber-500', tone === 'green' && 'text-emerald-500')}>{value}</div>
      {hint && <div className="text-[11px] text-muted">{hint}</div>}
    </div>
  )
}

export const CHART_TOOLTIP = { background: 'var(--panel)', border: '1px solid var(--line)', fontSize: 12 } as const
