import clsx from 'clsx'
import { useMemo } from 'react'
import type { ServiceMapData, ServiceMapEdge, ServiceMapNode } from '../lib/types'
import { fmtMs } from './TracePages'

export const NODE_W = 176
export const NODE_H = 52
const COL_GAP = 120
const ROW_GAP = 22
const PAD = 16

export interface PlacedNode extends ServiceMapNode {
  x: number
  y: number
  rank: number
}

/**
 * Left-to-right layered layout: a node sits one column right of its deepest caller. Back edges (cycles, e.g. A calls B
 * calls A) are ignored when ranking so a cycle cannot loop forever; they are still drawn. Within a column, busiest first.
 */
export function layoutServiceMap(data: ServiceMapData): { nodes: PlacedNode[]; width: number; height: number } {
  const ids = new Set(data.nodes.map((n) => n.id))
  const out = new Map<string, string[]>()
  for (const e of data.edges) {
    if (!ids.has(e.source) || !ids.has(e.target) || e.source === e.target) continue
    out.set(e.source, [...(out.get(e.source) ?? []), e.target])
  }

  // Find back edges with a depth-first walk, keep the forward ones.
  const state = new Map<string, 1 | 2>() // 1 = on the current path, 2 = finished
  const forward: [string, string][] = []
  const visit = (u: string) => {
    state.set(u, 1)
    for (const v of out.get(u) ?? []) {
      const s = state.get(v)
      if (s === 1) continue // back edge
      forward.push([u, v])
      if (!s) visit(v)
    }
    state.set(u, 2)
  }
  const hasIncoming = new Set(data.edges.filter((e) => e.source !== e.target).map((e) => e.target))
  const byBusiest = [...data.nodes].sort((a, b) => b.calls - a.calls || a.label.localeCompare(b.label))
  for (const n of byBusiest.filter((n) => !hasIncoming.has(n.id))) if (!state.has(n.id)) visit(n.id)
  for (const n of byBusiest) if (!state.has(n.id)) visit(n.id) // anything only reachable through a cycle

  // Longest path on the remaining DAG.
  const rank = new Map(data.nodes.map((n) => [n.id, 0]))
  for (let pass = 0; pass < data.nodes.length; pass++) {
    let changed = false
    for (const [u, v] of forward) {
      if ((rank.get(v) ?? 0) < (rank.get(u) ?? 0) + 1) {
        rank.set(v, (rank.get(u) ?? 0) + 1)
        changed = true
      }
    }
    if (!changed) break
  }

  const columns = new Map<number, ServiceMapNode[]>()
  for (const n of byBusiest) columns.set(rank.get(n.id)!, [...(columns.get(rank.get(n.id)!) ?? []), n])
  const placed: PlacedNode[] = []
  let maxRank = 0
  let maxRows = 0
  for (const [r, col] of columns) {
    maxRank = Math.max(maxRank, r)
    maxRows = Math.max(maxRows, col.length)
    col.forEach((n, i) => placed.push({ ...n, rank: r, x: PAD + r * (NODE_W + COL_GAP), y: PAD + i * (NODE_H + ROW_GAP) }))
  }
  return {
    nodes: placed,
    width: PAD * 2 + (maxRank + 1) * NODE_W + maxRank * COL_GAP,
    height: PAD * 2 + Math.max(1, maxRows) * NODE_H + Math.max(0, maxRows - 1) * ROW_GAP,
  }
}

const errorRate = (e: { calls: number; errors: number }) => (e.calls === 0 ? 0 : e.errors / e.calls)
const edgeColor = (rate: number) => (rate >= 0.05 ? '#ef4444' : rate > 0 ? '#f59e0b' : 'var(--muted)')

