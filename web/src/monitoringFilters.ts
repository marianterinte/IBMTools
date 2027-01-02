export const monitoringRanges = [[5, 'Last 5 minutes'], [15, 'Last 15 minutes'], [30, 'Last 30 minutes'], [60, 'Last hour']] as const
export const monitoringLevels = { error: 'Error', warning: 'Warning', info: 'Info' } as const

export type MonitoringLevel = keyof typeof monitoringLevels
type MonitoringSeverity = MonitoringLevel | 'all'

export function readMonitoringFilters(params: URLSearchParams) {
  const minutes = monitoringRanges.find(([value]) => String(value) === params.get('minutes'))?.[0] ?? 30
  const severity = params.get('severity')
  const level = severity === 'error' || severity === 'warning' || severity === 'info' ? severity : 'all'
  return { minutes, level } as const
}

export function monitoringLogsLink(projectId: string, minutes: number, level: MonitoringSeverity) {
  const params = new URLSearchParams({ tab: 'logs', minutes: String(minutes), severity: level })
  return `/projects/${projectId}/monitoring?${params}`
}
