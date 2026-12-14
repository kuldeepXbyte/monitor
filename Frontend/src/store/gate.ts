import { create } from 'zustand'

/** Why the platform is refusing a signed-in customer right now (set by the API client from the gate's error codes). */
interface GateState {
  code: 'maintenance' | 'org_suspended' | 'plan_required' | null
  message: string | null
  set: (code: 'maintenance' | 'org_suspended' | 'plan_required', message: string) => void
  clear: () => void
}

export const useGate = create<GateState>((set) => ({
  code: null,
  message: null,
  set: (code, message) => set({ code, message }),
  clear: () => set({ code: null, message: null }),
}))
