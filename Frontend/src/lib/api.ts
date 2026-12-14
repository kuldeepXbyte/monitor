import axios, { AxiosError, type InternalAxiosRequestConfig } from 'axios'
import { useAuth } from '../store/auth'
import { useGate } from '../store/gate'
import type { AuthResponse } from './types'

export const api = axios.create({ baseURL: '/api' })

api.interceptors.request.use((cfg) => {
  const token = useAuth.getState().accessToken
  if (token) cfg.headers.Authorization = `Bearer ${token}`
  return cfg
})

/**
 * Exchanges the httpOnly refresh cookie for a new access token.
 * Refresh tokens rotate and a reused one revokes the whole session, so concurrent callers
 * (React StrictMode, parallel 401s) must share a single in-flight request.
 */
let inflight: Promise<AuthResponse | null> | null = null
export function refreshSession(): Promise<AuthResponse | null> {
  inflight ??= axios
    .post<AuthResponse>('/api/auth/refresh')
    .then((r) => {
      useAuth.getState().setSession(r.data)
      return r.data
    })
    .catch(() => {
      useAuth.getState().clear()
      return null
    })
    .finally(() => {
      inflight = null
    })
  return inflight
}

/** Leaves a support session: the browser still holds the admin's refresh cookie, so a refresh restores the admin. */
export async function exitImpersonation(): Promise<void> {
  useGate.getState().clear()
  await refreshSession()
}

type RetriableConfig = InternalAxiosRequestConfig & { _retried?: boolean }

api.interceptors.response.use(
  (r) => r,
  async (error: AxiosError) => {
    const cfg = error.config as RetriableConfig | undefined
    const isAuthCall = cfg?.url?.startsWith('/auth/')
    const body = error.response?.data as { code?: string; title?: string } | undefined
    if (error.response?.status === 403 && body?.code === 'org_suspended') useGate.getState().set('org_suspended', body.title ?? 'This organization has been suspended.')
    if (error.response?.status === 402 && body?.code === 'plan_required') useGate.getState().set('plan_required', body.title ?? 'This organization has no active plan.')
    if (error.response?.status === 503 && body?.code === 'maintenance') useGate.getState().set('maintenance', body.title ?? 'NexGuard is undergoing maintenance.')
    if (error.response?.status === 401 && cfg && useAuth.getState().user?.impersonatedBy) {
      // A support session has no refresh token. When it ends, go back to the admin's own session (the cookie is still theirs).
      await exitImpersonation()
      return Promise.reject(error)
    }
    if (error.response?.status === 401 && cfg && !cfg._retried && !isAuthCall) {
      cfg._retried = true
      const session = await refreshSession()
      if (session) {
        cfg.headers.Authorization = `Bearer ${session.accessToken}`
        return api(cfg)
      }
    }
    return Promise.reject(error)
  },
)

/** Downloads an authenticated file (the token travels in the request header, so a plain link would not work). */
export async function downloadFile(path: string, params: Record<string, unknown>): Promise<{ filename: string; truncated: boolean; maxRows: number | null }> {
  const res = await api.get<Blob>(path, { params, responseType: 'blob' })
  const filename = /filename="?([^";]+)"?/.exec(String(res.headers['content-disposition'] ?? ''))?.[1] ?? 'download'
  const url = URL.createObjectURL(res.data)
  const a = document.createElement('a')
  a.href = url
  a.download = filename
  document.body.appendChild(a)
  a.click()
  a.remove()
  URL.revokeObjectURL(url)
  const max = Number(res.headers['x-export-max-rows'])
  return { filename, truncated: res.headers['x-export-truncated'] === 'true', maxRows: Number.isFinite(max) ? max : null }
}

/** Machine-readable `code` the API adds to some errors (e.g. `email_not_verified`). */
export function errorCode(e: unknown): string | undefined {
  return axios.isAxiosError(e) ? (e.response?.data as { code?: string } | undefined)?.code : undefined
}

/** Turns an API error (ProblemDetails / validation errors) into a message safe to show the user. */
export function errorMessage(e: unknown): string {
  if (axios.isAxiosError(e)) {
    if (!e.response) return 'Cannot reach the server. Check your connection.'
    const data = e.response.data as { title?: string; errors?: Record<string, string[]> } | undefined
    if (data?.errors) return Object.values(data.errors).flat().join(' ')
    if (e.response.status === 429) return 'Too many attempts. Please wait a minute and try again.'
    if (data?.title && e.response.status !== 401 && e.response.status < 500) return data.title
    if (e.response.status === 401) return data?.title && data.title !== 'Unauthorized' ? data.title : 'Not authorised.'
    return 'Something went wrong on the server. Please try again.'
  }
  return 'Unexpected error.'
}
