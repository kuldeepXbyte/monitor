import { useIsFetching, useQueryClient, type Query } from '@tanstack/react-query'
import clsx from 'clsx'
import { useEffect } from 'react'
import { create } from 'zustand'
import { persist } from 'zustand/middleware'

/**
 * Real-time refresh in one place: a query opts in with `meta: LIVE` (or `LIVE_HEAVY` for expensive ones), and the header
 * control refetches the ones on screen at the chosen pace. Nothing refreshes while the browser tab is hidden.
 */
export const LIVE = { live: 'fast' } as const
export const LIVE_HEAVY = { live: 'heavy' } as const

const CHOICES = [0, 5, 10, 30]
/** Queries that scan raw telemetry never refresh faster than this. */
const HEAVY_MIN_SECONDS = 15

const useLiveStore = create<{ seconds: number; setSeconds: (s: number) => void }>()(
  persist((set) => ({ seconds: 10, setSeconds: (seconds) => set({ seconds }) }), { name: 'dsecure-live' }),
)

export function LiveControl() {
  const { seconds, setSeconds } = useLiveStore()
  const client = useQueryClient()
  const fetching = useIsFetching({ predicate: (q) => !!q.meta?.live }) > 0

  useEffect(() => {
    if (!seconds) return
    const refresh = (kind: 'fast' | 'heavy') => {
      if (document.visibilityState !== 'visible') return
      // cancelRefetch: false lets a slow request finish instead of restarting it on every tick.
      void client.refetchQueries({ type: 'active', predicate: (q: Query) => q.meta?.live === kind }, { cancelRefetch: false })
    }
    const fast = setInterval(() => refresh('fast'), seconds * 1000)
    const heavy = setInterval(() => refresh('heavy'), Math.max(seconds, HEAVY_MIN_SECONDS) * 1000)
    // Coming back to the tab shows current data at once.
    const onVisible = () => {
      refresh('fast')
      refresh('heavy')
    }
    document.addEventListener('visibilitychange', onVisible)
    return () => {
      clearInterval(fast)
      clearInterval(heavy)
      document.removeEventListener('visibilitychange', onVisible)
    }
  }, [seconds, client])

  return (
    <label className="flex items-center gap-1.5 rounded-md border border-line pl-2 text-xs text-muted" title="How often the data on screen refreshes">
      <span className={clsx('h-2 w-2 shrink-0 rounded-full', seconds ? 'bg-emerald-500' : 'bg-muted', fetching && 'animate-pulse')} aria-hidden />
      <span className="hidden sm:inline">Live</span>
      <select aria-label="Live refresh" value={seconds} onChange={(e) => setSeconds(Number(e.target.value))} className="h-7 rounded-md bg-panel pr-1 text-xs text-fg">
        {CHOICES.map((s) => (
          <option key={s} value={s}>
            {s ? `${s}s` : 'Off'}
          </option>
        ))}
      </select>
    </label>
  )
}
