import { describe, expect, it } from 'vitest'
import { toChartRows } from '../pages/LogAnalytics'
import { filterParams, type LogFilters } from '../pages/LogsPage'

const base: LogFilters = { appId: '', levels: '', search: '', service: '', environment: '', host: '', traceId: '', range: '1h', customFrom: '', customTo: '' }

describe('log filters', () => {
  it('sends only the filters that are set, and resolves relative ranges to a window ending now', () => {
    const p = filterParams({ ...base, service: 'orders', traceId: 'abc' })
    expect(p).toMatchObject({ service: 'orders', traceId: 'abc' })
    expect(p.host).toBeUndefined()
    expect(Date.now() - new Date(p.from!).getTime()).toBeGreaterThanOrEqual(3600_000)
    expect(p.to).toBeUndefined()
  })

  it('"all time" has no start for the list but analytics falls back to 30 days', () => {
    expect(filterParams({ ...base, range: 'all' }).from).toBeUndefined()
    expect(filterParams({ ...base, range: 'all' }, { analytics: true }).from).toBeDefined()
  })

  it('uses the custom range when chosen', () => {
    const p = filterParams({ ...base, range: 'custom', customFrom: '2026-01-01T10:00', customTo: '2026-01-02T10:00' })
    expect(new Date(p.to!).getTime() - new Date(p.from!).getTime()).toBe(24 * 3600_000)
  })
})

describe('toChartRows', () => {
  it('turns API buckets into one row per bucket with a column per level', () => {
    const rows = toChartRows({ buckets: [{ time: '2026-01-01T00:00:00Z', levels: [{ level: 'Error', count: 2 }, { level: 'Information', count: 5 }] }] })
    expect(rows).toEqual([{ t: Date.parse('2026-01-01T00:00:00Z'), Error: 2, Information: 5 }])
  })
})
