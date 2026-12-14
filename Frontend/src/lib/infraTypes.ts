// Shapes returned by /api/infra/* (camelCase JSON). Mirrors Backend/NexGuard.API/Infra/InfraContracts.cs and Domain/Infra.cs.

export type HostStatus = 'up' | 'down'
export type ClusterStatus = 'up' | 'stale'

export interface DiskInfo { mount: string; fileSystem: string | null; totalBytes: number; usedBytes: number }
export interface NicInfo { name: string; rxBytesPerSec: number; txBytesPerSec: number; errors: number }
export interface ProcessInfo { pid: number; name: string; cpuPercent: number; memoryBytes: number; user: string | null }
export interface ServiceInfo { name: string; status: 'Running' | 'Stopped' | 'Unknown'; detail: string | null }
export interface CheckInfo { name: string; kind: 'tcp' | 'http'; target: string; up: boolean; latencyMs: number | null; error: string | null }
export interface ContainerInfo {
  id: string; name: string; image: string; state: string; status: string | null; cpuPercent: number
  memoryBytes: number; memoryLimitBytes: number; netRxBytesPerSec: number; netTxBytesPerSec: number; restartCount: number
}

/** Null `containers` = the agent does not collect Docker data on this host. */
export interface HostSnapshot {
  disks: DiskInfo[]; interfaces: NicInfo[]; topProcesses: ProcessInfo[]; services: ServiceInfo[]; checks: CheckInfo[]
  containers: ContainerInfo[] | null; dockerVersion: string | null
}

export interface InfraHost {
  id: string; applicationId: string; applicationName: string | null; name: string; platform: string; osDescription: string | null
  architecture: string | null; cpuCores: number; memoryTotalBytes: number; ipAddress: string | null; agentVersion: string | null
  intervalSeconds: number; status: HostStatus; firstSeenAt: string; lastSeenAt: string; uptimeSeconds: number
  cpuPercent: number; memoryPercent: number; swapPercent: number; diskMaxPercent: number
  netRxBytesPerSec: number; netTxBytesPerSec: number; load1: number | null; processCount: number
  containersRunning: number | null; containersTotal: number | null; servicesStopped: number; checksFailing: number
}
export interface InfraHostDetail { host: InfraHost; snapshot: HostSnapshot | null }

export interface InfraPoint {
  time: string; cpu: number; memory: number; swap: number; disk: number; netRx: number; netTx: number; load1: number | null; samples: number
}
export interface InfraSeries { bucketSeconds: number; uptimePercent: number; points: InfraPoint[] }

export interface HostRef { id: string; name: string; value: number; detail: string | null }
export interface DiskAlert { hostId: string; hostName: string; mount: string; usedPercent: number; freeBytes: number }
export interface PlatformCount { platform: string; count: number }
export interface InfraOverview {
  hosts: number; hostsUp: number; hostsDown: number; avgCpu: number | null; avgMemory: number | null; disksNearlyFull: number
  containersRunning: number; containersTotal: number; servicesStopped: number; checksFailing: number
  clusters: number; clustersStale: number; nodesNotReady: number; podsUnhealthy: number
  topCpu: HostRef[]; topMemory: HostRef[]; downHosts: HostRef[]; fullestDisks: DiskAlert[]; platforms: PlatformCount[]
}

export interface InfraContainer { hostId: string; hostName: string; container: ContainerInfo }
export interface InfraService { hostId: string; hostName: string; name: string; status: ServiceInfo['status']; detail: string | null }
export interface InfraCheck { hostId: string; hostName: string; check: CheckInfo }
export interface InfraServices { services: InfraService[]; checks: InfraCheck[] }

export interface K8sNode {
  name: string; ready: boolean; roles: string | null; kubeletVersion: string | null; cpuCapacityCores: number; memoryCapacityBytes: number
  cpuUsageCores: number | null; memoryUsageBytes: number | null; podCount: number; podCapacity: number; pressure: string | null
}
export interface K8sPod {
  namespace: string; name: string; node: string | null; phase: string; readyContainers: number; totalContainers: number; restarts: number
  ownerKind: string | null; ownerName: string | null; cpuCores: number | null; memoryBytes: number | null; reason: string | null
}
export interface K8sWorkload { namespace: string; kind: string; name: string; desired: number; ready: number }
export interface KubernetesSnapshot { nodes: K8sNode[]; pods: K8sPod[]; workloads: K8sWorkload[] }

export interface KubernetesCluster {
  id: string; applicationId: string; name: string; version: string | null; status: ClusterStatus; firstSeenAt: string; lastSeenAt: string
  nodeCount: number; nodesReady: number; podCount: number; podsUnhealthy: number; workloads: number; workloadsDegraded: number; namespaces: number
}
export interface KubernetesClusterDetail { cluster: KubernetesCluster; snapshot: KubernetesSnapshot | null }