export function ServiceMapView({ data, onSelectService }: { data: ServiceMapData; onSelectService: (service: string) => void }) {
  const layout = useMemo(() => layoutServiceMap(data), [data])
  const at = useMemo(() => new Map(layout.nodes.map((n) => [n.id, n])), [layout])
  const maxCalls = Math.max(1, ...data.edges.map((e) => e.calls))

  const path = (e: ServiceMapEdge) => {
    const a = at.get(e.source)
    const b = at.get(e.target)
    if (!a || !b) return null
    const forward = b.x > a.x
    const x1 = forward ? a.x + NODE_W : a.x
    const x2 = forward ? b.x : b.x + NODE_W
    const y1 = a.y + NODE_H / 2
    const y2 = b.y + NODE_H / 2
    const dx = forward ? Math.max(40, (x2 - x1) / 2) : -Math.max(60, Math.abs(x2 - x1) / 2 + 60)
    return { d: `M${x1},${y1} C${x1 + dx},${y1} ${x2 - dx},${y2} ${x2},${y2}`, mx: (x1 + x2) / 2, my: (y1 + y2) / 2 }
  }

  return (
    <div className="overflow-auto p-2">
      <svg width={layout.width} height={layout.height} role="img" aria-label="Service map" className="mx-auto block">
        <defs>
          {['var(--muted)', '#f59e0b', '#ef4444'].map((c, i) => (
            <marker key={i} id={`arrow${i}`} viewBox="0 0 10 10" refX="9" refY="5" markerWidth="7" markerHeight="7" orient="auto-start-reverse">
              <path d="M0,0 L10,5 L0,10 z" fill={c} />
            </marker>
          ))}
        </defs>
        {data.edges.map((e) => {
          const p = path(e)
          if (!p) return null
          const rate = errorRate(e)
          const marker = rate >= 0.05 ? 2 : rate > 0 ? 1 : 0
          return (
            <g key={`${e.source}>${e.target}`}>
              <path d={p.d} fill="none" stroke={edgeColor(rate)} strokeOpacity={0.75} strokeWidth={1 + (3 * e.calls) / maxCalls} markerEnd={`url(#arrow${marker})`} />
              <text x={p.mx} y={p.my - 5} textAnchor="middle" fontSize={10} fill="var(--muted)" stroke="var(--panel)" strokeWidth={3} paintOrder="stroke">
                {e.calls.toLocaleString()} calls · {fmtMs(e.avgMs)}
              </text>
            </g>
          )
        })}
        {layout.nodes.map((n) => {
          const rate = errorRate(n)
          const isService = n.type === 'Service'
          return (
            <g
              key={n.id}
              transform={`translate(${n.x},${n.y})`}
              className={clsx(isService && 'cursor-pointer')}
              tabIndex={isService ? 0 : undefined}
              role={isService ? 'button' : undefined}
              aria-label={`${n.type} ${n.label}`}
              onClick={() => isService && onSelectService(n.label)}
              onKeyDown={(ev) => isService && ev.key === 'Enter' && onSelectService(n.label)}
            >
              <rect
                width={NODE_W}
                height={NODE_H}
                rx={8}
                fill="var(--panel-2)"
                stroke={rate >= 0.05 ? '#ef4444' : n.type === 'Database' ? '#c026d3' : n.type === 'External' ? '#f59e0b' : 'var(--accent)'}
                strokeWidth={rate >= 0.05 ? 2 : 1.25}
                strokeDasharray={n.type === 'External' ? '5 3' : undefined}
              />
              <text x={10} y={19} fontSize={9} fill="var(--muted)" style={{ textTransform: 'uppercase', letterSpacing: 0.6 }}>
                {n.type === 'Service' ? 'service' : n.type === 'Database' ? 'database' : 'external'}
              </text>
              <text x={10} y={34} fontSize={12} fontWeight={600} fill="var(--fg)">
                {n.label.length > 24 ? `${n.label.slice(0, 23)}…` : n.label}
              </text>
              <text x={10} y={46} fontSize={10} fill="var(--muted)">
                {n.calls.toLocaleString()} {isService ? 'req' : 'calls'} · {(rate * 100).toFixed(rate > 0 && rate < 0.1 ? 1 : 0)}% err · {fmtMs(n.avgMs)}
              </text>
            </g>
          )
        })}
      </svg>
      <p className="px-2 pt-2 text-[11px] text-muted">
        Edges show calls into the target over the selected range; red = 5%+ of those calls failed, amber = some failed. Dashed = external host, purple = database.
      </p>
    </div>
  )
}
