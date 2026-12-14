/** Small formatting and classification helpers shared by the infrastructure pages. */

export type Tone = 'ok' | 'warn' | 'bad'

/** Colour band for a utilisation percentage: amber from 75, red from 90. */
export function barTone(percent: number): Tone {
  return percent >= 90 ? 'bad' : percent >= 75 ? 'warn' : 'ok'
}

export function formatBytes(bytes: number): string {
  if (!Number.isFinite(bytes) || bytes < 0) return '—'
  if (bytes < 1024) return `${Math.round(bytes)} B`
  const units = ['KB', 'MB', 'GB', 'TB', 'PB']
  let v = bytes
  let i = -1
  do { v /= 1024; i++ } while (v >= 1024 && i < units.length - 1)
  return `${v.toFixed(v < 10 ? 1 : 0)} ${units[i]}`
}

export const formatRate = (bytesPerSec: number) => `${formatBytes(bytesPerSec)}/s`

/** 93784 → "1d 2h", 3700 → "1h 1m", 45 → "45s". */
export function formatUptime(seconds: number): string {
  if (!Number.isFinite(seconds) || seconds < 0) return '—'
  const d = Math.floor(seconds / 86_400)
  const h = Math.floor((seconds % 86_400) / 3600)
  const m = Math.floor((seconds % 3600) / 60)
  if (d > 0) return `${d}d ${h}h`
  if (h > 0) return `${h}h ${m}m`
  if (m > 0) return `${m}m`
  return `${Math.floor(seconds)}s`
}

export const pct = (v: number | null | undefined) => (v == null ? '—' : `${v.toFixed(v < 10 ? 1 : 0)}%`)
