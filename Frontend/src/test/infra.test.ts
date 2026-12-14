import { describe, expect, it } from 'vitest'
import { barTone, formatBytes, formatUptime } from '../lib/infra'

describe('infra helpers', () => {
  it('bands utilisation at 75 and 90 percent', () => {
    expect(barTone(74.9)).toBe('ok')
    expect(barTone(75)).toBe('warn')
    expect(barTone(89.9)).toBe('warn')
    expect(barTone(90)).toBe('bad')
  })
  it('formats bytes and uptime', () => {
    expect(formatBytes(512)).toBe('512 B')
    expect(formatBytes(1536)).toBe('1.5 KB')
    expect(formatBytes(5 * 1024 ** 3)).toBe('5.0 GB')
    expect(formatUptime(93_784)).toBe('1d 2h')
    expect(formatUptime(45)).toBe('45s')
  })
})
