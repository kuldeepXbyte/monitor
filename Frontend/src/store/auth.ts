import { create } from 'zustand'
import type { AuthResponse, User } from '../lib/types'

type Status = 'loading' | 'authenticated' | 'anonymous'

interface AuthState {
  /** Held in memory only. The long-lived refresh token lives in an httpOnly cookie the JS cannot read. */
  accessToken: string | null
  user: User | null
  status: Status
  setSession: (r: AuthResponse) => void
  /** Replaces the profile (e.g. after turning MFA on or renaming the organization) without touching the token. */
  setUser: (u: User) => void
  clear: () => void
}

export const useAuth = create<AuthState>((set) => ({
  accessToken: null,
  user: null,
  status: 'loading',
  setSession: (r) => set({ accessToken: r.accessToken, user: r.user, status: 'authenticated' }),
  setUser: (user) => set({ user }),
  clear: () => set({ accessToken: null, user: null, status: 'anonymous' }),
}))

export const canWrite = (user: User | null) =>
  user?.role === 'Owner' || user?.role === 'Administrator' || user?.role === 'Developer'

/** Administrator or Owner: manage members, invitations, organization settings and the audit log. */
export const canAdminister = (user: User | null) => user?.role === 'Owner' || user?.role === 'Administrator'
