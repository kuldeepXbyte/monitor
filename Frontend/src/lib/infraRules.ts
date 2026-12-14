import type { K8sPod } from './infraTypes'

/** Mirrors the backend's `InfraRules` so the UI and API agree on what is healthy. */
export const InfraRules = {
  /** A pod is healthy when running with all containers ready, or completed (jobs). */
  podHealthy: (p: Pick<K8sPod, 'phase' | 'readyContainers' | 'totalContainers'>) =>
    p.phase === 'Succeeded' || (p.phase === 'Running' && p.totalContainers > 0 && p.readyContainers === p.totalContainers),
}
