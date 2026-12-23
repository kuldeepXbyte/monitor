import { useCallback, useEffect, useRef, useState } from 'react'
import { useSearchParams } from 'react-router-dom'

/** Filters kept in the query string, so a view can be bookmarked, shared and restored with Back. Empty value = remove. */
export function useUrlParams() {
  const [params, setParams] = useSearchParams()
  const set = useCallback(
    (next: Record<string, string>) =>
      setParams(
        (current) => {
          const p = new URLSearchParams(current)
          for (const [k, v] of Object.entries(next)) {
            if (v) p.set(k, v)
            else p.delete(k)
          }
          return p
        },
        { replace: true },
      ),
    [setParams],
  )
  return [params, set] as const
}

/** A text filter: `input` follows the keyboard, `value` (the URL) follows after a pause. */
export function useTextParam(key: string, delayMs = 300) {
  const [params, set] = useUrlParams()
  const value = params.get(key) ?? ''
  const [input, setInput] = useState(value)
  const written = useRef(value)

  // The URL changed from outside (a link or Back): show it in the box.
  useEffect(() => {
    if (value !== written.current) {
      written.current = value
      setInput(value)
    }
  }, [value])

  useEffect(() => {
    const next = input.trim()
    if (next === written.current) return
    const t = setTimeout(() => {
      written.current = next
      set({ [key]: next })
    }, delayMs)
    return () => clearTimeout(t)
  }, [input, key, delayMs, set])

  return { input, value, setInput }
}
