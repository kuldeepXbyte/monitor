import { describe, expect, it } from 'vitest'
import type { ServiceMapData } from '../lib/types'
import { layoutServiceMap } from '../pages/ServiceMap'

const node = (id: string, calls = 1) => ({ id, label: id, type: 'Service' as const, calls, errors: 0, avgMs: 1 })
const edge = (source: string, target: string) => ({ source, target, calls: 1, errors: 0, avgMs: 1 })

describe('layoutServiceMap', () => {
  it('puts callees to the right of their callers', () => {
    const data: ServiceMapData = { nodes: [node('web'), node('orders'), node('db')], edges: [edge('web', 'orders'), edge('orders', 'db'), edge('web', 'db')] }
    const rank = Object.fromEntries(layoutServiceMap(data).nodes.map((n) => [n.id, n.rank]))
    expect(rank).toEqual({ web: 0, orders: 1, db: 2 })
  })

  it('terminates and places every node when services call each other in a cycle', () => {
    const data: ServiceMapData = { nodes: [node('a'), node('b'), node('c')], edges: [edge('a', 'b'), edge('b', 'c'), edge('c', 'a'), edge('b', 'b')] }
    const placed = layoutServiceMap(data).nodes
    expect(placed).toHaveLength(3)
    expect(new Set(placed.map((n) => `${n.x},${n.y}`)).size).toBe(3) // no two nodes on the same spot
  })
})
