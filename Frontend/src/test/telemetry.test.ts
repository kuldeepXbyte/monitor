import { describe, expect, it } from 'vitest'
import type { Span } from '../lib/types'
import { fmtValue } from '../pages/MetricsPage'
import { buildRows } from '../pages/TracePages'

const span = (id: string, parent: string | null, start: number): Span => ({
  spanId: id, parentSpanId: parent, name: id, service: 's', kind: 1,
  startTime: new Date(1_700_000_000_000 + start).toISOString(), durationMs: 5, statusCode: 0, statusMessage: null, attributes: null, events: null,
})

describe('buildRows (waterfall ordering)', () => {
  it('orders parents before children, siblings by start time, with depth', () => {
    const rows = buildRows([span('c2', 'root', 30), span('root', null, 0), span('c1', 'root', 10), span('g1', 'c1', 12)])
    expect(rows.map((r) => `${r.span.spanId}:${r.depth}`)).toEqual(['root:0', 'c1:1', 'g1:2', 'c2:1'])
  })

  it('treats spans whose parent was never received as roots, and survives cycles', () => {
    expect(buildRows([span('orphan', 'missing', 0)]).map((r) => r.depth)).toEqual([0])
    expect(buildRows([span('a', 'b', 0), span('b', 'a', 1)])).toHaveLength(0) // pure cycle: no root, nothing to loop on
  })
})

describe('fmtValue', () => {
  it('uses units a person can read', () => {
    expect(fmtValue(80_000_000, 'By')).toBe('76.3 MiB')
    expect(fmtValue(0.25, 's')).toBe('250 ms')
    expect(fmtValue(1_500_000)).toBe('1.5M')
    expect(fmtValue(0.123456)).toBe('0.123')
  })
})
