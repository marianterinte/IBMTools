// ADR-37. Project-scoped monitoring settings shared by Monitoring and Ask Prism.
import { useQuery } from '@tanstack/react-query'
import { featureDeliveryRequest } from './featureDeliveryApi'
import { type MonitoringLevel } from './monitoringFilters'

type Profile = { configured: boolean; dashboardUrl?: string; previewUrl?: string }

export type MonitoringEntry = {
  id: string
  timestamp: string
  message: string
  level: MonitoringLevel
  exceptionType?: string | null
  httpStatus: number
  path: string
  line: string
  labels: Record<string, string>
}
type LogRead = { status: string; exploreUrl?: string; to: string; entries: MonitoringEntry[]; limit: number; limitReached: boolean }

export function useMonitoringProfile(projectId: string) {
  return useQuery({ queryKey: ['project', projectId, 'monitoring'], retry: false,
    queryFn: ({ signal }) => featureDeliveryRequest<Profile>(`/api/v1/projects/${projectId}/monitoring`, { signal }) })
}

export function useMonitoringLogs(projectId: string, minutes: number, errorsOnly: boolean, enabled: boolean) {
  return useQuery({
    queryKey: ['project', projectId, 'monitoring', 'logs', minutes, errorsOnly], enabled, retry: false, refetchOnWindowFocus: false,
    queryFn: ({ signal }) => featureDeliveryRequest<LogRead>(`/api/v1/projects/${projectId}/monitoring/logs?minutes=${minutes}${errorsOnly ? '&errorsOnly=true' : ''}`, { method: 'POST', signal }),
  })
}
